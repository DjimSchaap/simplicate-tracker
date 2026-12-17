using System;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using Avalonia.Threading;

namespace SimplicateTracker
{
    [SupportedOSPlatform("windows")]
    internal sealed class WindowActivation : IDisposable
    {
        private readonly EventWaitHandle signal;
        private RegisteredWaitHandle registration;
        private volatile bool disposed;

        internal WindowActivation(string eventName = @"Local\Simplicate.TimeTracker.Activate")
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                var security = new EventWaitHandleSecurity();
                security.AddAccessRule(new EventWaitHandleAccessRule(identity.User, EventWaitHandleRights.FullControl, AccessControlType.Allow));
                bool created;
                signal = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, eventName + "." + identity.User.Value, out created, security);
            }
        }

        internal void Signal()
        {
            signal.Set();
        }

        internal void Listen(Action restore)
        {
            registration = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!disposed)
                        restore();
                });
            }, null, Timeout.Infinite, false);
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            if (registration != null)
            {
                registration.Unregister(null);
            }
            signal.Dispose();
        }
    }
}
