using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace ColorOptimizer.Services;

/// <summary>
/// Watches for bound games starting and stopping (Feature 5).
///
/// Deliberately implemented as a 2 s poll of <see cref="Process.GetProcesses"/>
/// rather than WMI (<c>Win32_ProcessStartTrace</c>) or a WinEvent hook:
///   • WMI would pull in <c>System.Management</c>, a NuGet dependency, for a
///     feature that needs one string comparison per second;
///   • <c>EVENT_SYSTEM_FOREGROUND</c> only fires when a window takes focus, so a
///     game resumed from the tray would be missed;
///   • polling only inspects names the user already bound, so it never walks
///     processes it has no business touching. It reads nothing but the
///     executable name the OS publishes for every process.
///
/// The cost is a bounded latency of one poll interval, which the spec's 500 ms
/// activation budget is measured against after detection, not before.
/// </summary>
public sealed class GameWatcher : IDisposable
{
    private const int PollIntervalMs = 2000;

    private readonly object _gate = new();
    private readonly HashSet<string> _watched = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);

    private Timer? _timer;
    private bool _disposed;

    /// <summary>Raised on the thread pool when a watched process appears.</summary>
    public event EventHandler<string>? GameStarted;

    /// <summary>Raised on the thread pool when a watched process disappears.</summary>
    public event EventHandler<string>? GameExited;

    public bool IsRunning => _timer != null;

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _timer != null)
                return;

            _timer = new Timer(Poll, null, PollIntervalMs, PollIntervalMs);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            _running.Clear();
        }
    }

    /// <summary>
    /// Replaces the watch list. Processes that vanish from the list stop being
    /// tracked; processes already running are reported on the next poll.
    /// </summary>
    public void SetWatchList(IEnumerable<string> processNames)
    {
        lock (_gate)
        {
            _watched.Clear();

            foreach (var name in processNames ?? Enumerable.Empty<string>())
            {
                var normalised = Models.AppSettings.NormaliseProcessName(name);
                if (!string.IsNullOrWhiteSpace(normalised))
                    _watched.Add(normalised);
            }

            // Forget state for anything no longer watched, so re-binding a
            // process later still fires a start event.
            _running.RemoveWhere(name => !_watched.Contains(name));
        }
    }

    private void Poll(object? state)
    {
        try
        {
            string[] watchedSnapshot;
            lock (_gate)
            {
                if (_disposed || _timer == null)
                    return;

                if (_watched.Count == 0)
                    return;

                watchedSnapshot = _watched.ToArray();
            }

            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Process[] all;

            try
            {
                all = Process.GetProcesses();
            }
            catch
            {
                return; // Transient failure; the next poll will retry.
            }

            foreach (var process in all)
            {
                try
                {
                    string exe = process.ProcessName + ".exe";
                    if (watchedSnapshot.Contains(exe, StringComparer.OrdinalIgnoreCase))
                        present.Add(exe);
                }
                catch
                {
                    // A process that exited between enumeration and read, or one
                    // we are not allowed to inspect. Both are normal.
                }
                finally
                {
                    process.Dispose();
                }
            }

            List<string> started = new();
            List<string> exited = new();

            lock (_gate)
            {
                if (_disposed)
                    return;

                foreach (var name in present)
                {
                    if (_running.Add(name))
                        started.Add(name);
                }

                foreach (var name in _running.ToArray())
                {
                    if (!present.Contains(name) && _watched.Contains(name))
                    {
                        _running.Remove(name);
                        exited.Add(name);
                    }
                }
            }

            foreach (var name in started)
                SafeRaise(GameStarted, name);

            foreach (var name in exited)
                SafeRaise(GameExited, name);
        }
        catch
        {
            // A watcher must never take the app down.
        }
    }

    private void SafeRaise(EventHandler<string>? handler, string name)
    {
        if (handler == null)
            return;

        try
        {
            handler(this, name);
        }
        catch
        {
            // Subscriber failure is not fatal.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }
}
