#if VT7_ORDERED_DNS
using System;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Threading;
using VT7.Resolver;

namespace VT7.Host
{
    internal static class SshDnsStartup
    {
        internal const string TimeoutCategory = "name resolution timeout";

        internal static IPAddress[] Resolve(SshConnectionOptions options, long deadline, CancellationToken cancellation,
            Action cleanupOverdue, string? diagnosticHelper = null, Action<int>? observeHelper = null)
        {
            var family = options.AddressFamily switch
            {
                SshAddressFamily.Any => ResolverFamily.Any,
                SshAddressFamily.IPv4 => ResolverFamily.IPv4,
                SshAddressFamily.IPv6 => ResolverFamily.IPv6,
                _ => throw new ArgumentOutOfRangeException(nameof(options)),
            };
            string host = options.Host;
            bool bracketed = host.Length > 2 && host[0] == '[' && host[host.Length - 1] == ']';
            cancellation.ThrowIfCancellationRequested();
            if (IPAddress.TryParse(bracketed ? host.Substring(1, host.Length - 2) : host, out var address))
            {
                var usable = ResolverProtocol.SelectUsable(new[] { address }, family);
                if (usable.Length == 0) throw new SshTransportException("address-family resolution");
                return usable;
            }
            if (bracketed) throw new SshTransportException("name resolution failed");

            var executable = diagnosticHelper ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VT7.Resolver.exe");
            try
            {
                var reply = ResolverProcess.ResolveUntil(executable, host, family, deadline, cancellation, cleanupOverdue,
                    observeHelper == null ? null : new Action<ResolverProcess>(child => observeHelper(child.ProcessId)));
                if (reply.Status == ResolverStatus.NoMatchingAddress)
                    throw new SshTransportException("address-family resolution");
                if (reply.Status != ResolverStatus.Success)
                    throw new SshTransportException("name resolution failed");
                // Forced families keep the existing first-matching-address behavior.
                return family == ResolverFamily.Any ? reply.Addresses : new[] { reply.Addresses[0] };
            }
            catch (TimeoutException error) { throw new SshTransportException(TimeoutCategory, error); }
            catch (Exception error) when (error is IOException || error is InvalidDataException ||
                error is ArgumentException || error is Win32Exception || error is UnauthorizedAccessException)
            {
                throw new SshTransportException("name resolution failed", error);
            }
        }
    }
}
#endif
