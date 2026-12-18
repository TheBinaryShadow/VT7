VT7 with SSH.NET 2026.0.1 stable, qualification candidate 0.1 (x64)

I am testing the official NuGet release with VT7 0.16.0 on Windows 7 SP1
x64 and .NET Framework 4.8. The accepted production dependency is still
2026.0.1-prerelease.6. A passing run counts toward the stable release review.

1. Extract the entire ZIP into a fresh folder on LEOPARD, NESSY and TURTLE.
   Double-click RUN-SSHNET-STABLE.cmd. This verifies the package checksums
   and runs eight checks, including known hosts, typed SSH, startup timeout
   and shell recovery. Original Windows PowerShell 2.0 works. Keep the
   complete Logs folder for each machine, including failures.

2. Launch VT7.Host.exe. Type ssh sshtest@10.3.3.2 and authenticate using
   the dedicated test key. Verify any unknown server key through a trusted
   channel. On NESSY, confirm that both typed SSH and the Start SSH button
   authenticate successfully and exchange multiple lines in both directions.
   The former MAC-state failure occurred during real SSH on non-ESU .NET 4.8.
   Check these same paths on LEOPARD and TURTLE.

3. Check that the stored hostname or address reconnects using its saved key.
   Run htop or nano, type, resize, exit, then disconnect and reconnect. Verify
   that exit from typed SSH returns to the same usable shell. Use a disposable
   test host and trust store for changed-key and certificate-rejection tests.
   Preserve the real known_hosts file. Record which cases ran and describe any
   failure without including private keys, passwords or terminal transcripts.

4. For the controlled authentication and PTY stall matrix, use a fresh
   SL01.3 client.fixture and an isolated fault peer. Follow steps 2, 4 and 5
   in SL01-3-FIXTURE.txt for preparation, per-machine reset and audit pairing.
   Run RUN-SSHNET-STABLE.cmd --fixture instead of the earlier launcher.
   This repeats the eight self-tests and adds twelve live cases. Return the
   matching server audit with the complete Windows logs for every run. Close
   the temporary listeners after the last run. Ordinary port 22 stays available.

The package manifest lists the official source commit, all NuGet package and
runtime hashes, and the accepted archive used for the native DLL, shim and
fonts. The helper for SL01.4 DNS cancellation belongs to separate work.
