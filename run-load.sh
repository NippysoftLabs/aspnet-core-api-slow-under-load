#!/bin/bash
# Runs every bad/good pair under the same load. Each scenario starts both apps fresh, so one run
# cannot leave threads, caches or open connections behind for the next one.
# Usage: bash run-load.sh > results/load.txt
set -u
cd "$(dirname "$0")"

API=http://127.0.0.1:5301
DOWN=http://127.0.0.1:5302
PROBE="dotnet tools/LoadProbe/bin/Release/net10.0/LoadProbe.dll"

dotnet build SlowApiLab.slnx -c Release -nologo -v q > /dev/null || exit 1

echo "sdk $(dotnet --version)"
echo "machine: $(nproc) logical processors, $(uname -s)"
echo "date: $(date -u +%Y-%m-%dT%H:%M:%SZ)"

start_apps() {
  dotnet src/Downstream/bin/Release/net10.0/Downstream.dll --urls $DOWN > /dev/null 2>&1 &
  dotnet src/SlowApi/bin/Release/net10.0/SlowApi.dll --urls $API --Logging:LogLevel:Default=Warning > /dev/null 2>&1 &
  for _ in $(seq 1 60); do
    curl -s -o /dev/null $API/stats && curl -s -o /dev/null $DOWN/forecast && return 0
    sleep 1
  done
  echo "apps did not start"; exit 1
}

# scenario <label> <path> <workers> <seconds> [maxRequests]
scenario() {
  start_apps
  $PROBE run "$1" "$API$2" "$3" "$4" "${5:-0}" "$API/stats"
  if [[ "$2" == *forecast* ]]; then
    echo "  downstream: $(curl -s $DOWN/connections)"
  fi
  bash stop-apps.sh
  sleep 2
}

start_apps
echo "app: $(curl -s $API/stats | grep -o '"runtime":"[^"]*"')"
bash stop-apps.sh
sleep 2
echo "dynamic TCP ports: $(netsh int ipv4 show dynamicport tcp | tr -s ' \r\n' ' ')"

echo "## 1. Blocking on async (100 workers, 10 s)"
scenario bad-blocking /bad/blocking 100 10
scenario good-blocking /good/blocking 100 10

echo "## 2. Full tracked entities vs projection (32 workers, 10 s, 100 orders per page)"
scenario bad-orders "/bad/orders?take=100" 32 10
scenario good-orders "/good/orders?take=100" 32 10

echo "## 3. No cache vs output cache (32 workers, 10 s)"
scenario bad-report "/bad/report?status=Paid" 32 10
scenario good-report "/good/report?status=Paid" 32 10

# A fixed number of requests: every bad request leaves one local port in TIME_WAIT, and the
# machine has a limited number of them. The good client runs first so its count is not mixed
# with the ports the bad one leaves behind.
echo "## 4. new HttpClient per call vs IHttpClientFactory (16 workers, 3000 requests)"
scenario good-forecast /good/forecast 16 60 3000
scenario bad-forecast /bad/forecast 16 60 3000
# How long the ports stay taken after the bad run (TIME_WAIT sockets towards the downstream port).
prev=0
for t in 0 5 10 15 20 25 30 60; do
  [ $t -gt 0 ] && sleep $((t - prev)); prev=$t
  echo "  TIME_WAIT to port 5302, ${t} s after the bad run: $(powershell -NoProfile -Command "@(Get-NetTCPConnection -State TimeWait -RemotePort 5302 -ErrorAction SilentlyContinue).Count" | tr -d '\r')"
done

echo "## 5. Entity vs DTO (32 workers, 10 s, 100 orders per page)"
scenario bad-entities "/bad/order-entities?take=100" 32 10
scenario good-dto "/good/orders?take=100" 32 10

echo "## 6. Allocations: CSV of 2000 rows (16 workers, 10 s)"
scenario bad-export /bad/export 16 10
scenario good-export /good/export 16 10
scenario good-export-pooled /good/export-pooled 16 10
