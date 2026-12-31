# Checks the files of the folders "secrets" and "own", and copies each one to where only the part that needs it can read it.
# With "check", it only checks
set -euo pipefail
umask 077

stop() {
  echo "$1" >&2
  exit 1
}

# A file has to have one line, and this pattern
expect() {
  [ -f "/secrets/$1" ] || stop "The file secrets/$1 is missing, or a link. Restore it from the backup, or run ./start.sh when this is a new installation."
  [[ $(cat "/secrets/$1") =~ ^$2$ ]] || stop "The file secrets/$1 has to have one line: $3."
}

[ "$STARTED_BY" = start.sh ] || stop "Use ./start.sh. It first stops the parts of an older version, which must not run while the tables are updated."

name='[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?'
[[ $VARDHALL_HOST =~ ^$name(\.$name)*$ ]] || stop "VARDHALL_HOST in the file .env has to be one name, such as vardhall.example.com, without https:// and without a port. It is: $VARDHALL_HOST"

password='only letters, digits, _ and -'
expect vardhall-database-password '[A-Za-z0-9_-]{16,}' "at least 16 characters, $password"
expect dependency-track-database-password '[A-Za-z0-9_-]{16,}' "at least 16 characters, $password"
expect administrator.env 'VARDHALL_DEPENDENCY_TRACK_PASSWORD=[A-Za-z0-9_-]{16,}' "VARDHALL_DEPENDENCY_TRACK_PASSWORD= and at least 16 characters, $password"
expect plugin.env 'VARDHALL_PLUGIN_KEY=[A-Za-z0-9_-]{32,}' "VARDHALL_PLUGIN_KEY= and at least 32 characters, $password"
expect secret-store-key '[A-Za-z0-9+/]{43}=' "32 random bytes in Base64, such as from \"openssl rand -base64 32\""

# A link leads to another place in here, or to nothing
link=$(find /own -type l -print -quit)
[ -z "$link" ] || stop "The file ${link#/} is a link. Put a copy of the file there instead."
for file in /own/support-dates.json /own/dependency-track.json /own/rules/*.json; do
  [ ! -e "$file" ] || error=$(perl -MJSON::PP -0777 -e '$_ = <> // ""; s/^\xEF\xBB\xBF//; decode_json($_)' "$file" 2>&1) || stop "The file ${file#/} is not valid JSON: ${error% at -e line*}"
done
for file in /own/certificates/*.pem /own/certificates/*.crt; do
  [ ! -e "$file" ] || { grep -q 'BEGIN .*CERTIFICATE' "$file" && openssl crl2pkcs7 -nocrl -certfile "$file" -out /dev/null 2> /dev/null; } || stop "The file ${file#/} is not a certificate as text (PEM)."
done

certificate=/own/https/certificate.pem
case $VARDHALL_CERTIFICATE in
  own)
    for file in certificate.pem key.pem; do
      [ -f "/own/https/$file" ] || stop "The file own/https/$file is missing. Copy the certificate for $VARDHALL_HOST there, or choose VARDHALL_CERTIFICATE=automatic in the file .env."
    done
    openssl x509 -in "$certificate" -noout 2> /dev/null || stop "The file own/https/certificate.pem is not a certificate as text (PEM)."
    openssl x509 -in "$certificate" -noout -checkend 0 > /dev/null || stop "The certificate in own/https/certificate.pem has expired. Copy the new one there."
    openssl x509 -in "$certificate" -noout -ext subjectAltName -checkhost "$VARDHALL_HOST" | grep 'does match' > /dev/null || stop "The certificate in own/https/certificate.pem is not for $VARDHALL_HOST. When it has more than one, the one of the server has to be the first."
    key=$(openssl pkey -in /own/https/key.pem -passin pass: -pubout 2> /dev/null) || stop "The file own/https/key.pem is not a key as text (PEM), or needs a password. Remove the password."
    [ "$key" = "$(openssl x509 -in "$certificate" -noout -pubkey)" ] || stop "The key in own/https/key.pem does not belong to the certificate in own/https/certificate.pem."
    ;;
  automatic) ;;
  *) stop "VARDHALL_CERTIFICATE in the file .env has to be own or automatic. It is: $VARDHALL_CERTIFICATE" ;;
esac

[ "${1:-}" != check ] || exit 0

# The volume, and the account that gets it. The files replace the ones before at once, and only when something is different
begin() {
  new=/out/$1/new
  rm -rf "$new"
  mkdir "$new"
}
end() {
  chown -R "$2:$2" "$new"
  chmod -R "$3" "$new"
  if ! diff -r "$new" "/out/$1/files" > /dev/null 2>&1; then
    rm -rf "/out/$1/old"
    [ ! -e "/out/$1/files" ] || mv "/out/$1/files" "/out/$1/old"
    mv "$new" "/out/$1/files"
  fi
  rm -rf "$new" "/out/$1/old"
}

begin shared
mkdir "$new/certificates"
for file in /own/certificates/*.pem /own/certificates/*.crt; do
  [ ! -e "$file" ] || cp "$file" "$new/certificates"
done
cp /files/*.sh /files/dependency-track.json "$new"
[ ! -e /own/dependency-track.json ] || cp /own/dependency-track.json "$new"
end shared 0 a=rX

begin hub-files
echo "*:*:*:*:$(cat /secrets/vardhall-database-password)" > "$new/vardhall-database"
[ ! -e /own/support-dates.json ] || cp /own/support-dates.json "$new"
mkdir "$new/rules"
for file in /own/rules/*.json; do
  [ ! -e "$file" ] || cp "$file" "$new/rules"
done
end hub-files 1654 u=rX,go=

begin proxy-files
cp /files/Caddyfile "$new"
[ "$VARDHALL_CERTIFICATE" != own ] || cp /own/https/certificate.pem /own/https/key.pem "$new"
end proxy-files 1655 u=rX,go=

begin database-files
cp /secrets/vardhall-database-password /secrets/dependency-track-database-password "$new"
end database-files 999 u=rX,go=

begin dependency-track-files
cp /secrets/dependency-track-database-password /secrets/secret-store-key "$new"
end dependency-track-files 1000 u=rX,go=

chown 999:999 /out/database
# Says what is done for these data. "tables" and "registries" write into it, with different accounts
mkdir -p /out/database/closed
chown 1000:999 /out/database/closed
chmod 770 /out/database/closed
chown 1000:0 /out/dependency-track /out/trust
chown 1654:1654 /out/reading-key
chmod 700 /out/reading-key
chown 1655:1655 /out/proxy
