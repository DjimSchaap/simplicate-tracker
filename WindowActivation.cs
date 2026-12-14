using System;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace SimplicateTracker
{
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
                signal = new EventWaitHandle(false, EventResetMode.AutoReset, eventName + "." + identity.User.Value, out created, security);
            }
        }

        internal void Signal()
        {
            signal.Set();
        }

        internal void Listen(Control window, Action restore)
        {
            registration = ThreadPool.RegisterWaitForSingleObject(signal,
                (state, timedOut) => QueueRestore(window, restore), null, Timeout.Infinite, false);
        }

        private void QueueRestore(Control window, Action restore)
        {
            if (disposed)
            {
                return;
            }

            try
            {
                window.BeginInvoke(new MethodInvoker(() =>
                {
                    if (!disposed && !window.IsDisposed && !window.Disposing)
                    {
                        restore();
                    }
                }));
            }
            catch (InvalidOperationException)
            {
                // The window handle can be destroyed while a queued activation reaches the UI thread.
            }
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
