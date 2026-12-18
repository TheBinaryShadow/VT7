using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace VT7.Resolver
{
    internal sealed class ResolverMapping : SafeHandleZeroOrMinusOneIsInvalid
    {
        private ResolverMapping() : base(true) { }

        internal static ResolverMapping Open(SafeFileHandle mapping)
        {
            var view = MapViewOfFile(mapping, 0x0002 | 0x0004, 0, 0, (UIntPtr)ResolverProtocol.Capacity);
            if (view.IsInvalid) throw new Win32Exception();
            return view;
        }

        internal byte[] Read()
        {
            var bytes = new byte[ResolverProtocol.Capacity];
            Marshal.Copy(handle, bytes, 0, bytes.Length);
            GC.KeepAlive(this);
            return bytes;
        }

        internal void Write(byte[] frame)
        {
            if (frame.Length > ResolverProtocol.Capacity) throw new ArgumentOutOfRangeException(nameof(frame));
            Marshal.Copy(frame, 0, handle, frame.Length);
            GC.KeepAlive(this);
        }

        protected override bool ReleaseHandle() => UnmapViewOfFile(handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern ResolverMapping MapViewOfFile(SafeFileHandle mapping, uint access,
            uint offsetHigh, uint offsetLow, UIntPtr count);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnmapViewOfFile(IntPtr view);
    }
}
