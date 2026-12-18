using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;
using Renci.SshNet;

// Developer experiment against the pinned net462 binary on .NET Framework.
// The trial refusal rule below is deliberately local to this executable.
internal static class NumericFallbackProbe
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static readonly string[] Addresses = { "127.0.0.2", "127.0.0.1" };

#if ORDERED_ENDPOINTS
    // The local prototype exposes the address of the socket SSH actually used.
    private static int? SelectedIndex(ConnectionInfo connection)
    {
        var address = connection.CurrentServerAddress;
        if (address == null) return null;
        return Array.IndexOf(Addresses, address.ToString());
    }
#endif

    private static string FileDigest(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    private static Dictionary<string, string> LoadedDependencies()
    {
        var result = new Dictionary<string, string>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic || assembly == Assembly.GetExecutingAssembly()) continue;
            string name = assembly.GetName().Name + ".dll";
            if (!assembly.GlobalAssemblyCache || File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name)))
                result.Add(name, FileDigest(assembly.Location));
        }
        return result;
    }

    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--identity")
        {
            var assembly = typeof(SshClient).Assembly;
            Console.WriteLine(Json.Serialize(new { assembly = assembly.FullName, sha256 = FileDigest(assembly.Location),
                clr = Environment.Version.ToString(), x64 = Environment.Is64BitProcess }));
            return 0;
        }
        if (args.Length == 1 && args[0] == "--hostname-oracle")
        {
            Console.WriteLine(Json.Serialize(HostnameFallbackOracle.Run()));
            return 0;
        }
#if ORDERED_ENDPOINTS
        if (args.Length == 1 && args[0] == "--connector-contract")
        {
            Console.WriteLine(Json.Serialize(ConnectorContractChecks.Run()));
            return 0;
        }
        if (args.Length != 2 && args.Length != 3) return 2;
        var candidates = Array.ConvertAll(Addresses, IPAddress.Parse);
        if (args.Length == 3)
        {
            int approved;
            if (!int.TryParse(args[2], out approved) || approved < 0 || approved >= candidates.Length)
                return 2;
            candidates = new[] { candidates[approved] };
        }
#else
        if (args.Length != 2) return 2;
#endif
        int port = int.Parse(args[0], CultureInfo.InvariantCulture);
        string trustedKey = args[1];
        var clock = Stopwatch.StartNew();
        var budget = TimeSpan.FromSeconds(8);
        for (int index = 0; index < Addresses.Length; index++)
        {
            TimeSpan remaining = budget - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) return 3;
            bool identified = false;
            bool sawKey = false;
            bool trusted = false;
            bool connected = false;
            bool retry = false;
            int? socketAfterConnect = null;
            int? socketAtKey = null;
            bool originalHostname = false;
            var errors = new List<string>();
            using (var method = new PasswordAuthenticationMethod("vt7-loopback", "fixture-only"))
            {
#if ORDERED_ENDPOINTS
                var connection = new ConnectionInfo("localhost", port, "vt7-loopback", method);
                connection.HostAddresses = candidates;
#else
                var connection = new ConnectionInfo(Addresses[index], port, "vt7-loopback", method);
#endif
                connection.Timeout = remaining;
                using (var client = new SshClient(connection))
                {
                    client.ServerIdentificationReceived += delegate { identified = true; };
                    client.HostKeyReceived += delegate(object sender, Renci.SshNet.Common.HostKeyEventArgs e)
                    {
                        sawKey = true;
                        originalHostname = connection.Host == "localhost";
#if ORDERED_ENDPOINTS
                        socketAtKey = SelectedIndex(connection);
#endif
                        trusted = Convert.ToBase64String(e.HostKey) == trustedKey;
                        e.CanTrust = trusted;
                    };
                    try
                    {
                        client.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                        connected = client.IsConnected && connection.IsAuthenticated;
                    }
                    catch (Exception failure)
                    {
                        for (var error = failure; error != null; error = error.InnerException)
                        {
                            var socket = error as SocketException;
                            var ssh = error as Renci.SshNet.Common.SshConnectionException;
                            string detail = "";
                            if (socket != null) detail = "/" + socket.SocketErrorCode;
                            if (ssh != null) detail = "/" + ssh.DisconnectReason;
                            errors.Add(error.GetType().Name + detail);
                        }
#if !ORDERED_ENDPOINTS
                        var direct = failure as SocketException;
                        retry = !identified && !sawKey && direct != null &&
                            direct.SocketErrorCode == SocketError.ConnectionRefused &&
                            index + 1 < Addresses.Length && clock.Elapsed < budget;
#endif
                    }
#if ORDERED_ENDPOINTS
                    socketAfterConnect = SelectedIndex(connection);
#endif
                }
            }
            Console.WriteLine(Json.Serialize(new { index, identified, sawKey, trusted, connected, retry, errors,
                originalHostname, socketAtKey, socketAfterConnect, loaded = retry ? null : LoadedDependencies() }));
            if (!retry) return 0;
        }
        return 2;
    }
}
