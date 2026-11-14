using System;
using System.Threading;
using ColorOptimizer.Models;
using ColorOptimizer.Native;

namespace ColorOptimizer.Services;

/// <summary>
/// "See in the dark" while a key is held (Feature 10).
///
/// The boost is a gamma-ramp change, not an overlay, so it costs nothing per
/// frame and releases instantly. State is polled every 20 ms with
/// <c>GetAsyncKeyState</c> rather than installed as a keyboard hook: no hook
/// chain, no callback into other processes, and nothing to leak if the process
/// is killed mid-boost.
///
/// ⚠ This is the one feature with a real ban risk. It changes what the screen
/// shows in a way other players can notice and report, and it can be used to
/// gain an advantage in games that forbid it. The warning the UI shows is not
/// decorative; it is the honest description of that risk.
/// </summary>
public sealed class DarkBoostService : IDisposable
{
    private const int PollIntervalMs = 20;

    /// <summary>Poll rate while the window is minimised: still responsive, far cheaper.</summary>
    private const int IdlePollIntervalMs = 80;

    private readonly object _gate = new();
    private readonly Action<float, double, string> _setBoost;
    private readonly Func<int, bool> _isKeyDown;

    private Timer? _timer;
    private DarkBoostSettings? _settings;
    private Func<double>? _gammaProvider;
    private bool _active;
    private bool _enabled;
    private bool _disposed;

    public DarkBoostService(ColorEffectEngine engine)
        : this(
            (engine ?? throw new ArgumentNullException(nameof(engine))).SetBoost,
            key => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0)
    {
    }

    /// <summary>
    /// Test seam: the boost sink and the key-state source are both injectable, so
    /// the hold/release state machine can be exercised without touching the
    /// screen and without synthesising real keystrokes (which would move the
    /// user's actual keyboard state).
    /// </summary>
    internal DarkBoostService(Action<float, double, string> setBoost, Func<int, bool> isKeyDown)
    {
        _setBoost = setBoost ?? throw new ArgumentNullException(nameof(setBoost));
        _isKeyDown = isKeyDown ?? throw new ArgumentNullException(nameof(isKeyDown));
    }

    /// <summary>Raised (on the thread pool) when the boost turns on or off.</summary>
    public event EventHandler<bool>? BoostChanged;

    public bool IsActive
    {
        get
        {
            lock (_gate)
                return _active;
        }
    }

    /// <summary>
    /// Applies the current configuration. <paramref name="gammaProvider"/> is read
    /// on every poll so the boost composes with whatever the Fine Tune slider is
    /// set to, instead of fighting it.
    /// </summary>
    public void Configure(bool enabled, DarkBoostSettings settings, Func<double> gammaProvider)
    {
        lock (_gate)
        {
            _enabled = enabled;
            _settings = settings;
            _gammaProvider = gammaProvider;

            if (!enabled)
                _active = false;
        }

        if (!enabled)
            Release();
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _timer != null)
                return;

            _timer = new Timer(Poll, null, PollIntervalMs, PollIntervalMs);
        }
    }

    /// <summary>
    /// Slows the key poll while the window is minimised. The feature keeps
    /// working — pausing it would break Dark Boost exactly when a game is in the
    /// foreground and the window is out of the way.
    /// </summary>
    public void SetIdle(bool idle)
    {
        lock (_gate)
        {
            if (_disposed || _timer == null)
                return;

            var interval = idle ? IdlePollIntervalMs : PollIntervalMs;
            _timer.Change(interval, interval);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }

        Release();
    }

    private void Poll(object? state)
    {
        try
        {
            DarkBoostSettings? settings;
            Func<double>? gammaProvider;
            bool enabled;
            bool wasActive;

            lock (_gate)
            {
                if (_disposed || _timer == null)
                    return;

                settings = _settings;
                gammaProvider = _gammaProvider;
                enabled = _enabled;
                wasActive = _active;
            }

            if (!enabled || settings == null)
            {
                if (wasActive)
                    Release();

                return;
            }

            // "Always on" skips the key entirely: the boost is simply held.
            if (settings.AlwaysOn)
            {
                if (!wasActive)
                {
                    lock (_gate)
                        _active = true;

                    double baseGamma = gammaProvider?.Invoke() ?? 1.0;
                    float gamma = (float)(baseGamma * settings.GammaBoost());
                    _setBoost(settings.GainBoost(), gamma, settings.Tint);

                    try
                    {
                        BoostChanged?.Invoke(this, true);
                    }
                    catch
                    {
                        // Subscriber failure is not fatal.
                    }
                }

                return;
            }

            int vk = VirtualKeys.FromName(settings.Hotkey);
            if (vk == 0)
                return;

            bool held = _isKeyDown(vk);

            if (held == wasActive)
                return;

            if (held)
            {
                lock (_gate)
                    _active = true;

                double baseGamma = gammaProvider?.Invoke() ?? 1.0;
                float gamma = (float)(baseGamma * settings.GammaBoost());
                _setBoost(settings.GainBoost(), gamma, settings.Tint);
            }
            else
            {
                lock (_gate)
                    _active = false;

                Release();
            }

            try
            {
                BoostChanged?.Invoke(this, held);
            }
            catch
            {
                // Subscriber failure is not fatal.
            }
        }
        catch
        {
            // Never let the poll loop take the app down.
        }
    }

    private void Release()
    {
        double gamma = 1.0;

        try
        {
            gamma = _gammaProvider?.Invoke() ?? 1.0;
        }
        catch
        {
            // Fall through with a neutral gamma.
        }

        _setBoost(1f, gamma, "White");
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
            _active = false;
        }

        Release();
    }
}

/// <summary>
/// Minimal virtual-key name table for the keys a user might pick as a hold key.
/// Deliberately small: an exhaustive table would invite people to bind F12, Win
/// or a key another overlay needs.
/// </summary>
public static class VirtualKeys
{
    private static readonly (string Name, int Code)[] Map =
    {
        ("LMenu", 0xA4),        // Left Alt
        ("RMenu", 0xA5),        // Right Alt
        ("LControl", 0xA2),     // Left Ctrl
        ("RControl", 0xA3),
        ("LShift", 0xA0),       // Left Shift
        ("RShift", 0xA1),
        ("Space", 0x20),
        ("Tab", 0x09),
        ("F1", 0x70), ("F2", 0x71), ("F3", 0x72), ("F4", 0x73),
        ("F5", 0x74), ("F6", 0x75), ("F7", 0x76), ("F8", 0x77),
        ("F9", 0x78), ("F10", 0x79), ("F11", 0x7A), ("F12", 0x7B),
        ("Mouse4", 0x05), ("Mouse5", 0x06),
        ("CapsLock", 0x14)
    };

    public static readonly string[] Names = BuildNames();

    private static string[] BuildNames()
    {
        var names = new string[Map.Length];
        for (int i = 0; i < Map.Length; i++)
            names[i] = Map[i].Name;
        return names;
    }

    public static int FromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return 0;

        foreach (var (keyName, code) in Map)
        {
            if (string.Equals(keyName, name, StringComparison.OrdinalIgnoreCase))
                return code;
        }

        return 0;
    }

    public static string ToDisplay(string? name) => name switch
    {
        "LMenu" => "Left Alt",
        "RMenu" => "Right Alt",
        "LControl" => "Left Ctrl",
        "RControl" => "Right Ctrl",
        "LShift" => "Left Shift",
        "RShift" => "Right Shift",
        "Mouse4" => "Mouse 4",
        "Mouse5" => "Mouse 5",
        null or "" => "Left Alt",
        _ => name
    };
}
