using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MacroTeclas
{
    internal sealed class PlaybackTimer : IDisposable
    {
        private sealed class TimerHandle : WaitHandle
        {
            public TimerHandle(SafeWaitHandle handle) { SafeWaitHandle = handle; }
        }

        private const uint HighResolution = 2;
        private const uint ModifyAndSynchronize = 0x00100002;
        private readonly WaitHandle timer;
        private readonly RegisteredWaitHandle registration;
        private readonly Timer fallback;

        public PlaybackTimer(Action tick)
        {
            var handle = CreateWaitableTimerEx(IntPtr.Zero, null, HighResolution, ModifyAndSynchronize);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                fallback = new Timer(_ => tick(), null, Timeout.Infinite, Timeout.Infinite);
                return;
            }

            timer = new TimerHandle(handle);
            registration = ThreadPool.RegisterWaitForSingleObject(timer, (_, timedOut) => tick(), null, Timeout.Infinite, false);
        }

        public bool Schedule(double milliseconds)
        {
            double wait = Math.Max(1, milliseconds);
            if (timer == null) return fallback.Change((int)Math.Ceiling(Math.Min(int.MaxValue, wait)), Timeout.Infinite);

            long relativeTicks = -(long)Math.Ceiling(wait * TimeSpan.TicksPerMillisecond);
            return SetWaitableTimer(timer.SafeWaitHandle, ref relativeTicks, 0, IntPtr.Zero, IntPtr.Zero, false);
        }

        public void Cancel()
        {
            if (timer != null) CancelWaitableTimer(timer.SafeWaitHandle);
            else fallback.Change(Timeout.Infinite, Timeout.Infinite);
        }

        public void Dispose()
        {
            if (timer != null)
            {
                registration.Unregister(null);
                timer.Dispose();
            }
            else fallback.Dispose();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr attributes, string name, uint flags, uint desiredAccess);

        [DllImport("kernel32.dll")]
        private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period,
            IntPtr completion, IntPtr argument, bool resume);

        [DllImport("kernel32.dll")]
        private static extern bool CancelWaitableTimer(SafeWaitHandle timer);
    }
}
