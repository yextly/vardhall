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
expect plugin.env 'VARDHALL_PLUGIN_KEY=[A-Za-z0-9_-]{32,}' "VARDHALL_PLUGIN_KEY= and at least 32 characters, $password"
if [ "$VARDHALL_POSTGRESQL_INSTALL" = true ]; then
  expect vardhall-database-password '[A-Za-z0-9_-]{16,}' "at least 16 characters, $password"
  expect dependency-track-database-password '[A-Za-z0-9_-]{16,}' "at least 16 characters, $password"
fi
if [ "$VARDHALL_DEPENDENCY_TRACK_INSTALL" = true ]; then
  expect administrator.env 'VARDHALL_DEPENDENCY_TRACK_PASSWORD=[A-Za-z0-9_-]{16,}' "VARDHALL_DEPENDENCY_TRACK_PASSWORD= and at least 16 characters, $password"
  expect secret-store-key '[A-Za-z0-9+/]{43}=' "32 random bytes in Base64, such as from \"openssl rand -base64 32\""
fi

# A link leads to another place in here, or to nothing
link=$(find /own -type l -print -quit)
[ -z "$link" ] || stop "The file ${link#/} is a link. Put a copy of the file there instead."

# What your own PostgreSQL and Dependency-Track need. No message shows a value, because it can have a password
line() {
  [ -f "/own/$1" ] || stop "The file own/$1 is missing. $2 in the file .env needs it."
  value=$(cat "/own/$1")
  [[ $value =~ ^[^[:cntrl:]]+$ ]] || stop "The file own/$1 has to have one line."
}
without_effect() { [ ! -e "/own/$1" ] || stop "own/$1 has no effect with $2 in the file .env. Move it away, or change that setting."; }
here='(localhost|127\.[0-9.]+|\[?::1]?)'
is_here="leads to the container itself. Write a name or an address of the server that others can use too, even when it is this one"

if [ "$VARDHALL_POSTGRESQL_INSTALL" = true ]; then
  without_effect postgresql VARDHALL_POSTGRESQL_INSTALL=true
