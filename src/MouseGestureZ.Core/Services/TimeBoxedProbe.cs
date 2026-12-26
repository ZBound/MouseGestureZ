using System;
using System.Threading;

namespace MouseGestureZ.Services;

/// <summary>
/// Runs a query that another process can stall (MSAA, module snapshots) on one dedicated background thread, and lets the
/// caller wait for the answer only up to a deadline. The low-level mouse hook needs a yes/no before it may return, and
/// until it returns the cursor is frozen system-wide, so nothing it calls may have an unbounded wait.
/// </summary>
public sealed class TimeBoxedProbe
{
    private sealed class Job
    {
        public required Func<bool> Work;
        public readonly object Sync = new();
        public bool Completed;
        public bool Result;
    }

    private readonly string _threadName;
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    private Job? _pending;
    private int _busy;

    public TimeBoxedProbe(string threadName) => _threadName = threadName;

    /// <summary>
    /// Returns false if the answer did not arrive in time, or if an earlier query is still stuck. A late query keeps
    /// running in the background, so whatever it caches is ready for the next call.
    /// </summary>
    public bool TryRun(Func<bool> work, int timeoutMs, out bool result)
    {
        result = false;
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false;

        var job = new Job { Work = work };
        Volatile.Write(ref _pending, job);
        if (_thread == null)
        {
            _thread = new Thread(Loop, maxStackSize: 512 * 1024) { IsBackground = true, Name = _threadName };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }
        _wake.Set();

        lock (job.Sync)
        {
            if (!job.Completed && !Monitor.Wait(job.Sync, timeoutMs))
                return false;
            if (!job.Completed)
                return false;
            result = job.Result;
            return true;
        }
    }

    private void Loop()
    {
        while (true)
        {
            _wake.WaitOne();
            var job = Interlocked.Exchange(ref _pending, null);
            if (job == null) continue;
            bool answer;
            try { answer = job.Work(); }
            catch { answer = false; }

            lock (job.Sync)
            {
                job.Result = answer;
                job.Completed = true;
                Monitor.Pulse(job.Sync);
            }
            Volatile.Write(ref _busy, 0);
        }
    }
}
