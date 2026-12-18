using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace VT7.Resolver
{
    // The calling worker owns launch, wait and teardown as one operation.
    internal sealed class ResolverProcess : IDisposable
    {
        private readonly ResolverMapping _view;
        private readonly ResolverWaitHandle _exited;
        private readonly Guid _id;
        private readonly ResolverFamily _family;
        internal static readonly object InheritanceGate = new object();

        private ResolverProcess(ResolverMapping view, SafeWaitHandle child, int pid, Guid id, ResolverFamily family)
        {
            _view = view;
            _exited = new ResolverWaitHandle(child);
            ProcessId = pid;
            _id = id;
            _family = family;
        }

        internal int ProcessId { get; }
        internal WaitHandle Exited => _exited;

        internal static (ResolverStatus Status, IPAddress[] Addresses) Resolve(string executable, string name,
            ResolverFamily family, TimeSpan budget, CancellationToken cancellation, Action cleanupOverdue,
            Action<ResolverProcess>? observeStarted = null)
        {
            if (budget <= TimeSpan.Zero || budget.TotalMilliseconds > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(budget));
            return ResolveUntil(executable, name, family,
                Stopwatch.GetTimestamp() + (long)(budget.TotalSeconds * Stopwatch.Frequency),
                cancellation, cleanupOverdue, observeStarted);
        }

        internal static (ResolverStatus Status, IPAddress[] Addresses) ResolveUntil(string executable, string name,
            ResolverFamily family, long deadline, CancellationToken cancellation, Action cleanupOverdue,
            Action<ResolverProcess>? observeStarted = null)
        {
            long cancelledAt = long.MaxValue;
            using var registration = cancellation.Register(() => Interlocked.Exchange(ref cancelledAt, Stopwatch.GetTimestamp()));

            void CheckDeadline()
            {
                if (Interlocked.Read(ref cancelledAt) < deadline)
                    cancellation.ThrowIfCancellationRequested();
                if (Stopwatch.GetTimestamp() >= deadline)
                    throw new TimeoutException("name resolution timeout");
                cancellation.ThrowIfCancellationRequested();
            }

            CheckDeadline();
            using var process = Start(executable, name, family, CheckDeadline);
            try
            {
                observeStarted?.Invoke(process);
                var handles = new[] { cancellation.WaitHandle, process.Exited };
                while (true)
                {
                    CheckDeadline();
                    var remaining = Until(deadline);
                    int milliseconds = (int)Math.Max(0, Math.Ceiling(remaining.TotalMilliseconds));
                    if (WaitHandle.WaitAny(handles, milliseconds) != WaitHandle.WaitTimeout) break;
                }
                CheckDeadline();
                var result = process.ReadReply();
                CheckDeadline();
                return result;
            }
            finally
            {
                if (!process.Exited.WaitOne(0))
                {
                    var trigger = Math.Min(Stopwatch.GetTimestamp(), Math.Min(Interlocked.Read(ref cancelledAt), deadline));
                    var remaining = Until(trigger + 2 * Stopwatch.Frequency);
                    process.Stop(remaining, cleanupOverdue);
                }
            }
        }

        private static TimeSpan Until(long timestamp) =>
            TimeSpan.FromSeconds((double)(timestamp - Stopwatch.GetTimestamp()) / Stopwatch.Frequency);

        internal static ResolverProcess Start(string executable, string name, ResolverFamily family, Action? checkBeforeLaunch = null)
        {
            if (!Path.IsPathRooted(executable) || Path.GetFullPath(executable) != executable)
                throw new ArgumentException("Expected an absolute resolver path.", nameof(executable));
            var id = Guid.NewGuid();
            var frame = ResolverProtocol.WriteRequest(id, name, family);
            using var section = CreateFileMappingW(new IntPtr(-1), IntPtr.Zero, 0x04, 0, ResolverProtocol.Capacity, null);
            if (section.IsInvalid) throw new Win32Exception();
            var view = ResolverMapping.Open(section);
            try
            {
                view.Write(frame);
                lock (InheritanceGate)
                {
                    checkBeforeLaunch?.Invoke();
                    return Launch(executable, section, view, id, family);
                }
            }
            catch
            {
                view.Dispose();
                throw;
            }
        }

        internal (ResolverStatus Status, IPAddress[] Addresses) ReadReply()
        {
            if (!_exited.WaitOne(0)) throw new InvalidOperationException("The resolver is still running.");
            if (!GetExitCodeProcess(_exited.SafeWaitHandle, out uint exitCode)) throw new Win32Exception();
            if (exitCode != 0) throw new IOException("Resolver process failed.");
            return ResolverProtocol.ReadReply(_view.Read(), _id, _family);
        }

        private void Stop(TimeSpan remaining, Action cleanupOverdue)
        {
            if (_exited.WaitOne(0)) return;
            // A natural exit may race TerminateProcess. Only the original handle
            // signalling proves that the helper has gone away.
            TerminateProcess(_exited.SafeWaitHandle, 3);
            if (!_exited.WaitOne(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero))
            {
                try { cleanupOverdue(); }
                finally { _exited.WaitOne(); }
            }
        }

        public void Dispose()
        {
            try { Stop(TimeSpan.Zero, () => { }); }
            finally
            {
                _exited.Dispose();
                _view.Dispose();
            }
        }

        private static ResolverProcess Launch(string executable, SafeFileHandle section,
            ResolverMapping view, Guid id, ResolverFamily family)
        {
            using var nul = CreateFileW(@"\\.\NUL", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (nul.IsInvalid) throw new Win32Exception();
            var current = GetCurrentProcess();
            using var mapping = Inherit(current, section.DangerousGetHandle(), 0, 2);
            using var parent = Inherit(current, current, 0x00100000, 0); // SYNCHRONIZE
            using var stdio = Inherit(current, nul.DangerousGetHandle(), 0, 2);
            var handles = new[] { mapping.DangerousGetHandle(), parent.DangerousGetHandle(), stdio.DangerousGetHandle() };
            var command = new StringBuilder("\"" + executable + "\" " +
                handles[0].ToInt64().ToString(CultureInfo.InvariantCulture) + " " +
                handles[1].ToInt64().ToString(CultureInfo.InvariantCulture));
            var systemRoot = Path.GetDirectoryName(Environment.SystemDirectory);
            if (string.IsNullOrEmpty(systemRoot)) throw new IOException("Windows directory is unavailable.");
            var environment = Marshal.StringToHGlobalUni("SystemRoot=" + systemRoot + "\0windir=" + systemRoot + "\0\0");
            IntPtr attributes = IntPtr.Zero;
            IntPtr handleList = IntPtr.Zero;
            bool initialized = false;
            try
            {
                IntPtr bytes = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref bytes);
                if (bytes == IntPtr.Zero) throw new Win32Exception();
                attributes = Marshal.AllocHGlobal(bytes);
                if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref bytes)) throw new Win32Exception();
                initialized = true;
                handleList = Marshal.AllocHGlobal(handles.Length * IntPtr.Size);
                Marshal.Copy(handles, 0, handleList, handles.Length);
                if (!UpdateProcThreadAttribute(attributes, 0, new IntPtr(0x00020002),
                    handleList, new IntPtr(handles.Length * IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                    throw new Win32Exception();

                var startup = new StartupInfoEx
                {
                    Info = new StartupInfo
                    {
                        Size = Marshal.SizeOf(typeof(StartupInfoEx)),
                        Flags = 0x00000100, // STARTF_USESTDHANDLES
                        StdInput = handles[2],
                        StdOutput = handles[2],
                        StdError = handles[2]
                    },
                    Attributes = attributes
                };
                const uint CreateFlags = 0x00080000 | 0x08000000 | 0x00000400; // extended, hidden, Unicode
                if (!CreateProcessW(executable, command, IntPtr.Zero, IntPtr.Zero, true, CreateFlags,
                    environment, Path.GetDirectoryName(executable)!, ref startup, out var created))
                    throw new Win32Exception();
                using var thread = new SafeFileHandle(created.Thread, true);
                var child = new SafeWaitHandle(created.Process, true);
                try { return new ResolverProcess(view, child, created.ProcessId, id, family); }
                catch
                {
                    using (child)
                    {
                        TerminateProcess(child, 3);
                        WaitForSingleObject(child, uint.MaxValue);
                    }
                    throw;
                }
            }
            finally
            {
                if (initialized) DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(handleList);
                Marshal.FreeHGlobal(attributes);
                Marshal.FreeHGlobal(environment);
            }
        }

        private static SafeFileHandle Inherit(IntPtr current, IntPtr source, uint access, uint options)
        {
            if (!DuplicateHandle(current, source, current, out var duplicate, access, true, options))
                throw new Win32Exception();
            return duplicate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            internal int Size;
            internal IntPtr Reserved, Desktop, Title;
            internal int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
            internal short ShowWindow, ReservedSize;
            internal IntPtr ReservedBytes, StdInput, StdOutput, StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfoEx { internal StartupInfo Info; internal IntPtr Attributes; }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo { internal IntPtr Process, Thread; internal int ProcessId, ThreadId; }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileMappingW(IntPtr file, IntPtr security, uint protection,
            uint high, int size, string? name);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint sharing,
            IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess,
            out SafeFileHandle target, uint access, bool inherit, uint options);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr attributes, int count,
            int flags, ref IntPtr bytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr attributes, int flags, IntPtr attribute,
            IntPtr value, IntPtr size, IntPtr previous, IntPtr returnedSize);

        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr attributes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processSecurity,
            IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string workingDirectory,
            ref StartupInfoEx startup, out ProcessInfo process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(SafeWaitHandle process, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(SafeWaitHandle process, out uint exitCode);

        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(SafeWaitHandle process, uint milliseconds);
    }
}
