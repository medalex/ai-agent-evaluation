#!/usr/bin/env bash
# Brings the evaluation stack up from a clean state, publishes the policy and the base consents and
# starts the data sources:
#   1. DKG V10 node   dkg-node/dkg-v10-local  (its data folder is deleted: a fresh node)
#   2. EVM service    ehealth-evm             (container ai-eval-evm, recreated)
#   3. MFSSIA         mfssia-ehealth          (with Postgres; its volume is deleted)
#   4. the metformin policy, published into the DKG by setup/Setup.Tool (publish-policy), and the
#      check that get_policy reads it back as frozen in expected/ (check-policy)
#   5. the base consents of test-data/patient, published by setup/Setup.Tool (publish-consents), which
#      also checks that MFSSIA grants the physician access to every patient and custodian
#   6. the databases of the data sources, written from test-data by setup/Setup.Tool (seed-sources) into
#      setup/.data, and the data source APIs on them (ehealth-hospital-api, ehealth-lab-api for Lab A, B
#      and C, ehealth-patient-api as the PHR), one container per source (setup/sources-compose.yml), with
#      the check that each has registered its key with MFSSIA
# Everything is built from the local repositories; no image is pulled from a registry.
# The repositories are expected next to ai-agent-evaluation; set DKG_DIR, EVM_DIR or MFSSIA_DIR
# to use other folders.
#
# Usage: setup/up.sh
# To stop: docker compose down in dkg-node/dkg-v10-local and in mfssia-ehealth, docker rm -f ai-eval-evm,
# docker compose -f setup/sources-compose.yml down.

set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
DKG_DIR="${DKG_DIR:-$ROOT/dkg-node/dkg-v10-local}"
EVM_DIR="${EVM_DIR:-$ROOT/ehealth-evm}"
MFSSIA_DIR="${MFSSIA_DIR:-$ROOT/mfssia-ehealth}"
REPO="$(cd "$HERE/.." && pwd)"
EVM_CONTAINER=ai-eval-evm

setup_tool() { dotnet run --project "$HERE/Setup.Tool" -c Release -- "$@" --root "$REPO"; }

log() { printf '\n==> %s\n' "$*"; }

# wait_for <name> <seconds> <command...>: retries the command every 5 s until it succeeds.
wait_for() {
  local name=$1 timeout=$2; shift 2
  local deadline=$(( $(date +%s) + timeout ))
  until "$@" >/dev/null 2>&1; do
    if [ "$(date +%s)" -ge "$deadline" ]; then
      echo "$name not ready after ${timeout} s" >&2
      exit 1
    fi
    sleep 5
  done
  echo "$name ready"
}

dkg_token() { grep -v '^#' "$DKG_DIR/data/auth.token" | tr -d '[:space:]'; }
dkg_status() { [ -f "$DKG_DIR/data/auth.token" ] && curl -sf -H "Authorization: Bearer $(dkg_token)" http://localhost:9200/api/status; }

log "DKG V10 node (fresh)"
(cd "$DKG_DIR" && docker compose down && rm -rf data && docker compose up -d --build)
wait_for "DKG node" 600 dkg_status
curl -s -H "Authorization: Bearer $(dkg_token)" http://localhost:9200/api/status \
  | grep -oE '"(version|nodeVersion)":"[^"]*"' | head -2

log "EVM service (fresh)"
EVM_ADMIN_TOKEN="$(openssl rand -hex 16)"
docker build -q -t ehealth-evm:local "$EVM_DIR"
docker rm -f "$EVM_CONTAINER" >/dev/null 2>&1 || true
docker run -d --name "$EVM_CONTAINER" --restart unless-stopped -p 8546:8546 -p 3010:3010 \
  -e DAO_MEMBERS=3 -e DAO_PERCENT=60 -e ADMIN_TOKEN="$EVM_ADMIN_TOKEN" ehealth-evm:local
wait_for "EVM" 300 curl -sf http://localhost:3010/health

log "MFSSIA and Postgres (fresh)"
export DKG_V10_TOKEN="$(dkg_token)" EVM_ADMIN_TOKEN
COMPOSE=(docker compose -f docker-compose.yml -f docker-compose.local.yml -f "$HERE/mfssia-override.yml")
(cd "$MFSSIA_DIR" && "${COMPOSE[@]}" down -v && "${COMPOSE[@]}" up -d --build)
wait_for "MFSSIA" 600 curl -sf http://localhost:4000/api/rx-governance/policies

log "Policy"
setup_tool publish-policy
setup_tool check-policy

log "Consents"
setup_tool publish-consents

log "Data source APIs (fresh, seeded from test-data)"
docker compose -f "$HERE/sources-compose.yml" down
setup_tool seed-sources --out "$HERE/.data"
docker compose -f "$HERE/sources-compose.yml" up -d --build
for port in 5101 5102 5103 5104 5105; do
  wait_for "source API on port $port" 120 curl -sf "http://127.0.0.1:$port/swagger/v1/swagger.json"
done
# registered <did>: MFSSIA holds a verification key of the source (DataSourceRegistrationSet passed).
registered() { curl -sf "http://localhost:4000/api/source-registration/keys?did=$1" | grep -q '"kid"'; }
for source in hospital lab-a lab-b lab-c phr; do
  wait_for "registration of $source with MFSSIA" 120 registered "did:mfssia:source:$source"
done
