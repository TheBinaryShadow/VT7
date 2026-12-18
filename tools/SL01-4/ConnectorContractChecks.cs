using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;

// Compiled only against the local endpoint-list prototype.
internal static class ConnectorContractChecks
{
    internal static string[] Run()
    {
        var report = new List<string>();
        Options();
        report.Add("PASS: optional address list, validation and IPv6 scope copies");
        foreach (bool refuseFirst in new[] { false, true })
        {
            report.Add(MixedFamilyDial(IPAddress.IPv6Loopback, IPAddress.Loopback, refuseFirst));
            report.Add(MixedFamilyDial(IPAddress.Loopback, IPAddress.IPv6Loopback, refuseFirst));
        }
        SyncDial();
        report.Add("PASS: one synchronous SSH connection uses the second endpoint and a failed redial clears the selection");
        report.Add(CancelDial());
        long elapsed = CancelPendingConnect();
        report.Add("PASS: cancellation joined a pending TCP dial and released its SYN_SENT socket in " +
            elapsed + " ms, with zero connections to the second endpoint");
        return report.ToArray();
    }

    private static string MixedFamilyDial(IPAddress firstAddress, IPAddress secondAddress, bool refuseFirst)
    {
        using (var first = Bind(firstAddress, 0))
        using (var second = Bind(secondAddress, ((IPEndPoint)first.LocalEndPoint).Port))
        using (var info = OptionsFor(first, firstAddress, secondAddress))
        using (var client = new SshClient(info))
        using (var cancel = new CancellationTokenSource())
        using (var identified = new ManualResetEventSlim())
        {
            if (!refuseFirst) first.Listen(2);
            second.Listen(2);
            var expected = refuseFirst ? second : first;
            var expectedAddress = ((IPEndPoint)expected.LocalEndPoint).Address;
            IPAddress selected = null;
            client.ServerIdentificationReceived += delegate
            {
                selected = info.CurrentServerAddress;
                identified.Set();
            };
            Task attempt = client.ConnectAsync(cancel.Token);
            try
            {
                Require(expected.Poll(8000000, SelectMode.SelectRead), "expected mixed-family listener was never reached");
                using (var peer = expected.Accept())
                using (var stream = new NetworkStream(peer, false))
                {
                    var banner = Encoding.ASCII.GetBytes("SSH-2.0-VT7EndpointContract\r\n");
                    stream.Write(banner, 0, banner.Length);
                    Require(identified.Wait(TimeSpan.FromSeconds(4)), "missing SSH identification on selected mixed-family peer");
                    Require(expectedAddress.Equals(selected), "selected address during SSH identification");
                }
                Failure(attempt);
                Require(expectedAddress.Equals(info.CurrentServerAddress), "selected address after peer close");
                Require((refuseFirst || !first.Poll(0, SelectMode.SelectRead)) && !second.Poll(0, SelectMode.SelectRead),
                    "unexpected additional mixed-family TCP connection");
                return "PASS: explicit order=[" + firstAddress + "," + secondAddress + "] first-refused=" + refuseFirst +
                    " connect-calls=1 first-accepts=" + (refuseFirst ? "0 second-accepts=1" : "1 second-accepts=0") +
                    " selected=" + selected;
            }
            finally
            {
                if (!attempt.IsCompleted)
                {
                    cancel.Cancel();
                    Failure(attempt);
                }
            }
        }
    }

    private static void Options()
    {
        using (var info = new PasswordConnectionInfo("localhost", "probe", "unused"))
        using (var proxy = new PasswordConnectionInfo("localhost", 22, "probe", "unused",
            ProxyTypes.Socks5, "localhost", 1080))
        {
            Require(info.HostAddresses == null && info.CurrentServerAddress == null, "default options");
            var scoped = IPAddress.Parse("fe80::1%12");
            var input = new[] { scoped };
            info.HostAddresses = input;
            scoped.ScopeId = 13;
            input[0] = IPAddress.Loopback;
            var snapshot = info.HostAddresses;
            Require(snapshot[0].ScopeId == 12, "setter must snapshot addresses and their scope");
            snapshot[0].ScopeId = 14;
            snapshot[0] = IPAddress.IPv6Loopback;
            Require(info.HostAddresses[0].ScopeId == 12, "getter must isolate mutable addresses");
            Expect<ArgumentException>(() => info.HostAddresses = new IPAddress[0]);
            Expect<ArgumentException>(() => info.HostAddresses = new IPAddress[] { null });
            Require(info.HostAddresses[0].ScopeId == 12, "failed setters must be atomic");
            Expect<InvalidOperationException>(() => proxy.HostAddresses = new[] { IPAddress.Loopback });
            info.HostAddresses = null;
            Require(info.HostAddresses == null && proxy.HostAddresses == null, "cleared options");
        }
    }

