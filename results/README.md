# Results

- `load.txt`: first full run of `run-load.sh`. At that time the script sampled the TIME_WAIT
  sockets every 30 s after the bad HttpClient run; the current script samples every 5 s.
- `load-run2.txt`: second full run, with the TIME_WAIT sampled every 5 s.
- `load-forecast-r1.txt`: scenario 4 run twice (A and B) after the r1 changes: `/good/forecast`
  has a 5 s token for the whole call and a 1 MB body cap, and the downstream service counts only
  `/forecast` requests (before, it also counted the 2 requests of the script itself, which is why
  `load.txt` and `load-run2.txt` show 3002 requests and 18 connections). It replaces scenario 4 of
  the two full runs; the other scenarios did not change.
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
