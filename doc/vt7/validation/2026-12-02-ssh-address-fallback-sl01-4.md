# SL01.4 SSH address fallback and stable dependency qualification

I tested the first SL01.4 design question on WOLF on December 2, 2026.
When the first address refused TCP, the second could serve the SSH session.
Once the first peer accepted TCP, a broken greeting or rejected key ended the
attempt there. I built a Windows 7 candidate with official SSH.NET 2026.0.1
and tested a separate local change that accepts addresses from a resolver.
On December 3 I adopted stable and verified the standalone
[SL01.4 DNS helper](../architecture/2026-12-02-ssh-dns-cancellation-sl01-4.md).
I then integrated the helper and the ordered connector in
[SL01.4 candidate 0.2](2026-12-03-ssh-dns-sl01-4-candidate.md).

| What I ran on WOLF | Result |
| --- | --- |
| Accepted SSH.NET 2026.0.1-prerelease.6 | All three hostname controls and six numeric trials passed, including the expected timeout exception. [Baseline results](../../../artifacts/vt7/sl01-4-fallback-prerelease-dbbf2cdef91c47a39046c501c4353396/results.json) |
| Official SSH.NET 2026.0.1 | All nine routing checks passed. Both silent-banner checks failed the exception compatibility check. [Stable results](../../../artifacts/vt7/sl01-4-fallback-stable-87a85ba3d1ee46a09c96ddf6ccd1bdf9/results.json) |
| Local ordered-address prototype | Routing in both IPv4/IPv6 orders, the selected-address trust retry and pending-dial cancellation passed. The two library timeout checks failed. Explicit cancellation during an accepted, silent greeting also produced inconsistent exceptions across runs. [Final prototype results](../../../artifacts/vt7/sl01-4-fallback-prototype-4d80487f507142209ffa0e531ffa6af6/results.json) · [Earlier cancellation result](../../../artifacts/vt7/sl01-4-fallback-prototype-50fac2b145db458a8e39fc7dcdbaa61d/results.json) |
| VT7 qualification host with the official stable DLL | With the timeout correction, all eight packaged self-test stages passed under PowerShell 5.1 and 2.0. All twelve paired authentication and PTY cases passed against a local test server. [PS5 results](../../../artifacts/vt7/sshnet-stable/logs/sshnet-stable-2026.0.1-20261202-175142-c107e872/RESULT.txt) · [PS2 results](../../../artifacts/vt7/sshnet-stable/independent-PS2-logs/sshnet-stable-2026.0.1-20261202-175455-f3773d26/RESULT.txt) · [SSH client results](../../../artifacts/vt7/sl01-3-local-Release-d08e3c6c/ssh-startup-stalls.log) · [Server audit](../../../artifacts/vt7/sl01-3-local-Release-d08e3c6c/server-audit.txt) |

## What the two peers saw

I called `SshClient.ConnectAsync` once with `localhost` in each hostname
control. WOLF resolved IPv6 loopback before IPv4. With both addresses
listening, the first peer received the only connection. When the first
refused TCP, the second received the connection and SSH.NET processed its
greeting. When the first accepted TCP and withheld its greeting, the second
received nothing.

I also exercised two numeric IPv4 addresses with a healthy SSH server on
the second. The stock-library experiment tried a new client only after a
bare `ConnectionRefused`. The prototype supplied both addresses in one call.
The listeners recorded the same routing outcomes in all three builds.

| First address | TCP accepts on first / second | SSH outcome |
| --- | --- | --- |
| Refused TCP | 0 / 1 | Authenticated on the second peer. |
| Accepted and closed after reading the client greeting | 1 / 0 | Reported a lost SSH connection. |
| Accepted and reset TCP | 1 / 0 | Reported a socket reset before the server identification callback. |
| Accepted and withheld the greeting | 1 / 0 | Expired at the connect deadline. Exception types differed. |
| Sent a malformed greeting | 1 / 0 | Rejected the server protocol. |
| Presented a different host key | 1 / 0 | Rejected the key. Both peers recorded zero authentication requests. |

