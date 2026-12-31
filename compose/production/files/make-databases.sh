# Makes the databases of a new volume. An attempt that stops halfway leaves nothing behind that the next one could mistake for them
set -eu

if [ -s "$PGDATA/PG_VERSION" ]; then
  # Kubernetes can open it to the group of the volume, and PostgreSQL refuses that
  chmod 700 "$PGDATA"
  echo "The databases are there"
  exit 0
fi

for other in /var/lib/postgresql/*/docker; do
  if [ -e "$other" ]; then
    echo "The volume has the databases of another major version of PostgreSQL, in $other. Install that version again, make dumps, and restore them in a new volume." >&2
    exit 1
  fi
done

for password in "$VARDHALL_PASSWORD" "$DEPENDENCY_TRACK_PASSWORD"; do
  case $password in
    '' | *[!A-Za-z0-9_-]*)
      echo "Each password of the Secret for PostgreSQL has to be one line of letters, digits, _ and - only." >&2
      exit 1
      ;;
  esac
done

new=/var/lib/postgresql/new
rm -rf "$new"
# In the container itself, the account "postgres" needs no password. From outside, nobody can use it
initdb --pgdata="$new" --username=postgres --auth-local=peer --auth-host=reject
cat >> "$new/pg_hba.conf" <<'RULES'
host vardhall vardhall all scram-sha-256
host dtrack dtrack all scram-sha-256
RULES
postgres --single -c exit_on_error=on -D "$new" postgres > /dev/null <<SQL
CREATE ROLE vardhall LOGIN PASSWORD '$VARDHALL_PASSWORD'
CREATE DATABASE vardhall OWNER vardhall
CREATE ROLE dtrack LOGIN PASSWORD '$DEPENDENCY_TRACK_PASSWORD'
CREATE DATABASE dtrack OWNER dtrack
SQL
mkdir -p "$(dirname "$PGDATA")"
sync
mv "$new" "$PGDATA"
echo "The databases were made"
