#!/usr/bin/env bash
# Runs the load generator at increasing room counts, one CSV per step, and stops at the first step that fails
# (join failures, dropped peers, or delivery under 99%).
#
# usage: scripts/loadtest/run-steps.sh <server-url> [room counts...]
#   P2PNET_APP_KEY   app key of the test server (default dev-app-key)
#   PLAYERS          players per room (default 8)
#   HOLD             seconds per step after the ramp (default 120)
#   RAMP             rooms started per second (default 2)
#   EXTRA            extra p2pnet-loadtest options, e.g. "--direct" or "--state-bytes 220"
# example: P2PNET_APP_KEY=xxx scripts/loadtest/run-steps.sh http://10.0.0.12:8080 10 25 50 100 150 200
set -euo pipefail

SERVER=${1:?usage: run-steps.sh <server-url> [room counts...]}
shift
STEPS=("$@")
[ ${#STEPS[@]} -eq 0 ] && STEPS=(10 25 50 100 150 200 300)
PLAYERS=${PLAYERS:-8}
HOLD=${HOLD:-120}
RAMP=${RAMP:-2}
EXTRA=${EXTRA:-}

ROOT=$(cd "$(dirname "$0")/../.." && pwd)
OUT="$ROOT/loadtest-results/$(date +%Y%m%d-%H%M%S)"
mkdir -p "$OUT"
dotnet build "$ROOT/dotnet/P2PNet.LoadTest" -c Release -v q --nologo >/dev/null
BIN="$ROOT/dotnet/P2PNet.LoadTest/bin/Release/net10.0/p2pnet-loadtest"

# Each peer holds a UDP socket and a few threads.
ulimit -n 65535 2>/dev/null || ulimit -n 10240 2>/dev/null || true

echo "results: $OUT"
for rooms in "${STEPS[@]}"; do
    echo "=== $rooms rooms x $PLAYERS players"
    # shellcheck disable=SC2086
    "$BIN" --server "$SERVER" --rooms "$rooms" --players "$PLAYERS" --ramp "$RAMP" --duration "$HOLD" \
        --report 5 --csv "$OUT/rooms-$rooms.csv" $EXTRA | tee "$OUT/rooms-$rooms.log" | grep -E "^\[(final|load)\]|summary|warning|errors|rest:" || true
    final=$(grep "^\[final\]" "$OUT/rooms-$rooms.log" || true)
    summary=$(grep "^summary" "$OUT/rooms-$rooms.log" || true)
    fail=$(sed -E 's/.* fail ([0-9]+) drop ([0-9]+).*/\1 \2/' <<<"$final")
    worst=$(sed -E 's/.*snapshot delivery ([0-9.]+)%.*input delivery ([0-9.]+)%.*/\1 \2/' <<<"$summary")
    read -r failed dropped <<<"${fail:-0 0}"
    read -r snaps inputs <<<"${worst:-100 100}"
    if [ "${failed:-0}" -gt 0 ] || [ "${dropped:-0}" -gt 0 ] || \
       awk -v s="$snaps" -v i="$inputs" 'BEGIN { exit !(s < 99 || i < 99) }'; then
        echo "=== stopped at $rooms rooms: failed $failed, dropped $dropped, snapshot delivery $snaps%, input delivery $inputs%"
        break
    fi
    sleep 10   # let the server drop the previous rooms
done
