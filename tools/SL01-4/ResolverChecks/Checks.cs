using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using VT7.Resolver;

namespace VT7.ResolverChecks
{
    internal static class Checks
    {
        private static readonly string ThisExecutable = Assembly.GetExecutingAssembly().Location;
        private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--owner") return HoldAsParent(args[1]);
            if (args.Length == 2) return Program.Run(args, DiagnosticLookup);
            if (args.Length != 1) return 2;
            try
            {
                Frames();
                ResolveThroughPeer(Path.GetFullPath(args[0]));
                CancellationAndExpiry();
                ReplyBeforeCommit();
                ParentDeath();
                Console.WriteLine("PASS: resolver boundary checks");
                return 0;
            }
            catch (Exception error)
            {
                Console.WriteLine("FAIL: " + error);
                return 1;
            }
        }

        private static void Frames()
        {
            var id = Guid.NewGuid();
            var request = ResolverProtocol.WriteRequest(id, "localhost.", ResolverFamily.Any);
            Require(ResolverProtocol.ReadRequest(request) == (id, "localhost.", ResolverFamily.Any),
                "request must preserve a final dot");
            Expect<ArgumentException>(() => ResolverProtocol.WriteRequest(id, "127.0.0.1", ResolverFamily.Any));
            var expected = new[] { IPAddress.Parse("fe80::100%12"), IPAddress.Loopback, IPAddress.IPv6Loopback };
            var reply = ResolverProtocol.WriteReply(id, ResolverStatus.Success, expected);
            Require(ResolverProtocol.ReadReply(reply, id, ResolverFamily.Any).Addresses.SequenceEqual(expected),
                "address order or IPv6 scope was lost");
            Require(ResolverProtocol.SelectUsable(new[]
            {
                IPAddress.Any, IPAddress.IPv6Any, new IPAddress(new byte[16], 12),
                IPAddress.Parse("::ffff:0.0.0.0"), IPAddress.Loopback,
            }, ResolverFamily.Any).SequenceEqual(new[] { IPAddress.Loopback }), "unspecified addresses must be rejected");
            Expect<InvalidDataException>(() => ResolverProtocol.ReadReply(reply, id, ResolverFamily.IPv4));
            Expect<InvalidDataException>(() => ResolverProtocol.ReadReply(reply, Guid.NewGuid(), ResolverFamily.Any));
            Expect<InvalidDataException>(() => ResolverProtocol.ReadReply(reply.Take(reply.Length - 1).ToArray(), id, ResolverFamily.Any));
            reply[4] = 2;
            Expect<InvalidDataException>(() => ResolverProtocol.ReadReply(reply, id, ResolverFamily.Any));
            var overflow = ResolverProtocol.WriteReply(id, ResolverStatus.Success, Enumerable.Repeat(IPAddress.Loopback, 4000).ToArray());
            Require(ResolverProtocol.ReadReply(overflow, id, ResolverFamily.Any).Status == ResolverStatus.TooManyAddresses,
                "resolver overflow must be explicit");
            Console.WriteLine("PASS: version, request ID, truncation, explicit overflow, order and IPv6 scope");
        }

        private static void ResolveThroughPeer(string production)
        {
            var expected = Dns.GetHostAddresses("localhost");
            foreach (var family in new[] { ResolverFamily.Any, ResolverFamily.IPv4, ResolverFamily.IPv6 })
            {
                var want = ResolverProtocol.SelectUsable(expected, family);
                var result = Resolve(production, "localhost", family);
                Require(result.Status == (want.Length == 0 ? ResolverStatus.NoMatchingAddress : ResolverStatus.Success) &&
                    result.Addresses.SequenceEqual(want), "real localhost result");
            }
            var tests = new[] { "lookup-failed", "no-matching", "invalid-reply" };
            Require(Resolve(ThisExecutable, tests[0], ResolverFamily.Any).Status == ResolverStatus.LookupFailed,
                "negative lookup must be a fixed status");
            Require(Resolve(ThisExecutable, tests[1], ResolverFamily.IPv6).Status == ResolverStatus.NoMatchingAddress,
                "missing address family must be a fixed status");
            Expect<IOException>(() => Resolve(ThisExecutable, tests[2], ResolverFamily.Any));
            Expect<Win32Exception>(() => Resolve(production + ".missing", "localhost", ResolverFamily.Any));
            Console.WriteLine("PASS: real resolver, requested families, negative lookup, missing helper and failed child");
        }

        private static (ResolverStatus Status, IPAddress[] Addresses) Resolve(string executable, string name, ResolverFamily family) =>
            ResolverProcess.Resolve(executable, name, family, Watchdog, CancellationToken.None, UnexpectedOverdue);

        private static void CancellationAndExpiry()
        {
            using var cancel = new CancellationTokenSource();
            string name = "hold-" + Guid.NewGuid().ToString("N");
            using var ready = ReadyEvent(name);
            using var release = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(name + "-release"));
            Expect<OperationCanceledException>(() => ResolverProcess.Resolve(ThisExecutable + ".missing",
                name, ResolverFamily.Any, Watchdog, new CancellationToken(true), UnexpectedOverdue));

            var running = Task.Run(() => ResolverProcess.Resolve(ThisExecutable, name, ResolverFamily.Any,
                Watchdog, cancel.Token, UnexpectedOverdue));
            Require(ready.WaitOne(Watchdog), "held resolver did not enter lookup");
            var watch = Stopwatch.StartNew();
            cancel.Cancel();
            Expect<OperationCanceledException>(() => Result(running));
            Require(watch.Elapsed < TimeSpan.FromSeconds(2), "resolver cancellation cleanup");
            Console.WriteLine("PASS: cancellation before launch and during held lookup, joined in " +
                watch.ElapsedMilliseconds + " ms");