The reset case explains why I would avoid a VT7 retry loop around
`ConnectAsync`. A socket exception can escape after TCP has succeeded and
before the first SSH callback. Restricting retries to connection refusal
also loses other dial failures the Framework can handle. The public direct
connector in stable and in the reviewed November 29 development revision
accepts a destination string. Neither exposes an ordered list of resolved
addresses or the selected socket to VT7. [Stable connector](https://github.com/sshnet/SSH.NET/blob/eaa52dba9555ca1ce57972557277c46733987dc5/src/Renci.SshNet/Connection/DirectConnector.cs) · [Development connector](https://github.com/sshnet/SSH.NET/blob/9cbbe1c7e9a44d9021a0e1d67f0b3aea8644792f/src/Renci.SshNet/Connection/DirectConnector.cs) · [Framework address iteration](https://github.com/microsoft/referencesource/blob/ec9fa9ae770d522a5b5f0607898044b7478574a3/System/net/System/Net/Sockets/_MultipleConnectAsync.cs)

## What changed in the local prototype

I passed the ordered address list to the socket that SSH.NET uses for the
handshake. The connector reported which address connected and kept the
requested hostname available throughout key verification. To test a human
trust decision, I brought the initially refused peer online before the
approved retry. The originally selected peer received both connections and
the only authentication request. The newly available peer received zero.

I supplied IPv6 then IPv4 and repeated the same tests in reverse. Each order
selected the first address when both were listening and the second when the
first refused. Each of the four cases made one SSH call, produced one TCP
accept and reported the selected address during SSH identification.

I also distinguished cancellation on either side of TCP acceptance. A
pending dial returned `OperationCanceledException`, released its
`SYN_SENT` socket in 1 ms in the final run and left the second listener
untouched. Cancelling after the client greeting, while waiting for the
server's greeting, produced `OperationCanceledException` in an earlier run
and `ObjectDisposedException` in the final run. Neither contacted the
second peer. DNS cancellation still needs its own helper and target
measurements. Three clean builds produced the same unsigned DLL.
[Patch and build instructions](../../../tools/SL01-4/endpoint-prototype.md)

## What changed with official stable

The November 14 release includes the .NET Framework MAC fix used on NESSY.
I verified the repository signatures and file hashes of the thirteen locked
NuGet packages. The ZIP contains the official net462 SSH.NET assembly, version
`2026.0.1.1`, SHA-256 `13D4D463F37E2976C932A2C83E8D6A473E21EC6CFC6DA07FDD3D088E8D8CC5AC`.
[Upstream release](https://github.com/sshnet/SSH.NET/releases/tag/2026.0.1) · [Package verification](../../../artifacts/vt7/sshnet-stable/qualification-signatures.txt)

With an accepted but silent TCP peer, the prerelease reported
`SshOperationTimeoutException`. Stable surfaced `ObjectDisposedException`
when the deadline closed a socket with an outstanding receive. I observed
this at both the two-second hostname deadline and the eight-second numeric
deadline. The stable and prototype library runners retain exit code 1 for
these two failed expectations. [Stable socket implementation](https://github.com/sshnet/SSH.NET/blob/eaa52dba9555ca1ce57972557277c46733987dc5/src/Renci.SshNet/Abstractions/SocketExtensions.cs)

To isolate explicit cancellation, I waited for the peer to read the first
byte of the client greeting, cancelled and held the peer open until the
operation finished. On each stock DLL I ran 20 trials. All 20 prerelease
tasks reported cancellation. All 20 stable tasks faulted with
`ObjectDisposedException`. Every operation finished before either the
identification or host-key callback. [Prerelease trials](../../../artifacts/vt7/sl01-4-publisher-posttcp-cancel-66367ae675aa42118142fb82791d8393/prerelease/report.json) · [Stable trials](../../../artifacts/vt7/sl01-4-publisher-posttcp-cancel-66367ae675aa42118142fb82791d8393/stable/report.json)

The first stable VT7 host also failed the silent-banner diagnostic. In the
qualification host I made the connection deadline observable by VT7. The
host checks caller cancellation and the active phase, then uses its own
timer to classify an expired connection. Early, unrelated socket disposal
keeps its original failure. With that change the silent peer produced the
expected identification timeout, and typed SSH returned 255 to the same shell
PID. I also rebuilt the normal prerelease host and reran its foundation and
lifecycle checks. [Initial failure](../../../artifacts/vt7/sshnet-stable/logs/sshnet-stable-2026.0.1-20261202-174815-22693487/ssh-lifecycle-test.log) · [Corrected lifecycle check](../../../artifacts/vt7/sshnet-stable/independent-PS2-logs/sshnet-stable-2026.0.1-20261202-175455-f3773d26/ssh-lifecycle-test.log) · [Production regression check](../../../artifacts/vt7/sl014-production-regression-1e7ba5e4/ssh-lifecycle-test.log)

## Windows 7 qualification

I verified all 91 inventory entries after extracting the candidate into a
fresh path with spaces. The archive SHA-256 is
`A0035D92E7E87E25E8AAFF7C0B133AAC4875920073F290B2A75D5D41690B6E4E`.
[Candidate 0.1 ZIP](../../../artifacts/VT7-SSHNET-Stable-2026.0.1-0.1-x64.zip)

I completed the manual live SSH checks on LEOPARD, NESSY and TURTLE on
December 3, 2026. Each supplied self-test run verified 91 package entries and
loaded the expected official DLL with native ABI 11. All three lifecycle
reports show the silent-banner timeout, caller cancellation and typed SSH
returning 255 to the same CMD process.

| Machine | Windows PowerShell | Self-tests in the supplied run |
| --- | --- | --- |
| LEOPARD | 2.0 | Six passed. The SSH shim rejection check timed out and the runner stopped before the certificate check. [Result](../../../artifacts/vt7/evidence/sshnet-stable-win7-0.1-20261203/LEOPARD/RESULT.txt) |
| NESSY | 5.1.14409.1018 | Eight passed. [Result](../../../artifacts/vt7/evidence/sshnet-stable-win7-0.1-20261203/NESSY/RESULT.txt) |
| TURTLE | 5.1.14409.1005 | Eight passed. [Result](../../../artifacts/vt7/evidence/sshnet-stable-win7-0.1-20261203/TURTLE/RESULT.txt) |

LEOPARD passed the interactive typed SSH check with the bundled shim. The
next check issued `ssh -V` with external fallback unavailable. The broker
returned the expected rejection, then the diagnostic spent 15 seconds
waiting for `external-client-unavailable` to appear in the terminal output.
The wait expired before the test could inspect the shell's exit status.
The accepted SL01.3 candidate passed this check twice on LEOPARD. I kept
all three supplied runs and their checksums. [LEOPARD failure](../../../artifacts/vt7/evidence/sshnet-stable-win7-0.1-20261203/LEOPARD/ssh-overlay-no-external-test.log) · [Archived log inventory](../../../artifacts/vt7/evidence/sshnet-stable-win7-0.1-20261203/SHA256SUMS.txt)

I accepted LEOPARD for this candidate after reviewing the run and its
successful live SSH checks. The table retains the original automated result.
The supplied runs used self-test mode. The controlled authentication and PTY
fixture has local WOLF coverage. [Candidate instructions](../../../src/vt7/packaging/SSHNET-STABLE-README.txt)

### Closing the window after a session ends

I also observed a shutdown crash after typing `exit` at a local prompt or in
a direct session opened with **Start SSH**. The viewport remained on the
ended session. Closing the window from there triggered the Windows crash
dialog. The CMD screenshot shows the session-ended status before the crash.
The cause remains open. I will check both paths during session shutdown work,
including the automatic close when the final tab ends.
[Shutdown coverage](../plan/local-sessions.md#3c-input-and-lifecycle-acceptance)

## Adoption and standalone DNS resolver

I moved the tested connection deadline into the normal VT7 host and adopted
the qualified NuGet lock in the host and diagnostic probe. The Debug and
Release x64 builds passed. I compared all twelve Release runtime DLLs with
the qualification manifest and verified byte-for-byte matches. Foundation
and lifecycle checks passed in both configurations. Release also passed the
shim check and signed certificate self-test.
[Release diagnostics](../../../artifacts/vt7/stable-production-ce210fd6) · [Debug diagnostics](../../../artifacts/vt7/stable-debug-1de7c719)

The normal solution now builds the x64 .NET Framework 4.8
`VT7.Resolver.exe`. I tested the child and its launcher in a path with
spaces. A real Windows localhost lookup preserved the system address order
and selected address families. The checked frames rejected invalid version,
request ID and truncation, and preserved IPv6 scope IDs. The child inherited
only the mapping, the parent wait handle and its null standard handles.
I joined a cancelled held lookup in 3 ms, a lookup held through a two-second
deadline in 2004 ms, and observed the helper exit within 3 ms of its
disposable parent exiting under an inherited job. I also observed a complete
valid reply and then proved that cancellation or deadline expiry before
commit discards it.
[Resolver results](<../../../artifacts/vt7/Resolver checks d52ee199/RESULT.txt>)

For the local check I build the normal solution first, then build
`tools/SL01-4/ResolverChecks/VT7.ResolverChecks.csproj` with Visual Studio
2022 MSBuild using `/restore /p:Configuration=Release /p:Platform=x64`. I
run the two executables with absolute paths so I can also stage a copy in
a directory with spaces.

```powershell
& (Resolve-Path 'artifacts/vt7/sl01-4-resolver-checks/Release/VT7.ResolverChecks.exe').Path `
    (Resolve-Path 'artifacts/vt7/bin/Release/VT7.Resolver.exe').Path
```

The test host supplied the held lookup. The standalone executable uses the
Windows resolver. Candidate 0.2 adds SSH startup integration and coordinates
resolver launch with local profiles. The paired Windows 7 tests with a real
outstanding DNS query are still open.
[Integrated candidate](2026-12-03-ssh-dns-sl01-4-candidate.md)

## Reproduce the local experiment

From the repository root on Windows x64, I use the issued SL01.3 0.2 archive,
the Framework compiler and the existing Python fixture dependencies
(Paramiko 3.5.1). For stable mode I use the qualification build output, or
set the binary root to an extracted copy of the stable candidate.

```powershell
python tools/Test-VT7SshAddressFallback.py --mode prerelease --paramiko-path artifacts/vt7/sl01-3-python
python tools/Test-VT7SshAddressFallback.py --mode stable --binary-root artifacts/vt7/sshnet-stable/bin/Release --paramiko-path artifacts/vt7/sl01-3-python
```

For prototype mode I also pass `--prototype-dll` and `--prototype-sha256`
from the local build. The runner verifies the assemblies and configuration,
uses temporary loopback listeners and saves each run's counts, outcomes and
identity in a fresh results directory. [Runner](../../../tools/Test-VT7SshAddressFallback.py)
