using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace VT7.Resolver
{
    internal sealed class ResolverWaitHandle : WaitHandle
    {
        internal ResolverWaitHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }
}