            ready.Reset();
            release.Reset();
            watch.Restart();
            var expiring = Task.Run(() => ResolverProcess.Resolve(ThisExecutable, name, ResolverFamily.Any,
                TimeSpan.FromSeconds(2), CancellationToken.None, UnexpectedOverdue));
            Require(ready.WaitOne(Watchdog), "timeout trial never entered lookup");
            Expect<TimeoutException>(() => Result(expiring));
            Require(watch.Elapsed < TimeSpan.FromSeconds(4), "resolver timeout cleanup");
            Console.WriteLine("PASS: held lookup timed out and joined in " + watch.ElapsedMilliseconds + " ms");
        }

        private static void ReplyBeforeCommit()
        {
            using var cancel = new CancellationTokenSource();
            void ExpectCompletedReply(ResolverProcess child)
            {
                Require(child.Exited.WaitOne(Watchdog), "diagnostic child did not write reply");
                Require(child.ReadReply().Status == ResolverStatus.Success, "missing valid reply before commit");
            }
            Expect<OperationCanceledException>(() => ResolverProcess.Resolve(ThisExecutable, "synthetic",
                ResolverFamily.Any, Watchdog, cancel.Token, UnexpectedOverdue, child =>
                {
                    ExpectCompletedReply(child);
                    cancel.Cancel();
                }));
            var budget = TimeSpan.FromSeconds(1);
            var watch = Stopwatch.StartNew();
            Expect<TimeoutException>(() => ResolverProcess.Resolve(ThisExecutable, "synthetic",
                ResolverFamily.Any, budget, CancellationToken.None, UnexpectedOverdue, child =>
                {
                    ExpectCompletedReply(child);
                    // Delay the parent after the complete reply is available.
                    Thread.Sleep(budget + TimeSpan.FromMilliseconds(20));
                }));
            Require(watch.Elapsed < TimeSpan.FromSeconds(3), "late result cleanup");
            Console.WriteLine("PASS: parent discarded valid replies after cancellation and expiry before commit");
        }

        private static void ParentDeath()
        {
            string name = "hold-" + Guid.NewGuid().ToString("N");
            using var ready = ReadyEvent(name);
            using var gate = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(name + "-gate"));
            using var release = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(name + "-release"));
            using var job = CreateJobObjectW(IntPtr.Zero, null);
            if (job.IsInvalid) throw new Win32Exception();
            using var owner = Process.Start(new ProcessStartInfo(ThisExecutable, "--owner " + name)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            }) ?? throw new InvalidOperationException("Failed to start resolver owner.");
            try
            {
                // The owner waits on the gate until it has inherited this non-breakaway job.
                if (!AssignProcessToJobObject(job, owner.Handle)) throw new Win32Exception();
                gate.Set();
                Require(ready.WaitOne(Watchdog), "job-bound resolver did not enter lookup");
                var line = Result(owner.StandardOutput.ReadLineAsync());
                Require(int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out _),
                    "owner did not publish child PID");
                using var child = Process.GetProcessById(int.Parse(line!, CultureInfo.InvariantCulture));
                IntPtr handle = child.Handle;
                if (!IsProcessInJob(handle, job, out bool inJob)) throw new Win32Exception();
                Require(inJob, "resolver must inherit the existing job");
                owner.Kill();
                Require(owner.WaitForExit(2000), "diagnostic owner did not exit");
                var watch = Stopwatch.StartNew();
                try
                {
                    Require(child.WaitForExit(2000) && child.ExitCode == 3, "held helper survived parent exit");
                    Console.WriteLine("PASS: parent death inside inherited job, helper exited in " + watch.ElapsedMilliseconds + " ms");
                }
                finally
                {
                    if (!child.HasExited) { child.Kill(); child.WaitForExit(2000); }
                }
            }
            finally
            {
                if (!owner.HasExited) { owner.Kill(); owner.WaitForExit(2000); }
            }
        }

        private static int HoldAsParent(string name)
        {
            using var start = EventWaitHandle.OpenExisting(EventName(name + "-gate"));
            if (!start.WaitOne(Watchdog)) return 2;
            using var child = ResolverProcess.Start(ThisExecutable, name, ResolverFamily.Any);
            Console.WriteLine(child.ProcessId.ToString(CultureInfo.InvariantCulture));
            Console.Out.Flush();
            return child.Exited.WaitOne(Watchdog) ? 2 : 1;
        }

        private static IPAddress[] DiagnosticLookup(string name)
        {
            switch (name)
            {
                case "lookup-failed":
                    throw new SocketException((int)SocketError.HostNotFound);
                case "invalid-reply":
                    throw new ArgumentException("diagnostic input");
            }
            if (name.StartsWith("hold-", StringComparison.Ordinal))
            {
                using var ready = EventWaitHandle.OpenExisting(EventName(name));
                using var release = EventWaitHandle.OpenExisting(EventName(name + "-release"));
                ready.Set();
                release.WaitOne();
            }
            return new[] { IPAddress.Loopback };
        }

        private static string EventName(string name) => @"Local\VT7.ResolverChecks." + name;

        private static EventWaitHandle ReadyEvent(string name) =>
            new EventWaitHandle(false, EventResetMode.ManualReset, EventName(name));

        private static T Result<T>(Task<T> task)
        {
            Require(((IAsyncResult)task).AsyncWaitHandle.WaitOne(Watchdog), "diagnostic task exceeded watchdog");
            return task.GetAwaiter().GetResult();
        }

        private static void Expect<T>(Action operation) where T : Exception
        {
            try { operation(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        private static void Require(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
        }

        private static void UnexpectedOverdue() => throw new InvalidOperationException("resolver cleanup overdue");

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool IsProcessInJob(IntPtr process, SafeFileHandle job, out bool result);
    }
}
