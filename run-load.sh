#!/bin/bash
# Runs every bad/good pair under the same load. Each scenario starts both apps fresh, so one run
# cannot leave threads, caches or open connections behind for the next one.
# Usage: bash run-load.sh [scenario numbers] > results/load.txt   (for example: bash run-load.sh 4)
set -u
cd "$(dirname "$0")"

PROBE="dotnet tools/LoadProbe/bin/Release/net10.0/LoadProbe.dll"
API_LOG=Warning
source ./apps.sh

ONLY=" ${*:-1 2 3 4 5 6} "
want() { [[ "$ONLY" == *" $1 "* ]]; }

preflight
dotnet build SlowApiLab.slnx -c Release -nologo -v q > /dev/null || exit 1

echo "sdk $(dotnet --version)"
echo "machine: $(nproc) logical processors, $(uname -s)"
echo "date: $(date -u +%Y-%m-%dT%H:%M:%SZ)"

# scenario <label> <path> <workers> <seconds> [maxRequests]
scenario() {
  start_apps
  $PROBE run "$1" "$API$2" "$3" "$4" "${5:-0}" "$API/stats"
  if [[ "$2" == *forecast* ]]; then
    echo "  downstream: $(curl -s $DOWN/connections)"
  fi
  stop_apps
}

start_apps
echo "app: $(curl -s $API/stats | grep -o '"runtime":"[^"]*"')"
stop_apps
echo "dynamic TCP ports: $(netsh int ipv4 show dynamicport tcp | tr -s ' \r\n' ' ')"

if want 1; then
  echo "## 1. Blocking on async (100 workers, 10 s)"
  scenario bad-blocking /bad/blocking 100 10
  scenario good-blocking /good/blocking 100 10
fi

if want 2; then
  echo "## 2. Full tracked entities vs projection (32 workers, 10 s, 100 orders per page)"
  scenario bad-orders "/bad/orders?take=100" 32 10
  scenario good-orders "/good/orders?take=100" 32 10
fi

if want 3; then
  echo "## 3. No cache vs output cache (32 workers, 10 s)"
  scenario bad-report "/bad/report?status=Paid" 32 10
  scenario good-report "/good/report?status=Paid" 32 10
fi

# A fixed number of requests: every bad request leaves one local port in TIME_WAIT, and the
# machine has a limited number of them. The good client runs first so its count is not mixed
# with the ports the bad one leaves behind.
if want 4; then
  echo "## 4. new HttpClient per call vs IHttpClientFactory (16 workers, 3000 requests)"
  scenario good-forecast /good/forecast 16 60 3000
  scenario bad-forecast /bad/forecast 16 60 3000
  # How long the ports stay taken after the bad run (TIME_WAIT sockets towards the downstream port).
  prev=0
  for t in 0 5 10 15 20 25 30 60; do
    [ $t -gt 0 ] && sleep $((t - prev)); prev=$t
    echo "  TIME_WAIT to port 5302, ${t} s after the bad run: $(powershell -NoProfile -Command "@(Get-NetTCPConnection -State TimeWait -RemotePort 5302 -ErrorAction SilentlyContinue).Count" | tr -d '\r')"
  done
fi

if want 5; then
  echo "## 5. Entity vs DTO (32 workers, 10 s, 100 orders per page)"
  scenario bad-entities "/bad/order-entities?take=100" 32 10
  scenario good-dto "/good/orders?take=100" 32 10
fi

if want 6; then
  echo "## 6. Allocations: CSV of 2000 rows (16 workers, 10 s)"
  scenario bad-export /bad/export 16 10
  scenario good-export /good/export 16 10
  scenario good-export-pooled /good/export-pooled 16 10
fi
