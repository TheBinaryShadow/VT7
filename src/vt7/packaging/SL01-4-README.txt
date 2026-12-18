VT7 SL01.4 DNS cancellation, candidate 0.2 x64

I am testing the resolver helper, ordered TCP address selection and clean
return to the original local shell. The candidate includes a VT7 build of
SSH.NET 2026.0.1 with its direct connector patch and the tested VT7 deadline.

1. Extract the complete ZIP into a fresh folder on LEOPARD, NESSY and
   TURTLE. A path with spaces is fine. Run RUN-SSH-DNS-SL01-4.cmd.
   The command works with Windows PowerShell 2.0. It verifies all checksums
   and runs the resolver process checks and eight VT7 diagnostics.
   Keep the entire Logs folder from each machine, including passing runs.
   The self-tests need only loopback. Keep the fault fixture stopped.

2. Launch VT7.Host.exe. Test typed ssh sshtest@10.3.3.2 and Start SSH using
   the dedicated key. Use saved trust or verify the fingerprint through
   the usual trusted channel. Test exit, disconnect, resize and reconnect.
   With a test DNS name configured for the same server, repeat with the
   name in both paths and try typed ssh -4. The name has its own known_hosts
   identity. Record name and IP checks separately. Keep the normal server
   on port 22 running for these checks.

3. If running the SL01.3 authentication and PTY fault matrix, follow the
   steps in SL01-3-FIXTURE.txt and use RUN-SSH-DNS-SL01-4.cmd --fixture.
   Keep the matching server audit. The isolated DNS hold in the self-tests
   exercises the real VT7 close and recovery paths using a test resolver
   worker. The live Windows DNS hold matrix requires the paired test zone
   described in the SL01.4 design.

Report the exact machine and step if anything fails. For the known
session-exit crash, record which profile or SSH entry path was active and
whether it happened after the session ended. Keep credentials and terminal
transcripts out of the report.
