#!/bin/bash
# Stops the SlowApi and Downstream processes started by run-load.sh.
powershell -NoProfile -Command "Get-CimInstance Win32_Process -Filter \"Name='dotnet.exe'\" | Where-Object { \$_.CommandLine -match 'SlowApi.dll|Downstream.dll' } | ForEach-Object { Stop-Process -Id \$_.ProcessId -Force }"
