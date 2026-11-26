#!/bin/bash
# Shared by run-load.sh and run-contract.sh: starts and stops only the processes this script launched.

API=http://127.0.0.1:5301
DOWN=http://127.0.0.1:5302
APP_PIDS=()

# Refuses to run if the ports are taken or another SlowApi/Downstream is running:
# the probe would measure someone else's server, and stopping would hit the wrong process.
preflight() {
  local busy
  busy=$(powershell -NoProfile -Command "\$l = @(Get-NetTCPConnection -State Listen -LocalPort 5301,5302 -ErrorAction SilentlyContinue).Count; \$p = @(Get-CimInstance Win32_Process -Filter \"Name='dotnet.exe'\" | Where-Object { \$_.CommandLine -match 'SlowApi.dll|Downstream.dll' }).Count; \"\$l \$p\"" | tr -d '\r')
  if [ "$busy" != "0 0" ]; then
    echo "preflight failed: listeners on 5301/5302 and running SlowApi/Downstream processes = $busy"
    exit 1
  fi
}

# start_apps [api args...]: DOWN_ARGS adds arguments to the downstream service; NO_DOWN=1 skips it.
start_apps() {
  APP_PIDS=()
  if [ "${NO_DOWN:-0}" != 1 ]; then
    dotnet src/Downstream/bin/Release/net10.0/Downstream.dll --urls $DOWN ${DOWN_ARGS:-} > /dev/null 2>&1 &
    APP_PIDS+=("$(cat /proc/$!/winpid)")
  fi
  dotnet src/SlowApi/bin/Release/net10.0/SlowApi.dll --urls $API --Logging:LogLevel:Default=${API_LOG:-None} "$@" > /dev/null 2>&1 &
  APP_PIDS+=("$(cat /proc/$!/winpid)")
  for _ in $(seq 1 60); do
    if curl -s -o /dev/null $API/stats; then
      if [ "${NO_DOWN:-0}" = 1 ] || curl -s -o /dev/null $DOWN/connections; then
        return 0
      fi
    fi
    sleep 1
  done
  echo "apps did not start"; stop_apps; exit 1
}

stop_apps() {
  for pid in "${APP_PIDS[@]}"; do
    taskkill //PID "$pid" //F > /dev/null 2>&1
  done
  APP_PIDS=()
  sleep 2
}
