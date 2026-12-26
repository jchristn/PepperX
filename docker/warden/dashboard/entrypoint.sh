#!/bin/sh
set -e

# Write the dashboard's runtime configuration (W16.12) into the web root, then start nginx.
#
# The app is static, so environment variables are gone by the time a browser runs it. The values are written to
# config.json at start and fetched by the app before its first render, which lets one image serve any deployment.

# Escape a value for a JSON string: backslashes, then double quotes.
json_escape() {
  printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g'
}

MANAGEMENT_URL="$(json_escape "${WARDEN_MANAGEMENT_URL:-http://127.0.0.1:9000}")"
DATA_URL="$(json_escape "${WARDEN_DATA_URL:-http://127.0.0.1:8000}")"
# Warden's S3 listener as clients reach it, for the Connect page's snippets (S22.4).
S3_URL="$(json_escape "${WARDEN_S3_URL:-http://127.0.0.1:8001}")"
# The ports clients reach Warden's NFS and SMB on, for the Connect and Shares pages; empty shows the listeners' own.
NFS_PORT="$(json_escape "${WARDEN_NFS_PUBLIC_PORT:-}")"
SMB_PORT="$(json_escape "${WARDEN_SMB_PUBLIC_PORT:-}")"
GRAFANA_URL="$(json_escape "${WARDEN_GRAFANA_URL:-}")"
EDGE_UI_URL="$(json_escape "${WARDEN_EDGE_UI_URL:-}")"
PROMETHEUS_URL="$(json_escape "${WARDEN_PROMETHEUS_URL:-}")"
TEMPO_URL="$(json_escape "${WARDEN_TEMPO_URL:-}")"
# Shown next to the Grafana link, for development stacks only (compose uses admin / admin).
GRAFANA_CREDENTIALS="$(json_escape "${WARDEN_GRAFANA_CREDENTIALS:-}")"

# Development sign-ins offered on the login page (W17.6 seeds them). A JSON array, empty in production. Anything
# that does not start with "[" is ignored rather than allowed to break the file.
DEV_CREDENTIALS="${WARDEN_DEV_CREDENTIALS:-[]}"
case "$DEV_CREDENTIALS" in
  \[*) ;;
  *) echo "Warden dashboard: WARDEN_DEV_CREDENTIALS is not a JSON array; ignoring it." >&2; DEV_CREDENTIALS="[]" ;;
esac

cat > /usr/share/nginx/html/config.json <<EOF
{
  "managementUrl": "${MANAGEMENT_URL}",
  "dataUrl": "${DATA_URL}",
  "defaultServerUrl": "${DATA_URL}",
  "s3Url": "${S3_URL}",
  "nfsPort": "${NFS_PORT}",
  "smbPort": "${SMB_PORT}",
  "developmentCredentials": ${DEV_CREDENTIALS},
  "externalServices": {
    "grafana": "${GRAFANA_URL}",
    "grafanaCredentials": "${GRAFANA_CREDENTIALS}",
    "edgeUi": "${EDGE_UI_URL}",
    "prometheus": "${PROMETHEUS_URL}",
    "tempo": "${TEMPO_URL}"
  }
}
EOF

echo "Warden dashboard: management API ${WARDEN_MANAGEMENT_URL:-http://127.0.0.1:9000}, data plane ${WARDEN_DATA_URL:-http://127.0.0.1:8000}"

exec nginx -g 'daemon off;'
