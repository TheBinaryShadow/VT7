using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace VT7.Resolver
{
    internal static class Program
    {
        private static int Main(string[] args) => Run(args, Dns.GetHostAddresses);

        internal static int Run(string[] args, Func<string, IPAddress[]> lookup)
        {
            if (args.Length != 2 || !ReadHandle(args[0], out var mappingHandle) ||
                !ReadHandle(args[1], out var parentHandle) || mappingHandle == parentHandle) return 2;

            using var parent = new ResolverWaitHandle(new SafeWaitHandle(parentHandle, true));
            try
            {
                if (parent.WaitOne(0)) return 3;
                using var mapping = new SafeFileHandle(mappingHandle, true);
                using var view = ResolverMapping.Open(mapping);
                var request = ResolverProtocol.ReadRequest(view.Read());
                using var finished = new ManualResetEvent(false);
                byte[]? reply = null;
                var worker = new Thread(() =>
                {
                    try
                    {
                        var addresses = ResolverProtocol.SelectUsable(lookup(request.Name), request.Family);
                        var status = addresses.Length > 0 ? ResolverStatus.Success : ResolverStatus.NoMatchingAddress;
                        reply = ResolverProtocol.WriteReply(request.Id, status, addresses);
                    }
                    catch (SocketException)
                    {
                        reply = ResolverProtocol.WriteReply(request.Id, ResolverStatus.LookupFailed, Array.Empty<IPAddress>());
                    }
                    catch (ArgumentException) { }
                    finally { finished.Set(); }
                }) { IsBackground = true };
                worker.Start();

                // Parent lifetime wins when both events are signalled. No lookup
                // result is committed while the parent is gone.
                if (WaitHandle.WaitAny(new WaitHandle[] { parent, finished }) == 0 || parent.WaitOne(0))
                {
                    // The Windows resolver call may still be blocked on the worker.
                    Environment.Exit(3);
                    return 3;
                }
                worker.Join();
                if (reply == null) return 2;
                view.Write(reply);
                return 0;
            }
            catch (Exception error) when (error is IOException || error is ArgumentException ||
                error is InvalidDataException || error is Win32Exception || error is InvalidOperationException ||
                error is UnauthorizedAccessException || error is AbandonedMutexException ||
                error is WaitHandleCannotBeOpenedException)
            {
                return 2;
            }
        }

        private static bool ReadHandle(string argument, out IntPtr handle)
        {
            bool parsed = long.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out long value);
            handle = parsed && value > 0 ? new IntPtr(value) : IntPtr.Zero;
            return handle != IntPtr.Zero;
        }
    }
}
