# Adds the certificates of this folder to those that Java trusts already
set -e
cp "$JAVA_HOME/lib/security/cacerts" /tmp/cacerts
chmod 600 /tmp/cacerts
number=0
for file in /certificates/*.pem /certificates/*.crt; do
  [ -f "$file" ] || continue
  if ! grep -q 'BEGIN CERTIFICATE' "$file"; then
    echo "$file is not a text file with certificates (PEM). Convert it, or remove it." >&2
    exit 1
  fi
  # keytool takes only the first one of a file
  rm -f /tmp/part.*
  awk '/BEGIN CERTIFICATE/ { n++ } n { print > ("/tmp/part." n) }' "$file"
  for part in /tmp/part.*; do
    number=$((number + 1))
    keytool -importcert -noprompt -keystore /tmp/cacerts -storepass changeit -alias "extra-$number" -file "$part"
  done
done
cp /tmp/cacerts /trust/cacerts.new
chmod 444 /trust/cacerts.new
mv -f /trust/cacerts.new /trust/cacerts
echo "$number certificates added"
