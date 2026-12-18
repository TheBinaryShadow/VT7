# Development handoff

Updated 2026-12-03. Current source is **0.16.0 / native ABI 11**.

**SL01.3 candidate 0.2 is accepted on LEOPARD, NESSY and TURTLE.**
Each machine passes all 17 self-test/main-test stages and its paired twelve-case
server audit: 51 stages and 36 paired cases in total. The fixture is shut down.

## SL01.4 candidate 0.2

I adopted the exact SSH.NET 2026.0.1 package set and its tested deadline
handling in the normal build. Live SSH passed on all three machines and I
accepted LEOPARD for the qualification candidate. The original automated
`ssh -V` timeout remains in the validation record.
[Qualification ZIP](../../artifacts/VT7-SSHNET-Stable-2026.0.1-0.1-x64.zip) · [Package instructions](../../src/vt7/packaging/SSHNET-STABLE-README.txt)

Closing the development window after a local shell or direct SSH session
ends can crash the host. I am tracking the crash under session shutdown.
[Report](validation/2026-12-02-ssh-address-fallback-sl01-4.md#closing-the-window-after-a-session-ends)

Candidate 0.2 connects `VT7.Resolver.exe` to both SSH entry points and uses
the tested ordered-address connector. The packaged checks pass on WOLF.
Run `RUN-SSH-DNS-SL01-4.cmd` on LEOPARD, NESSY and TURTLE, then do the live
IP and hostname checks. I still need the paired Windows 7 DNS timing
matrix. [SL01.4 ZIP and results](validation/2026-12-03-ssh-dns-sl01-4-candidate.md)

## Latest accepted candidate

| Item | Value |
| --- | --- |
| Package | `VT7-SSH-Lifecycle-SL01-3-0.2-x64.zip` |
| Local archive | [artifacts/VT7-SSH-Lifecycle-SL01-3-0.2-x64.zip](../../artifacts/VT7-SSH-Lifecycle-SL01-3-0.2-x64.zip) |
| ZIP SHA256 | `F4FC4EE844667C22F82A3A6EBE7A9D9BC136A2BC1BF149B225CFA0B9B40E174B` |
| Contents | 15,329,030 bytes; 91 files; 90 checksums |
| Application / native baseline | 0.16.0 / 0.12.3, ABI 11 |
| Local result | Twelve real SSH fault cases with paired audits, plus 32 portable regression stages, pass |
| Target result | LEOPARD, NESSY and TURTLE paired matrices accepted on 2026-11-13 |

The [SL01.3 record](validation/2026-10-12-ssh-authenticated-startup-stalls-sl01-3.md)
contains the host and manifest hashes, source provenance, local failures and
corrections, and full acceptance boundary. Candidate 0.1 was a local prototype
and was superseded before handoff.

## Test evidence and server state

The [accepted target record](validation/2026-10-12-ssh-authenticated-startup-stalls-sl01-3.md#three-machine-acceptance-and-fixture-shutdown)
contains exact client/server pairings, environments, inventories and scope.
All three Windows/server runs are preserved under
`artifacts/vt7/evidence/ssh-lifecycle-sl01-3-win7-0.2-review/`.

The fixture on `10.3.3.2:22400-22406` is stopped, with no active managed unit
or listener at the end of SL01.3. Normal SSH on port 22 remains available.
Use a fresh fixture for the stable package's paired tests. The
[SL01.3 README](../../src/vt7/packaging/SL01-3-README.txt) records the procedure
for the accepted candidate.

## Accepted baseline and remaining work

| Area | Recorded status |
| --- | --- |
| Local sessions | CMD and the qualified Windows PowerShell 5.1 / PowerShell 7.2.24 corpus pass. The viewport keyboard correction is accepted. |
| Legacy runtime | LEOPARD passes the PS2-compatible runner, CMD, typed/direct SSH, exit, typing, resize, disconnect, `htop`, and `nano` without WMF 5.1 or system OpenSSH. Its full interactive PS2 editor corpus remains unqualified. |
| Known hosts | KH01.1-KH01.5 accepted in their recorded scopes, including paired certificate evidence. |
| SSH lifecycle | SL01.1 and bounded SL01.2 accepted on all three machines. SL01.2 has 24 passing target stages and my live checks, including the unknown-key decision wait. |
| SL01.3 | LEOPARD, NESSY and TURTLE each pass eight self-test stages, nine main-test stages and the matching twelve-case server audit. The [dated results](validation/2026-10-12-ssh-authenticated-startup-stalls-sl01-3.md#windows-7-results-so-far-2026-11-13) preserve exact runs and evidence. The bounded slice is accepted; the broader SL01 gate remains open. |
| SSH limits | Hard real DNS completion/shutdown bounds, partial/stalled I/O, final drain, silent-loss policy, rekey, and nonzero remote exit status remain open. Cancellation still joins synchronous work. |
| Local cleanup | P02 must qualify inherited Windows 7 jobs, child/grandchild lifetimes, and host/agent failure before 1.0. See the [PR #18 assessment](research/2026-11-10-windows7-process-cleanup-vsoft-pr18.md). This remains separate from accepted SL01.3. |
| Text and UI | UT01, UI01, and SSHUX01 are required before polish. The present dialogs and viewport/Diagnostics tabs are development UI. |
| WARP | REL01 permits continued development; it does not turn the original budget failures into passes. |

My earlier disconnect testing used **Disconnect SSH**, not a network outage.
It does not establish silent-network-loss or automatic reconnection behavior.
The missing SSH prompt glyph is U+12032, with UTF-8 bytes `f0 92 80 b2`. I also
reproduced it in an older package. It is a required UT01 fixture, separate from
the accepted SSH lifecycle results.

## Test machines and dependencies

| Machine | Relevant configuration |
| --- | --- |
| LEOPARD | Windows 7 SP1 x64, .NET 4.8, original PowerShell 2.0; no WMF 5.1 or system OpenSSH |
| NESSY | Non-ESU Windows 7 SP1 x64, .NET 4.8, Windows PowerShell 5.1; qualified PowerShell 7.2.24 |
| TURTLE | Newer-serviced Windows 7 SP1 x64, .NET 4.8, Windows PowerShell 5.1; qualified PowerShell 7.2.24 |
| WOLF | Development machine; local results do not establish Windows 7 acceptance |
| SSH server | Debian 13, `10.3.3.2:22`; isolated fault listeners only while their test is running |

The normal build uses WinPTY 0.4.3 and official SSH.NET `2026.0.1`, commit
`eaa52dba9555ca1ce57972557277c46733987dc5`. It includes the Framework
receive-MAC fix required on the tested non-ESU Windows 7 configuration.
The SL01.3 archive retains its original prerelease dependency set.

## Code and document map

| Work | Starting point |
| --- | --- |
| Current fault harness | [SshStartupStallChecks.cs](../../src/vt7/VT7.Host/SshStartupStallChecks.cs), [server fixture](../../src/vt7/packaging/server/VT7-SL01-3-server.py) |
| SSH transport and deadlines | [SshNetTransport.cs](../../src/vt7/VT7.Host/SshNetTransport.cs), [SshStartupDeadline.cs](../../src/vt7/VT7.Host/SshStartupDeadline.cs) |
| DNS helper | [VT7.Resolver](../../src/vt7/VT7.Resolver), [local process checks](../../tools/SL01-4/ResolverChecks), [SL01.4 design](architecture/2026-12-02-ssh-dns-cancellation-sl01-4.md) |
| Session and typed handoff | [TerminalSession.cs](../../src/vt7/VT7.Host/TerminalSession.cs), [SshOverlayCoordinator.cs](../../src/vt7/VT7.Host/SshOverlayCoordinator.cs), [handoff specification](architecture/2026-09-14-terminal-document-and-ssh-handoff-spec.md) |
| Build and packaging | [BUILDING.md](../../BUILDING.md) |
| Requirements and next workstreams | [Roadmap](../../ROADMAP.md), [architecture index](architecture/README.md) |
| Prior test results | [Validation index](validation/README.md) |
| Older resumption details | [Dated handoff reference](history/2026-10-12-development-handoff.md) |

## Keeping this handoff useful

I keep the active task, issued candidate, unresolved limits, and next decision
here. Exact test results belong in their dated validation record; milestone
requirements belong in the roadmap's linked plans. Do not append the full
development history to this page again.

Preserve issued ZIPs, manifests, logs, and failed results. A documentation or
source change after issue does not update a frozen package's hashes. Record
later acceptance in the validation record instead of changing issue-time flags.
The ignored `artifacts/` directory is local evidence, not content available to
a fresh clone. See the [writing guide](WRITING.md) for the documentation style.