else
  line postgresql/connection VARDHALL_POSTGRESQL_INSTALL=false
  connection=";${value,,}"
  for option in 'host|server' 'database|db' 'username|user name|userid|user id|uid' 'password|psw|pwd'; do
    [[ $connection =~ \;[[:space:]]*($option)[[:space:]]*=[[:space:]]*[^[:space:]\;] ]] || stop "The file own/postgresql/connection has no ${option%%|*}. It has to be like Host=postgresql.example.com;Database=vardhall;Username=vardhall;Password=...;SSL Mode=VerifyFull;Maximum Pool Size=50"
  done
  [[ ! $connection =~ \;[[:space:]]*(host|server)[[:space:]]*=([^\;]*,)?[[:space:]]*$here(:[0-9]+)?[[:space:]]*(,|\;|$) ]] || stop "The host in own/postgresql/connection $is_here."
  if [ "$VARDHALL_DEPENDENCY_TRACK_INSTALL" = true ]; then
    line postgresql/dependency-track-username VARDHALL_POSTGRESQL_INSTALL=false
    line postgresql/dependency-track-password VARDHALL_POSTGRESQL_INSTALL=false
    line postgresql/dependency-track-url VARDHALL_POSTGRESQL_INSTALL=false
    [[ $value =~ ^jdbc:postgresql://[^/?[:space:]]+/[^/?[:space:]]+(\?[^[:space:]]*)?$ ]] || stop "The file own/postgresql/dependency-track-url has to be like jdbc:postgresql://postgresql.example.com:5432/dtrack?sslmode=verify-full&sslrootcert=/certificates/postgresql.crt"
    [[ ! $value =~ ^jdbc:postgresql://([^/]*,)?$here(:[0-9]+)?[,/] ]] || stop "The host in own/postgresql/dependency-track-url $is_here."
    if [[ $value =~ [?\&]sslrootcert=([^\&]*) ]]; then
      file=${BASH_REMATCH[1]}
      [[ $file =~ ^/certificates/[^/]+\.(crt|pem)$ && -f /own$file ]] || stop "sslrootcert in own/postgresql/dependency-track-url has to be /certificates/ and the name of a file in own/certificates that ends with .crt or .pem."
    fi
  else
    for file in url username password; do
      without_effect "postgresql/dependency-track-$file" VARDHALL_DEPENDENCY_TRACK_INSTALL=false
    done
  fi
fi

if [ "$VARDHALL_DEPENDENCY_TRACK_INSTALL" = true ]; then
  [ -z "$VARDHALL_DEPENDENCY_TRACK_ADDRESS" ] || stop "VARDHALL_DEPENDENCY_TRACK_ADDRESS in the file .env has no effect with VARDHALL_DEPENDENCY_TRACK_INSTALL=true. Remove one of the two."
  without_effect dependency-track VARDHALL_DEPENDENCY_TRACK_INSTALL=true
else
  [ -n "$VARDHALL_DEPENDENCY_TRACK_ADDRESS" ] || stop "VARDHALL_DEPENDENCY_TRACK_ADDRESS is missing in the file .env. VARDHALL_DEPENDENCY_TRACK_INSTALL=false needs it."
  [[ $VARDHALL_DEPENDENCY_TRACK_ADDRESS =~ ^https?://([^][[:space:]/?#@:]+|\[[0-9a-fA-F:.]+])(:[0-9]+)?(/[^[:space:]?#@]*)?$ ]] || stop "VARDHALL_DEPENDENCY_TRACK_ADDRESS in the file .env has to be an address such as https://dependency-track.example.com, without a user name, a password and a query."
  [[ ! $VARDHALL_DEPENDENCY_TRACK_ADDRESS =~ ://$here([:/]|$) ]] || stop "VARDHALL_DEPENDENCY_TRACK_ADDRESS in the file .env $is_here."
  line dependency-track/reading-key VARDHALL_DEPENDENCY_TRACK_INSTALL=false
  [[ $value != *[[:space:]]* ]] || stop "The file own/dependency-track/reading-key has to be one key, without spaces."
  without_effect dependency-track.json VARDHALL_DEPENDENCY_TRACK_INSTALL=false
  [ -z "$VARDHALL_DEPENDENCY_TRACK_DESTINATIONS" ] || stop "VARDHALL_DEPENDENCY_TRACK_DESTINATIONS in the file .env has no effect with VARDHALL_DEPENDENCY_TRACK_INSTALL=false. Remove it."
fi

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
[ "$VARDHALL_POSTGRESQL_INSTALL" != true ] || echo "*:*:*:*:$(cat /secrets/vardhall-database-password)" > "$new/vardhall-database"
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

# Where the included Dependency-Track finds its database
dependency_track_database() {
  if [ "$VARDHALL_POSTGRESQL_INSTALL" = true ]; then
    echo jdbc:postgresql://database:5432/dtrack > "$new/dependency-track-url"
    echo dtrack > "$new/dependency-track-username"
    cp /secrets/dependency-track-database-password "$new"
  elif [ "$VARDHALL_DEPENDENCY_TRACK_INSTALL" = true ]; then
    cp /own/postgresql/dependency-track-url /own/postgresql/dependency-track-username "$new"
    cp /own/postgresql/dependency-track-password "$new/dependency-track-database-password"
  fi
}

begin database-files
[ "$VARDHALL_POSTGRESQL_INSTALL" != true ] || cp /secrets/vardhall-database-password "$new"
dependency_track_database
end database-files 999 u=rX,go=

begin dependency-track-files
if [ "$VARDHALL_DEPENDENCY_TRACK_INSTALL" = true ]; then
  dependency_track_database
  cp /secrets/secret-store-key "$new"
fi
end dependency-track-files 1000 u=rX,go=

# For the included one, "prepare" makes it
if [ "$VARDHALL_DEPENDENCY_TRACK_INSTALL" != true ]; then
  printf '%s' "$(cat /own/dependency-track/reading-key)" > /out/reading-key/key
  chown 1654:1654 /out/reading-key/key
  chmod 600 /out/reading-key/key
fi

chown 999:999 /out/database
chown 1000:0 /out/dependency-track /out/trust
# "tables" and "registries" write into it, with different accounts
chown 1000:999 /out/closed
chmod 770 /out/closed
chown 1654:1654 /out/reading-key
chmod 700 /out/reading-key
chown 1655:1655 /out/proxy
