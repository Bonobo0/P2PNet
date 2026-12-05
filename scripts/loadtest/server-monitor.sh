#!/usr/bin/env bash
# Run on the test server during a load test. Every INTERVAL seconds it appends the P2PNet container's CPU and
# memory, the host's network throughput, and relay rate-limit warnings to a CSV.
#
# usage: scripts/loadtest/server-monitor.sh [container] [csv]
#   container  default: the p2pnet service of docker compose in the current directory
#   INTERVAL   seconds between samples (default 5)
set -euo pipefail

CONTAINER=${1:-$(docker compose ps -q p2pnet 2>/dev/null | head -1)}
CSV=${2:-server-$(date +%Y%m%d-%H%M%S).csv}
INTERVAL=${INTERVAL:-5}
[ -z "$CONTAINER" ] && { echo "container not found; pass its name or id" >&2; exit 1; }
IFACE=$(ip route show default | awk '{print $5; exit}')
CORES=$(nproc)

read_net() { awk -v i="$IFACE:" '$1 == i { print $2, $10 }' /proc/net/dev; }

echo "time,cpu_pct_of_one_core,cpu_cores_used,mem_mb,rx_mbps,tx_mbps,rx_kpps,tx_kpps,relay_limit_warnings" > "$CSV"
echo "monitoring $CONTAINER on $IFACE ($CORES cores) -> $CSV (Ctrl+C to stop)"
read -r rx0 tx0 <<<"$(read_net)"
read -r prx0 ptx0 <<<"$(awk -v i="$IFACE:" '$1 == i { print $3, $11 }' /proc/net/dev)"
t0=$(date +%s)
while true; do
    sleep "$INTERVAL"
    stats=$(docker stats --no-stream --format '{{.CPUPerc}} {{.MemUsage}}' "$CONTAINER")
    cpu=$(awk '{ gsub("%", "", $1); print $1 }' <<<"$stats")
    mem=$(awk '{ v = $2; if (v ~ /GiB/) { gsub("GiB", "", v); v *= 1024 } else gsub("MiB", "", v); print int(v) }' <<<"$stats")
    read -r rx1 tx1 <<<"$(read_net)"
    read -r prx1 ptx1 <<<"$(awk -v i="$IFACE:" '$1 == i { print $3, $11 }' /proc/net/dev)"
    t1=$(date +%s); dt=$((t1 - t0)); [ "$dt" -le 0 ] && dt=1
    warnings=$(docker logs --since "${INTERVAL}s" "$CONTAINER" 2>&1 | grep -c "relay rate limit" || true)
    line=$(awk -v t="$t1" -v c="$cpu" -v m="$mem" -v rx=$((rx1 - rx0)) -v tx=$((tx1 - tx0)) \
        -v prx=$((prx1 - prx0)) -v ptx=$((ptx1 - ptx0)) -v dt="$dt" -v w="$warnings" \
        'BEGIN { printf "%s,%.1f,%.2f,%s,%.1f,%.1f,%.1f,%.1f,%s", t, c, c / 100, m, rx * 8 / dt / 1e6, tx * 8 / dt / 1e6, prx / dt / 1e3, ptx / dt / 1e3, w }')
    echo "$line" >> "$CSV"
    echo "$line"
    rx0=$rx1; tx0=$tx1; prx0=$prx1; ptx0=$ptx1; t0=$t1
done
