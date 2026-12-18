using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;

// Reference behavior of a single, unmodified SSH.NET ConnectAsync("localhost").
// A listener on each family can distinguish the first and second destinations
// without changing the hosts file, adapter settings or the library.
public static class HostnameFallbackOracle
{
    private enum Scenario { BothListening, FirstRefused, FirstWithholdsBanner }

    public static string[] Run()
    {
        IPAddress[] order = Dns.GetHostAddresses("localhost").Distinct().ToArray();
        if (order.Length != 2 || !order.Contains(IPAddress.Loopback) ||
            !order.Contains(IPAddress.IPv6Loopback))
            throw new InvalidOperationException("The hostname oracle requires both native localhost families.");

        var report = new List<string>();
        foreach (Scenario scenario in Enum.GetValues(typeof(Scenario)))
            report.Add(RunCase(order, scenario));
        return report.ToArray();
    }

    private static string RunCase(IPAddress[] order, Scenario scenario)
    {
        using (var first = Bind(order[0], 0))
        using (var second = Bind(order[1], ((IPEndPoint)first.LocalEndPoint).Port))
        {
            bool refused = scenario == Scenario.FirstRefused;
            bool silent = scenario == Scenario.FirstWithholdsBanner;
            // A bound, non-listening socket reserves the refused endpoint.
            if (!refused) first.Listen(4);
            second.Listen(4);
            int port = ((IPEndPoint)second.LocalEndPoint).Port;
            if (refused) VerifyRefusal(order[0], port);

            using (var info = new PasswordConnectionInfo("localhost", port, "fixture", "unused")
                { Timeout = TimeSpan.FromSeconds(silent ? 2 : 8) })
            using (var client = new SshClient(info))
            using (var identified = new ManualResetEventSlim())
            using (var cancel = new CancellationTokenSource())
            {
                client.ServerIdentificationReceived += delegate { identified.Set(); };
                client.HostKeyReceived += delegate(object sender, HostKeyEventArgs e) { e.CanTrust = false; };
                var elapsed = Stopwatch.StartNew();
                Task connect = client.ConnectAsync(cancel.Token);
                var expected = refused ? second : first;
                Exception result;
                try
                {
                    var clock = Stopwatch.StartNew();
                    while (!expected.Poll(20000, SelectMode.SelectRead))
                    {
                        if (connect.IsCompleted || clock.Elapsed >= TimeSpan.FromSeconds(10))
                            throw new InvalidOperationException("Expected hostname listener was never reached: " + scenario);
                    }
                    using (var peer = expected.Accept())
                    {
                        if (silent)
                        {
                            if (!((IAsyncResult)connect).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
                                throw new TimeoutException("Silent hostname peer did not time out.");
                        }
                        else
                        {
                            var banner = Encoding.ASCII.GetBytes("SSH-2.0-VT7HostnameOracle\r\n");
                            using (var stream = new NetworkStream(peer, false))
                                stream.Write(banner, 0, banner.Length);
                            if (!identified.Wait(TimeSpan.FromSeconds(3)))
                                throw new InvalidOperationException("Library did not identify the expected hostname peer.");
                        }
                    }
                    result = AwaitFailure(connect);
                }
                finally
                {
                    if (!connect.IsCompleted)
                    {
                        cancel.Cancel();
                        // Closing the listeners also releases a connection queued on the wrong address.
                        second.Close();
                        first.Close();
                        AwaitFailure(connect);
                    }
                    if (connect.IsCompleted) connect.Dispose();
                }
                if (identified.IsSet == silent || (silent && elapsed.Elapsed < info.Timeout - TimeSpan.FromMilliseconds(100)))
                    throw new InvalidOperationException("Unexpected hostname failure boundary for " + scenario, result);
                if ((!refused && first.Poll(0, SelectMode.SelectRead)) || second.Poll(0, SelectMode.SelectRead))
                    throw new InvalidOperationException("Unexpected additional TCP connection for " + scenario);
                var socketError = result as SocketException;
                return "hostname." + scenario + " PASS first-family=" + order[0].AddressFamily +
                    " second-family=" + order[1].AddressFamily + " connect-calls=1 first-accepts=" +
                    (refused ? "0 second-accepts=1 first-control=ConnectionRefused" : "1 second-accepts=0") +
                    " identification=" + identified.IsSet + " elapsed-ms=" + elapsed.ElapsedMilliseconds +
                    " result=" + result.GetType().Name +
                    (socketError == null ? "" : "/" + socketError.SocketErrorCode);
            }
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

    private static void VerifyRefusal(IPAddress address, int port)
    {
        using (var control = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp))
        {
            try { control.Connect(new IPEndPoint(address, port)); }
            catch (SocketException error)
            {
                if (error.SocketErrorCode == SocketError.ConnectionRefused) return;
                throw;
            }
        }
        throw new InvalidOperationException("The reserved endpoint accepted the refusal control.");
    }

    private static Exception AwaitFailure(Task connect)
    {
        if (!((IAsyncResult)connect).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("SSH.NET hostname check exceeded its watchdog.");
        try { connect.GetAwaiter().GetResult(); }
        catch (Exception error) { return error; }
        throw new InvalidOperationException("An unauthenticated fixture established an SSH session.");
    }
}
