#!/bin/bash
# Sends hostile and edge-case requests to the good (and some bad) endpoints and prints what comes back.
# Usage: bash run-contract.sh > results/contract.txt
set -u
cd "$(dirname "$0")"

API=http://127.0.0.1:5301
DOWN=http://127.0.0.1:5302

dotnet build SlowApiLab.slnx -c Release -nologo -v q > /dev/null || exit 1

# start <api args...>: starts the downstream service (unless NO_DOWN=1) and the API.
start() {
  if [ "${NO_DOWN:-0}" != 1 ]; then
    dotnet src/Downstream/bin/Release/net10.0/Downstream.dll --urls $DOWN ${DOWN_ARGS:-} > /dev/null 2>&1 &
  fi
  dotnet src/SlowApi/bin/Release/net10.0/SlowApi.dll --urls $API --Logging:LogLevel:Default=None "$@" > /dev/null 2>&1 &
  for _ in $(seq 1 60); do curl -s -o /dev/null $API/stats && return 0; sleep 1; done
  echo "app did not start"; exit 1
}

stop() { bash stop-apps.sh; sleep 2; }

# show <label> <path> [curl args...]: status, size, time and the first 160 characters of the body.
show() {
  local label=$1 path=$2; shift 2
  local out
  out=$(curl -s -w '\n%{http_code} %{size_download}B %{time_total}s' "$@" "$API$path")
  local meta=${out##*$'\n'}
  local body=${out%$'\n'*}
  echo "$label => $meta | ${body:0:160}"
}

runs() { curl -s $API/stats | grep -o '"reportComputations":[0-9]*'; }

start
echo "app: $(curl -s $API/stats | grep -o '"runtime":"[^"]*","culture":"[^"]*"')"
echo "## Page size (good/orders)"
show "H1 take=0" "/good/orders?take=0"
show "H2 take=-5" "/good/orders?take=-5"
show "H3 take=1000000" "/good/orders?take=1000000"
show "H4 take=abc" "/good/orders?take=abc"
show "H5 take=2147483648 (int overflow)" "/good/orders?take=2147483648"
echo "H6 take=100 => items: $(curl -s "$API/good/orders?take=100" | grep -o '"id"' | wc -l)"
echo "## Output cache (good/report)"
show "H7 status=paid (lower case)" "/good/report?status=paid"
echo "H8 before: $(runs)"
curl -s -o /dev/null "$API/good/report?status=Paid"
for i in 1 2 3; do curl -s -o /dev/null "$API/good/report?status=Paid&junk=$RANDOM$i"; done
echo "H8 status=Paid once, then 3 times with a random extra query value => $(runs)"
for i in 1 2 3; do curl -s -o /dev/null -H "Authorization: Bearer demo" "$API/good/report?status=Paid"; done
echo "H9 3 times with an Authorization header => $(runs)"
for i in 1 2 3; do curl -s -o /dev/null "$API/bad/report?status=Paid"; done
echo "H10 bad/report 3 times => $(runs)"
echo "## Entity vs DTO"
show "H11 bad/customers/1 (cycle)" "/bad/customers/1"
show "H12 good/customers/999999" "/good/customers/999999"
echo "H13 internalCostCents in bad/order-entities?take=1: $(curl -s "$API/bad/order-entities?take=1" | grep -o '"internalCostCents":[0-9]*')"
echo "H14 internalCostCents in good/orders?take=1: $(curl -s "$API/good/orders?take=1" | grep -c internalCostCents)"
echo "H15 internalCostCents in good/customers/1: $(curl -s "$API/good/customers/1" | grep -c internalCostCents)"
stop

echo "## Downstream down"
NO_DOWN=1 start
show "H16 good/forecast, nothing listening" "/good/forecast"
show "H17 bad/forecast, nothing listening" "/bad/forecast"
stop

echo "## Downstream answers after 3 s"
DOWN_ARGS="--Demo:DelayMs=3000" start
show "H18 good/forecast (2 s per attempt, 5 s in total)" "/good/forecast"
echo "  downstream after H18: $(curl -s $DOWN/connections)"
show "H19 bad/forecast (HttpClient default timeout)" "/bad/forecast"
stop

echo "## Culture (API started with Demo:Culture=es-ES)"
start --Demo:Culture=es-ES
echo "app: $(curl -s $API/stats | grep -o '"culture":"[^"]*"')"
echo "H20 bad/export line 2: $(curl -s $API/bad/export | sed -n 2p)"
echo "H21 good/export line 2: $(curl -s $API/good/export | sed -n 2p)"
echo "H22 good/export-pooled line 2: $(curl -s $API/good/export-pooled | sed -n 2p)"
stop
