using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ColorOptimizer.Services;

/// <summary>
/// Keeps one running copy per settings folder. Two copies would fight over the
/// same screen: each one overwrites the other's colour matrix and gamma ramp.
///
/// The name is derived from the data directory, so a portable or test copy with
/// its own settings does not block the normal installation.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showSignal;
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle showSignal, bool isFirst)
    {
        _mutex = mutex;
        _showSignal = showSignal;
        IsFirst = isFirst;
    }

    /// <summary>True when no other copy is running for this key.</summary>
    public bool IsFirst { get; }

    public static SingleInstance Acquire(string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToUpperInvariant())));
        var name = @"Local\ColorOptimizer-" + hash.Substring(0, 16);

        // Only existence matters, so the mutex is never owned and never has to be
        // released: Windows removes it when the last handle closes, even after a crash.
        var mutex = new Mutex(false, name, out bool createdNew);
        var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show");

        return new SingleInstance(mutex, showSignal, createdNew);
    }

    /// <summary>Asks the first copy to bring its window to the front.</summary>
    public void SignalFirst() => _showSignal.Set();

    /// <summary>Runs <paramref name="onShow"/> (on a pool thread) for every later start.</summary>
    public void Listen(Action onShow)
    {
        _wait?.Unregister(null);
        _wait = ThreadPool.RegisterWaitForSingleObject(
            _showSignal, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _wait = null;
        _showSignal.Dispose();
        _mutex.Dispose();
    }
}