    private static void SyncDial()
    {
        var firstAddress = IPAddress.Parse("127.0.0.2");
        using (var first = Bind(firstAddress, 0))
        using (var second = Bind(IPAddress.Loopback, ((IPEndPoint)first.LocalEndPoint).Port))
        using (var identified = new ManualResetEventSlim())
        using (var info = OptionsFor(first, firstAddress, IPAddress.Loopback))
        using (var client = new SshClient(info))
        {
            second.Listen(2);
            client.ServerIdentificationReceived += delegate { identified.Set(); };
            Task attempt = Task.Run((Action)client.Connect);
            Require(second.Poll(8000000, SelectMode.SelectRead), "second endpoint was never reached");
            using (var peer = second.Accept())
            using (var stream = new NetworkStream(peer, false))
            {
                var banner = Encoding.ASCII.GetBytes("SSH-2.0-VT7EndpointContract\r\n");
                stream.Write(banner, 0, banner.Length);
                Require(identified.Wait(TimeSpan.FromSeconds(4)), "greeting on the connected socket");
                Require(IPAddress.Loopback.Equals(info.CurrentServerAddress), "selected synchronous endpoint");
                Require(info.Host == "localhost", "requested host identity");
            }
            Failure(attempt);
            Require(!second.Poll(0, SelectMode.SelectRead), "duplicate synchronous dial");

            info.HostAddresses = new[] { firstAddress };
            var error = Failure(Task.Run((Action)client.Connect)) as SocketException;
            Require(error != null && error.SocketErrorCode == SocketError.ConnectionRefused &&
                info.CurrentServerAddress == null, "failed redial kept an old endpoint");
        }
    }

    private static string CancelDial()
    {
        var firstAddress = IPAddress.Parse("127.0.0.2");
        using (var first = Bind(firstAddress, 0))
        using (var second = Bind(IPAddress.Loopback, ((IPEndPoint)first.LocalEndPoint).Port))
        using (var info = OptionsFor(first, firstAddress, IPAddress.Loopback))
        using (var client = new SshClient(info))
        using (var cancel = new CancellationTokenSource())
        {
            first.Listen(2);
            second.Listen(2);
            Require(Failure(client.ConnectAsync(new CancellationToken(true))) is OperationCanceledException &&
                !first.Poll(0, SelectMode.SelectRead) && !second.Poll(0, SelectMode.SelectRead),
                "pre-cancelled attempt dialed");
            Task attempt = client.ConnectAsync(cancel.Token);
            Require(first.Poll(4000000, SelectMode.SelectRead), "first endpoint was never reached");
            Exception error;
            using (var peer = first.Accept())
            using (var stream = new NetworkStream(peer, false))
            {
                stream.ReadTimeout = 4000;
                Require(stream.ReadByte() == 'S', "missing client greeting before cancellation");
                cancel.Cancel();
                error = Failure(attempt);
            }
            Require(!second.Poll(0, SelectMode.SelectRead), "cancelled dial reached another peer");
            return (error is OperationCanceledException ? "PASS" : "FAIL") +
                ": caller cancellation before dial and during a silent SSH greeting, second-accepts=0 greeting-cancel-result=" +
                error.GetType().Name;
        }
    }

    private static PasswordConnectionInfo OptionsFor(Socket socket, params IPAddress[] addresses)
    {
        return new PasswordConnectionInfo("localhost", ((IPEndPoint)socket.LocalEndPoint).Port, "probe", "unused")
        {
            HostAddresses = addresses,
            Timeout = TimeSpan.FromSeconds(6)
        };
    }

