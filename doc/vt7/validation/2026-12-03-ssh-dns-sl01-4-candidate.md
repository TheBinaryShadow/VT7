# SL01.4 DNS cancellation candidate 0.2

I wired the resolver into typed `ssh` and the direct **Start SSH** path.
They share one resolution deadline. A numeric address bypasses the helper.
The DNS result must be current when startup commits it. The connector uses
the returned addresses in system order, and TCP acceptance ends address
selection. Known-host checks keep the requested host and port. An approved
first-contact retry uses the peer that presented the key.

The x64 ZIP uses VT7 0.16.0 and native ABI 11. I built the candidate host
against the tested ordered-address patch on SSH.NET 2026.0.1 and retained
VT7's timeout and cancellation handling. The normal build uses the official
NuGet package while I qualify this candidate.
[Candidate 0.2 ZIP](../../../artifacts/VT7-SSH-DNS-SL01-4-0.2-x64.zip) · [Connector and resolver design](../architecture/2026-12-02-ssh-dns-cancellation-sl01-4.md)

| Candidate identity | Value |
| --- | --- |
| ZIP SHA-256 | `E2FD4DC241F16C0711B9EED98E24E18B8F07722BC367A6DCCD636DC30C5A20C5` |
| Contents | 15,179,219 bytes, 95 files, 94 checksums |
| Host SHA-256 | `0AD8F67B8AE765C0E00B093F7A9A534B8179404B595481F1C4745787F1870C30` |
| Resolver SHA-256 | `0CB400A768CD9C7399AEB8219F99C1372E95B7215D598CE5643B759258294280` |
| Connector DLL SHA-256 | `7AEE089850483A66D002EAEC00DB88C44B52511B0790F5C3AD0E6EA2D5048B3F` |

## What I verified on WOLF

I ran the process checks and all eight VT7 diagnostics under PowerShell 5.1
in a staging folder with spaces. I extracted the finished ZIP to another
folder with spaces and reran all nine checks under PowerShell 2.0. I also
ran the original stable Debug build's foundation and lifecycle checks.
An internal 0.1 archive covered the first integration run. I added typed
DNS expiry and unspecified-address validation to 0.2 before handoff.
[PowerShell 5.1](../../../artifacts/vt7/sl01-4-candidate/logs/ssh-dns-sl01-4-20261203-163608-60f790c5/RESULT.txt) · [PowerShell 2.0](../../../artifacts/vt7/sl01-4-candidate/independent-PS2-logs/ssh-dns-sl01-4-20261203-163745-f8c11a9f/RESULT.txt) · [Stable regression](../../../artifacts/vt7/sl01-4-stable-regression-a2e31893/ssh-lifecycle-test.log)

| DNS case | Local result |
| --- | --- |
| Direct startup deadline | Helper exited with zero SSH accepts in 15,004 ms. |
| Direct startup cancellation | Helper exited with zero SSH accepts in 4 ms. |
| Close the window while resolving | Window and helper closed with zero SSH accepts in 23 ms. |
| Cancel typed SSH in CMD | Original shell accepted the next command with status 255 in 823 ms. Zero SSH accepts. |
| Typed SSH DNS deadline | Original shell accepted the next command with status 255 in 15,926 ms. Zero SSH accepts. |
| Real Windows localhost lookup | SSH reached the expected loopback peer through the actual packaged resolver. |

The isolated held lookup uses the test worker. The process tests also cover
late valid replies, parent death while the worker is blocked in an inherited
job, frame validation and scoped IPv6 addresses. The actual live Windows DNS
hold and release matrix on the three Windows 7 machines remains open.
[DNS lifecycle report](../../../artifacts/vt7/sl01-4-candidate/logs/ssh-dns-sl01-4-20261203-163608-60f790c5/ssh-lifecycle-test.log) · [Process report](../../../artifacts/vt7/sl01-4-candidate/logs/ssh-dns-sl01-4-20261203-163608-60f790c5/resolver-process-contract.log)

The candidate also passed all twelve authenticated SSH and PTY cases with
the paired loopback server audit. The typed authentication and PTY faults
each returned 255 to the original shell. This fixture uses numeric addresses
and exercises the literal bypass. [Client report](../../../artifacts/vt7/sl01-3-local-Release-a0c7ef82/ssh-startup-stalls.log) · [Server audit](../../../artifacts/vt7/sl01-3-local-Release-a0c7ef82/server-audit.txt)

## Windows 7 handoff

I run `RUN-SSH-DNS-SL01-4.cmd` from a fresh extraction on LEOPARD, NESSY
and TURTLE. Then I start VT7 and check both typed and direct SSH against
`10.3.3.2:22`. I repeat with an actual test hostname once it resolves on the
client, check typed `ssh -4`, and keep the complete log folders. The self-tests
need no remote server. The existing SL01.3 fault fixture can stay down for
the self-tests and ordinary SSH checks. [Packaged instructions](../../../src/vt7/packaging/SL01-4-README.txt)

The paired DNS timing matrix uses the controlled test zone in the design.
The ordinary live SSH checks and the held-worker self-tests provide separate
evidence. [Windows 7 acceptance cases](../architecture/2026-12-02-ssh-dns-cancellation-sl01-4.md#how-i-will-qualify-it)
