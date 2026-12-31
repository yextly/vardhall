# Runs after Dependency-Track updated its tables, and before its server starts. An update adds new package registries that are on, and
# the server would send them the names of packages until the settings are applied again. Whatever is not as expected stops the start.
# Look at this again for each new version of Dependency-Track: templates/dependency-track.yaml says at what
set -eu

stop() {
  echo "Dependency-Track does not start, because its package registries could not be switched off. $1" >&2
  exit 1
}

refuse() {
  stop "In the address of the database (dependency-track-url), $1"
}

# The address for Java has options that psql does not have, or names in another way. It sets "address". One that is not known here stops the start,
# because it could be about security
translate() {
  address=${DT_DATASOURCE_URL#jdbc:}
  case $address in
    postgresql://*) ;;
    *) refuse "the start has to be jdbc:postgresql://" ;;
  esac
  query=
  case $address in
    *\?*)
      query=${address#*\?}
      address=${address%%\?*}
      ;;
  esac

  options=
  schema=
  start=
  encrypted=
  mode=
  while [ -n "$query" ]; do
    option=${query%%&*}
    case $query in
      *\&*) query=${query#*&} ;;
      *) query= ;;
    esac
    [ -n "$option" ] || continue
    key=${option%%=*}
    # psql does not read + as a space
    value=
    case $option in
      *=*) value=$(printf '%s' "${option#*=}" | sed 's/+/%20/g') ;;
    esac

    case $key in
      sslmode)
        mode=$(printf '%s' "$value" | tr '[:upper:]' '[:lower:]')
        [ -n "$mode" ] || refuse "sslmode has no value"
        ;;
      ssl) encrypted=$(printf '%s' "${value:-true}" | tr '[:upper:]' '[:lower:]') ;;
      sslrootcert | sslcert | sslkey | sslpassword | user | password) options="$options&$key=$value" ;;
      sslNegotiation) options="$options&sslnegotiation=$value" ;;
      channelBinding) options="$options&channel_binding=$value" ;;
      requireAuth) options="$options&require_auth=$value" ;;
      gssEncMode)
        # psql has no "allow", which is the same without encryption when the server does not ask for it
        [ "$value" = allow ] || options="$options&gssencmode=$value"
        ;;
      kerberosServerName) options="$options&krbsrvname=$value" ;;
      connectTimeout) options="$options&connect_timeout=$value" ;;
      ApplicationName) options="$options&application_name=$value" ;;
      targetServerType)
        case $value in
          any) ;;
          primary | master) options="$options&target_session_attrs=primary" ;;
          *) refuse "targetServerType has to be primary, because Dependency-Track writes" ;;
        esac
        ;;
      currentSchema) schema=$(printf '%s' "$value" | sed 's/%20/%5C%20/g') ;;
      options) start=$value ;;
      # Only for Java: how it waits, sends, and keeps statements
      adaptiveFetch | adaptiveFetchMaximum | adaptiveFetchMinimum | assumeMinServerVersion | autosave | binaryTransfer | binaryTransferDisable | \
        binaryTransferEnable | cancelSignalTimeout | cleanupSavepoints | databaseMetadataCacheFields | databaseMetadataCacheFieldsMiB | \
        defaultRowFetchSize | disableColumnSanitiser | groupStartupParameters | gssResponseTimeout | hostRecheckSeconds | loadBalanceHosts | \
        logServerErrorDetail | loginTimeout | logUnclosedConnections | maxResultBuffer | maxSendBufferSize | preferQueryMode | \
        preparedStatementCacheQueries | preparedStatementCacheSizeMiB | prepareThreshold | queryTimeout | receiveBufferSize | \
        reWriteBatchedInserts | reWriteBatchedInsertsSize | sendBufferSize | socketTimeout | sslResponseTimeout | stringtype | tcpKeepAlive | \
        tcpNoDelay | unknownLength) ;;
      *) refuse "the option \"$key\" is not supported. Remove it. For encryption, use sslmode and sslrootcert" ;;
    esac
  done

  # As Java does it: "ssl" alone checks everything, and "sslmode" wins
  if [ -z "$mode" ]; then
    case $encrypted in
      true) mode=verify-full ;;
      '' | false) ;;
      *) refuse "ssl has to be true or false. Better use sslmode" ;;
    esac
  fi
  [ -z "$mode" ] || options="$options&sslmode=$mode"
  if [ -n "$schema" ]; then
    start="${start:+$start%20}-csearch_path%3D$schema"
  fi
  [ -z "$start" ] || options="$options&options=$start"
  [ -z "$options" ] || address="$address?${options#&}"
}

ask() {
  psql "$address" --no-psqlrc --no-align --tuples-only --quiet --set ON_ERROR_STOP=1 --set settings="$settings"
}

settings=$(cat /settings/dependency-track.json) || stop "The settings cannot be read."
translate
# What "vardhall configure" switches off too, so a registry that the settings allow stays as it is
refused=$(
  cat <<'SQL'
"ENABLED" AND (lower("TYPE" || '/' || "IDENTIFIER") = ANY (ARRAY(SELECT lower(jsonb_array_elements_text(:'settings'::jsonb -> 'registries'))))) IS NOT TRUE
SQL
)

changed=$(ask <<SQL
UPDATE "REPOSITORY" SET "ENABLED" = false WHERE $refused RETURNING "TYPE" || '/' || "IDENTIFIER";
SQL
) || stop "The table REPOSITORY could not be changed. The message above says why. A new version can have other tables."
if [ -n "$changed" ]; then
  echo "Switched off:"
  echo "$changed"
fi

left=$(ask <<SQL
SELECT count(*) > 0, count(*) FILTER (WHERE $refused) FROM "REPOSITORY";
SQL
) || stop "The table REPOSITORY could not be read again."
[ "$left" = 't|0' ] || stop "The table REPOSITORY is empty, or some of them are still on: $left"
echo "Only the registries of the settings can be on"
