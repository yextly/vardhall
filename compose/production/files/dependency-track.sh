# The command of the image, with notes in /closed about what is done for this image. They are in the volume of the database, so they are never
# there for another one, and start.sh removes them before anything can change the tables.
#   dependency-track.sh tables   only updates the tables, and ends
#   dependency-track.sh server
set -eu

# Docker can start the server without the steps before it, such as with "docker compose restart"
if [ "$1" = server ] && [ "$(cat /closed/registries)" != "$IMAGE" ]; then
  echo "Dependency-Track does not start, because it is not sure that its public package registries are off. Run ./start.sh, and correct what it says." >&2
  exit 1
fi

run() {
  # Word by word, as in the image
  # shellcheck disable=SC2086
  "$@" java $JAVA_OPTIONS $EXTRA_JAVA_OPTIONS --add-opens java.base/java.util.concurrent=ALL-UNNAMED --enable-native-access=ALL-UNNAMED \
    --sun-misc-unsafe-memory-access=allow -Djdk.http.auth.tunneling.disabledSchemes= \
    -cp 'dependency-track-apiserver.jar:lib/*:lib-external/*' org.dependencytrack.Application -context "$CONTEXT"
}

[ "$1" = tables ] || run exec
run
echo "$IMAGE" > /closed/tables