    private static long CancelPendingConnect()
    {
        var firstAddress = IPAddress.Parse("127.0.0.2");
        var fillers = new List<Socket>();
        var fillAttempts = new List<Task>();
        using (var first = Bind(firstAddress, 0))
        using (var second = Bind(IPAddress.Loopback, ((IPEndPoint)first.LocalEndPoint).Port))
        using (var info = OptionsFor(first, firstAddress, IPAddress.Loopback))
        using (var client = new SshClient(info))
        using (var cancel = new CancellationTokenSource())
        {
            first.Listen(1);
            second.Listen(1);
            var endpoint = (IPEndPoint)first.LocalEndPoint;
            try
            {
                // Fill just this private listener. Require an observed half-open socket
                // before testing cancellation, since a backlog size is a platform hint.
                for (int i = 0; i < 8; i++)
                {
                    var filler = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    fillers.Add(filler);
                    Task fill = Task.Factory.FromAsync(filler.BeginConnect, filler.EndConnect, endpoint, null);
                    fillAttempts.Add(fill);
                    if (!((IAsyncResult)fill).AsyncWaitHandle.WaitOne(120)) break;
                    fill.GetAwaiter().GetResult();
                }
                var existing = PendingSourcePorts(endpoint);
                Require(existing.Count > 0, "could not establish a held loopback TCP backlog");
                Task attempt = client.ConnectAsync(cancel.Token);
                try
                {
                    HashSet<int> newPorts = null;
                    WaitForSocketState(delegate
                    {
                        newPorts = PendingSourcePorts(endpoint);
                        newPorts.ExceptWith(existing);
                        return newPorts.Count == 1;
                    }, "could not observe an independent pending SSH TCP dial");
                    Require(!attempt.IsCompleted && info.CurrentServerAddress == null, "SSH dial already completed");

                    var watch = Stopwatch.StartNew();
                    cancel.Cancel();
                    Require(Failure(attempt) is OperationCanceledException, "pending dial cancellation result");
                    WaitForSocketState(() => !PendingSourcePorts(endpoint).Overlaps(newPorts), "pending socket survived cancellation");
                    Require(info.CurrentServerAddress == null && !second.Poll(0, SelectMode.SelectRead),
                        "cancelling the pending socket reached another endpoint");
                    return watch.ElapsedMilliseconds;
                }
                finally
                {
                    cancel.Cancel();
                    if (!attempt.IsCompleted) Failure(attempt);
                }
            }
            finally
            {
                foreach (var filler in fillers) filler.Dispose();
                foreach (var fill in fillAttempts)
                {
                    using (fill)
                    {
                        Require(((IAsyncResult)fill).AsyncWaitHandle.WaitOne(3000), "backlog connection did not settle");
                        try { fill.GetAwaiter().GetResult(); }
                        catch (ObjectDisposedException) { }
                        catch (SocketException) { }
                    }
                }
            }
        }
    }

    private static HashSet<int> PendingSourcePorts(IPEndPoint endpoint)
    {
        var ports = new HashSet<int>();
        foreach (var socket in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
        {
            if (socket.State == TcpState.SynSent && socket.RemoteEndPoint.Port == endpoint.Port &&
                socket.RemoteEndPoint.Address.MapToIPv6().Equals(endpoint.Address.MapToIPv6()))
                ports.Add(socket.LocalEndPoint.Port);
        }
        return ports;
    }

    private static void WaitForSocketState(Func<bool> ready, string failure)
    {
        var clock = Stopwatch.StartNew();
        while (!ready())
        {
            Require(clock.Elapsed < TimeSpan.FromSeconds(2), failure);
            Thread.Sleep(20);
        }
    }

    private static Socket Bind(IPAddress address, int port)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.ExclusiveAddressUse = true;
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
                socket.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.IPv6Only, true);
            socket.Bind(new IPEndPoint(address, port));
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    private static Exception Failure(Task attempt)
    {
        if (!((IAsyncResult)attempt).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(9)))
            throw new TimeoutException("Endpoint contract check exceeded its watchdog.");
        using (attempt)
        {
            try { attempt.GetAwaiter().GetResult(); }
            catch (Exception error) { return error; }
        }
        throw new InvalidOperationException("The test peer unexpectedly established an SSH session.");
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Missing expected exception " + typeof(T).Name);
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
}
