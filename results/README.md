# Results

- `load.txt`: first full run of `run-load.sh`. At that time the script sampled the TIME_WAIT
  sockets every 30 s after the bad HttpClient run; the current script samples every 5 s.
- `load-run2.txt`: second full run, with the current script.
- `contract.txt`: output of `run-contract.sh` (hostile and edge-case requests).
- `tests.txt`: output of `dotnet test`.

## The machine

Windows 11, 12 logical processors, SDK 10.0.401, runtime 10.0.12. The load client, the API and the
downstream service run on the same machine.

This machine does not use the Windows TCP defaults: its dynamic port range starts at 1024 with
64511 ports (`netsh int ipv4 show dynamicport tcp`), and `TcpTimedWaitDelay` is set to 30 in
`HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters`. That is why the TIME_WAIT sockets
were gone 20 seconds after the bad run. On a machine with the defaults, ports stay taken longer
and there are fewer of them.
