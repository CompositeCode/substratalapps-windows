#!/usr/bin/env bash
# Regenerates the C# API client (src/Substratal.Hub.Core/Api/Generated) from api/openapi.yaml with Kiota.
#
#   scripts/gen-api.sh            # from the committed snapshot
#   scripts/gen-api.sh --fetch    # first refresh api/openapi.yaml from the published API docs
#
# The client targets the host root (https://api.substratalapps.com, no /v1). The Substratal-Version header is added
# once, by ApiVersionHandler, not per call.
set -euo pipefail
cd "$(dirname "$0")/.."

# The published contract. Override with OPENAPI_URL (for example a local API checkout's docs/openapi.yaml served over
# HTTP). Redirects are followed: the docs moved hosts once already (GitHub Pages → docs.substratalapps.com).
OPENAPI_URL="${OPENAPI_URL:-https://docs.substratalapps.com/openapi.yaml}"

if [[ "${1:-}" == "--fetch" ]]; then
  tmp=$(mktemp)
  trap 'rm -f "$tmp"' EXIT
  curl -fsSL --max-redirs 5 "$OPENAPI_URL" -o "$tmp"
  # Refuse anything that isn't an OpenAPI 3 document (an HTML error or redirect page, say) rather than overwrite
  # the snapshot with it and fail later inside Kiota.
  if ! head -c 4096 "$tmp" | grep -qE '^openapi: *["'\'']?3\.'; then
    echo "error: $OPENAPI_URL didn't return an OpenAPI 3 document. First bytes:" >&2
    head -c 300 "$tmp" >&2; echo >&2
    exit 1
  fi
  mv "$tmp" api/openapi.yaml
fi

dotnet tool run kiota generate \
  --language CSharp \
  --openapi api/openapi.yaml \
  --class-name SubstratalApiClient \
  --namespace-name Substratal.Hub.Core.Api.Generated \
  --output src/Substratal.Hub.Core/Api/Generated \
  --backing-store \
  --exclude-backward-compatible \
  --clean-output \
  --log-level Error

version=$(grep -m1 -E '^\s+version:' api/openapi.yaml | awk '{print $2}')
echo "Generated the client from openapi.yaml $version"
