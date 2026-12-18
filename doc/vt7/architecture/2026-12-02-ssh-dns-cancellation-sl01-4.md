# SL01.4: cancelling SSH during hostname resolution

**Design for implementation, 2026-12-02.** The accepted baseline is
[SL01.3 candidate 0.2](../validation/2026-10-12-ssh-authenticated-startup-stalls-sl01-3.md),
application 0.16.0, native ABI 11. The timing limits below are acceptance
targets. I adopted official SSH.NET 2026.0.1 after Windows 7 qualification.
SL01.4 candidate 0.2 uses the tested ordered-address patch and integrates
the resolver with both SSH entry points. I verified the packaged checks on
WOLF. The Windows 7 timing results are pending.
[Integrated candidate](../validation/2026-12-03-ssh-dns-sl01-4-candidate.md)
[Qualification results](../validation/2026-12-02-ssh-address-fallback-sl01-4.md)

## What should happen at the terminal

If I type `ssh host` and cancel while Windows is looking up the name, I want
the same shell back, with status 255 and ready for my next command. If I close
VT7 during that lookup, the window should close and its resolver should exit.
A DNS answer that arrives after either action must never connect to the server.
Cancelling from the current direct SSH entry point must leave its controls
ready for another connection.

I chose a short-lived Windows helper for hostname lookups. The helper calls
`Dns.GetHostAddresses(string)` under the invoking Windows account, preserving
the system resolver, local hosts file, suffix search and address ordering.
Windows 7's .NET Framework API cannot interrupt an in-progress lookup through
a cancellation token. The cancellable Winsock interface starts at Windows 8.
A separate process gives VT7 an operation it can terminate and observe exiting.
The Windows DNS Client service can still finish a query or cache an answer on
its own. [Framework DNS implementation](https://github.com/microsoft/referencesource/blob/ec9fa9ae770d522a5b5f0607898044b7478574a3/System/net/System/Net/DNS.cs) · [Microsoft Winsock cancellation contract](https://learn.microsoft.com/en-us/windows/win32/api/ws2tcpip/nf-ws2tcpip-getaddrinfoexcancel)

## Clocks and observable outcomes

Use the existing monotonic startup clock. Enter resolution **before** preparing
IPC or starting the helper. Launch, lookup, exit and result validation share
one 15-second budget. A result is usable only if the transport commits it
before the deadline. A helper reply, retry or callback cannot reset the clock.

| What I will measure on each Windows 7 target | Limit and end condition |
| --- | --- |
| DNS result acceptance | At 15 seconds from phase entry, an unresolved attempt becomes `ConnectionFailure` with category `name resolution timeout`. A completed negative lookup before expiry is `name resolution failed`. |
| Resolver cleanup | Within 2 seconds of the first cancel/close request or the absolute DNS deadline, the original helper process handle has signaled and VT7 has joined its resolver work and released its handles and mapping. |
| Typed shell recovery | Within 5 seconds of the same trigger, the shim has returned 255 and the original shell can execute a marker command. For a production timeout that is 20 seconds from phase entry, including cleanup. |
| Direct session or window close | Within 5 seconds of a close request during DNS, the pending direct session has closed. For a last-window close in the test, an external observer sees the host process exit and the helper gone. The dispatcher services work during shutdown. |

These are elapsed-time gates for a running, responsive test machine with DNS
as the held operation. They include scheduling and teardown. Record each
duration, including a miss. Human trust decisions, synchronous file work,
authentication, PTY allocation and shutdown of an established connection have
their own contracts. SL01.4 does not set a total connection deadline.

## From a requested host to a socket

Today [SshNetTransport](../../../src/vt7/VT7.Host/SshNetTransport.cs) sends
an unrestricted hostname straight to SSH.NET. For `-4` or `-6` it runs a
Windows lookup on a thread-pool thread and selects the first matching address.
Both typed and direct startup must pass through the new resolution boundary.

1. Build the OpenSSH trust token once from the **requested host and port**.
   Keep that identity for known-host reads and writes, certificate principals,
   pins, prompts and revalidation. Preserve the existing host validation and
   port/bracket rules. A resolved address or canonical DNS name grants no trust.
2. A valid IPv4 or IPv6 literal bypasses the helper. Check the requested family
   locally, including bracketed IPv6 and numeric scope IDs. Reject a family
   mismatch or an unspecified destination before networking. For names, run
   one helper per new transport start. Preserve relative names and a final dot.
3. Keep the system's address order and IPv6 scope IDs. Forced family selection
   uses the first matching address, as today. For Any, retain ordered TCP
   fallback across usable addresses under **one** TCP/identification budget.
   Keep the 15-second SSH.NET operation limit across dial retries as well. Give
   the connector validated addresses and preserve the requested hostname on
   the SSH connection. The local prototype passes the entire ordered array
   to a single Framework socket and reads back the connected peer. Validate
   any implementation against that observable behavior. [Framework address iteration](https://github.com/microsoft/referencesource/blob/ec9fa9ae770d522a5b5f0607898044b7478574a3/System/net/System/Net/Sockets/_MultipleConnectAsync.cs) · [Prototype implementation](../../../tools/SL01-4/endpoint-prototype.md)
4. Advance to another address only for a proven TCP connection failure while
   the attempt is live. Once TCP connects, banner failure, host-key rejection,
   authentication failure or cancellation ends the attempt. A fresh connection
   after a human trust decision uses the selected address, the original trust
   token and the existing fresh store/pin checks. A new invocation resolves
   again. An embedded DNS failure returns 255 without launching an external
   SSH client or replaying input.

**What I verified before integrating the helper.** Both official DLLs can
surface a socket error after a peer has accepted TCP and before SSH.NET has
reported server identification. Retrying on that error would dial another
peer. In the prototype, the socket finishes address selection before SSH
reads the banner. With a refused first address it reached the second peer.
With a silent banner, a reset or a rejected host key it stopped at the first.
An explicit trust-approved retry returned to the selected peer, even after
the first address became available. The stable library also changed the
exception on a silent-banner timeout. I tested the VT7 timeout correction
separately in the official-DLL candidate. [WOLF checks and remaining decisions](../validation/2026-12-02-ssh-address-fallback-sl01-4.md)

**Connector for SL01.4.** Build from the qualified SSH.NET
2026.0.1 source revision and apply the existing small direct-connector
patch. Use `HostAddresses` to feed the resolver's ordered addresses to the
socket that SSH.NET will use. Capture `CurrentServerAddress` for the
trust-approved retry and keep `Host` as the requested trust identity.
Keep VT7's tested timeout and cancellation handling around the connection.
The stock direct connector takes a hostname and resolves it internally.
[Upstream direct connector](https://github.com/sshnet/SSH.NET/blob/eaa52dba9555ca1ce57972557277c46733987dc5/src/Renci.SshNet/Connection/DirectConnector.cs)

I would carry the patch as a reproducible, versioned VT7 build with its
source revision, hashes, dependency lock, and upstream notices. Each
SSH.NET update will need a patch review and a rerun of the connector and
Windows 7 acceptance checks. An upstream release that accepts ordered
resolved addresses and reports the connected peer would let me retire the
patch. [Prototype and patch](../../../tools/SL01-4/endpoint-prototype.md)

## Helper lifetime and result handoff

Ship one x64, .NET Framework 4.8 resolver executable beside the host. Launch
the absolute packaged path directly, hidden, at the caller's privilege level.
It performs one lookup and exits. It needs no PowerShell, system OpenSSH or
service installation. Keep SSH.NET, credentials, trust decisions and terminal
I/O in the host.

Use one unnamed, fixed-size, pagefile-backed mapping per request. Pass its
handle and a real, synchronize-only handle to the parent via
`STARTUPINFOEX` and `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`. Set safe standard
handles explicitly and close temporary inheritable duplicates as soon as the
launch completes. Coordinate any concurrent launch that could inherit those
duplicates. The command line carries only bootstrap handle values. Limit the
environment to what the Windows runtime and resolver need. [Windows file mappings](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-createfilemappingw) · [Handle list contract](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute) · [Windows 7 standard-handle behavior](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-createprocessw)

Use a versioned frame with length, request ID, family and validated name.
The reply contains the matching ID, a fixed status and a bounded ordered
array of family, address bytes and scope ID. Use a 64 KiB mapping with checked
lengths and counts. Overflow fails explicitly. Only accept a complete reply
after a successful process exit. Malformed, truncated, wrong-version or stale
data, a missing helper or launch failure fails closed. Never fall back to an
in-process hostname lookup.

Start the helper normally. Its first work is to monitor the inherited parent
handle, including an already-dead parent, before starting the blocking lookup
on a separate thread. Parent death must terminate the helper even if that
thread never returns. It creates no children and requires neither a new job
object nor permission to break away from the launcher's job. Windows 7 allows
only one job per process. [Windows job objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)

The transport owns the launch worker **before** process creation and keeps the
original child handle until exit. A cancel that races creation still claims
and reaps a successfully created child. All close callers join the existing
cached close task off the dispatcher. On cancel or expiry, invalidate the
request and terminate that exact process if still alive. Wait for its handle
to signal, including when termination races natural exit. A successful
termination request alone is insufficient. If the cleanup limit expires,
report `resolver cleanup overdue`, retain ownership and continue the wait.
The timeout or cancellation stays the primary outcome. Keep cleanup overdue
as a separate failure in the report, even if the helper exits later. [Windows process termination semantics](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-terminateprocess)

Commit one outcome under the transport's startup/close gate. Recheck the
absolute deadline, cancellation, session/transport generation and request ID
before advancing. An earlier cancel or close yields `Cancelled`; expiry first
yields the DNS timeout. At the deadline the answer is already late. A stale
completion cannot create a client, dial, prompt, modify trust or publish
Running. Once resolution wins, the existing close guards still apply before
network startup and Running. For a surviving typed shell, keep local input
suspended through the authenticated COMPLETE handoff and resume with a fresh
input generation. Closing the window retires the session.

## How I will qualify it

Two different faults answer two different questions. A deliberately held
helper exercises the full production budget and awkward launch/result races.
A delayed answer from a controlled DNS zone proves VT7 can release a real
outstanding Windows lookup. An ordinary Windows DNS error can arrive before
15 seconds. Use a shorter diagnostic deadline for that real-query timeout
case and record the actual duration. [Microsoft DNS client timeout examples](https://learn.microsoft.com/en-us/troubleshoot/windows-server/networking/dns-client-resolution-timeouts)

| Cases | Required observations |
| --- | --- |
| Names, addresses and trust | Typed and direct healthy hostname connections before and after the faults. Exercise Any with mixed answers, refused-first fallback, forced families, no matching family, IPv4/IPv6 literals and scoped IPv6 round-trip. Check zero helper launches for literals. Verify a conflicting numeric known-host entry, a hostname certificate principal, first-contact retry and nondefault-port identity using a temporary trust store. Check that the parent makes no second hostname query. |
| Production deadline and cancellation | Hold the helper beyond 20 seconds. Run the normal 15-second deadline, explicit cancel, simultaneous close callers and actual WPF window close during lookup. Observe the original process handles, dispatcher heartbeat, fixed failure categories, zero SSH connections/bytes on DNS loss, and each timing gate. Use the real typed shim and CMD to verify 255, original root PID and the next committed command. |
| Races and isolation | Cancel before launch, during launch, while the helper runs and after it writes a reply but before commit. Release an answer on both sides of expiry. Race close with a replacement session. Reject malformed or partial replies, early process exit and a missing helper. Repeat with concurrent lookups and a local-profile launch. Check that handles return to baseline and a later healthy session works. |
| Parent death | Terminate a disposable VT7 host under an inherited non-breakaway job while the helper is resolving. From an independent process, observe the original helper handle signal within 2 seconds of host exit. |
| Live Windows resolver | Use a unique absolute name per run and case under a lab zone routed through each target's configured resolver to a controlled authority. First prove an immediate answer, then withhold all replies for each held name. Pair the authority's query-received signal with the helper still pending. Exercise cancel, last-window close and diagnostic expiry. Release the late reply and verify zero SSH accepts for that attempt. Finish with a fresh healthy name. |

Use a private delegated zone or conditional forwarder confined to the test
zone. A listener on the Debian SSH server alone cannot route a Windows lookup.
Keep the clients' adapter settings, hosts files and caches intact. Use a
separate control path to coordinate the hold and release. A cache hit, early
negative answer or missing authority observation leaves the live case open.
The SL01.3 SSH stall fixture can stay down.

Keep fixed case/run IDs, helper identity and exit observation, monotonic
elapsed times, terminal results and paired DNS authority/SSH accept counts.
Measure local intervals on one clock. Preserve failures and clean runs.
Exclude actual lookup names, returned addresses, usernames, credentials,
private paths and raw exception text from routine reports. Diagnostic fault
controls belong only to the isolated harness.

I will accept SL01.4 after the portable candidate passes local Debug/Release
checks and the paired matrix on **LEOPARD, NESSY and TURTLE**. Audit x64
Windows 7 imports and test the extracted package in a path with spaces. The
PS2-compatible target runner must verify the helper and package hashes. Update
the old injected-resolver test that expected an uninterruptible join. Use
`TCP or SSH identification timeout` for expiry after the numeric handoff.
Retain the known-host, local-setup, typed handoff and authentication/PTY
regressions. Partial or stalled I/O, final output drain, silent loss, rekey and
remote exit status remain open under the [parent SL01 design](2026-10-05-ssh-lifecycle-sl01-spec.md).
