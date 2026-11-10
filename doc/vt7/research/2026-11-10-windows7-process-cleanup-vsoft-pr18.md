# Windows 7 process cleanup: VSoft.Process PR #18

Assessment date: 2026-11-10. Status: reference reviewed; VT7 qualification is
still pending under P02 in Milestone 3C and the assembled Milestone 6 matrix.

I want these cleanup scenarios covered before 1.0. They extend the existing
local-session lifecycle requirements. SL01.3 candidate 0.2 remains the current
SSH test candidate; this assessment supplies no new VT7 runtime result.

## What the PR establishes

[VSoft.Process PR #18](https://github.com/VSoftTechnologies/VSoft.Process/pull/18)
was merged on 2026-11-09. I reviewed its final head
`40a5dfafb1941016eb2106bdc7d61192b0d30cbf` and discussion; the merge commit is
`0b169d6d988ac3097d7ed4e4e8efb3e9cb04ee19`.

The change addresses child cleanup when a child cannot be assigned to a job.
Windows 7 permits only one job per process, so an inherited launcher job can
prevent a second assignment. Nested jobs arrived in Windows 8. Breakaway is
subject to the existing job's policy. [Microsoft job-object documentation](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)

The final implementation requests permitted breakaway on the older Windows
path only for its `KillOnRelease` policy and skips credential-based launching.
When job assignment fails, it retains a child process handle and uses that
handle during fallback tree termination on release or reuse. It also preserves
the assignment error before cleanup can overwrite it.
[Reviewed implementation](https://github.com/VSoftTechnologies/VSoft.Process/blob/40a5dfafb1941016eb2106bdc7d61192b0d30cbf/Source/VSoft.Process.Windows.pas)

The author reports simulated assignment-failure tests and a supplied-root-handle
test. The Windows 7 breakaway path, launch under a host job, and a real Run-As
child were explicitly untested. The review also records that a tree walk can
miss descendants after an intermediate parent exits. These are limits on what
this reference proves.
[Test qualification](https://github.com/VSoftTechnologies/VSoft.Process/pull/18#issuecomment-6675721611),
[tree-walk limitation](https://github.com/VSoftTechnologies/VSoft.Process/pull/18#issuecomment-6674863063)

## Relevance to VT7

VT7 does not depend on this Delphi library. Local shells use the pinned WinPTY
0.4.3 library and agent. The current
[WinPtyTransport close path](../../../src/vt7/VT7.Host/WinPtyTransport.cs)
releases WinPTY. Its public API describes closing the agent's console and
terminating processes attached to it. That boundary does not establish cleanup
of every descendant that has detached or created another console.
[Pinned WinPTY API](https://github.com/rprichard/winpty/blob/3e1ab962d5262dd76159870c6dc0724927ca6a9d/src/include/winpty.h#L221-L226)

The transport already retains the returned root process handle. Any later
fallback must preserve process identity and use held handles where possible,
rather than assume a saved PID still identifies the same process. It must
report cleanup failures and respect permissions and intentional detachment.
An explicit tree walk during ordinary shutdown cannot by itself guarantee
cleanup after VT7 crashes or is forcibly terminated.

SSH.NET owns the remote connection and PTY through a separate transport. The
PR supplies no change to that transport or to the SL01.3 fault fixture.
I will use it as a design and test reference for local cleanup. No external
code or new dependency is adopted by this assessment.

## Required P02 coverage before 1.0

| Scenario | What I need to establish |
| --- | --- |
| Ordinary shell and child/grandchild tree | Measure normal exit, session close, restart/profile replacement, and forced cleanup. Record which processes exit and whether final output drains. |
| VT7 launched inside an existing job | Exercise jobs that allow and deny breakaway on Windows 7. Record inherited membership, launch outcome, and cleanup capability. Do not assume nested-job support or silently escape the launcher's policy. |
| Intermediate parent exits first | Check whether a surviving grandchild remains covered by the actual backend. A successful root exit or a snapshot tree walk alone is insufficient evidence. |
| Child detaches, creates another console, or launches a GUI | Define the intended lifetime first, then verify it. Preserve applications deliberately allowed to outlive a session and report the limits of containment. |
| VT7 or its WinPTY agent crashes or is forcibly terminated | Measure surviving shell/child processes and pipe/agent cleanup independently of the ordinary disposal path. |
| Cleanup lacks required access or identity changes | Exercise a controlled failure where feasible; retain handles and creation identities, preserve the original error, and ensure no unrelated process is targeted. Run-As coverage applies if that launch mode is introduced; it is not a new required product feature. |
| Two sessions are active | Closing or killing one session must not terminate or route input into the other session or its children. Repeat when real tabs/panes are integrated. |

For each case, keep the exact VT7/WinPTY identities, Windows servicing tier,
launcher and job policy, process handles/IDs/creation times, console association,
exit codes, surviving descendants, output-drain result, and shutdown duration.
Use the existing Windows 7 matrix, including LEOPARD's legacy runtime scope.
Controlled fixtures should make expected survivors and failures explicit.

P02 stays open until required cleanup behavior passes, or I make an explicit
scope decision for an unsupported containment case and document its impact.
The final product must report reduced cleanup capability accurately. Neither
the PR's merge nor the earlier ordinary-launch smoke tests accept this matrix.

## Delivery links

- [Milestone 3C: input and lifecycle acceptance](../plan/local-sessions.md#3c-input-and-lifecycle-acceptance)
- [Milestone 6: product qualification](../plan/qualification.md)
- [Earlier Windows 7 process/job research](03-process-lifecycle-and-ipc.md#windows-7-job-object-limitation)
- [Current testing handoff](../HANDOFF.md)
