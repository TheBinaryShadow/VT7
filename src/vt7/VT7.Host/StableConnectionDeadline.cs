using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;

namespace VT7.Host
{
    // The SSH.NET net462 assembly can end a timed-out banner read with
    // ObjectDisposedException. Keep the connect budget observable by VT7,
    // including across phase transitions, without relying on exception text.
    internal static class StableConnectionDeadline
    {
        internal static async Task ConnectAsync(SshClient client, SshStartupDeadline startup)
        {
            var budget = client.ConnectionInfo.Timeout;
            var elapsed = Stopwatch.StartNew();
            using var timeout = new CancellationTokenSource(budget);
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(startup.Token, timeout.Token);
            try
            {
                await client.ConnectAsync(operation.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is ObjectDisposedException || error is OperationCanceledException)
            {
                // Caller cancellation and an expired phase already have an owner.
                startup.Check();
                if (!timeout.IsCancellationRequested && elapsed.Elapsed < budget) throw;
                throw new SshTransportException(startup.CurrentCategory + " timeout", error);
            }
            startup.Check();
            if (timeout.IsCancellationRequested || elapsed.Elapsed >= budget)
                throw new SshTransportException(startup.CurrentCategory + " timeout");
        }
    }
}
