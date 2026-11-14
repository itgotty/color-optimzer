using System;
using System.Windows;
using System.Windows.Interop;
using ColorOptimizer.Native;

namespace ColorOptimizer.Services;

/// <summary>
/// A single system-wide hotkey bound to a window (Feature 6, "toggle with F8").
///
/// Uses <c>RegisterHotKey</c> rather than a low-level keyboard hook: the OS
/// delivers the key to us only, no callback is injected into any other process,
/// and unregistering is guaranteed on dispose. The trade-off is that a hotkey
/// already claimed by another app silently fails to register — hence
/// <see cref="IsRegistered"/>, which the UI surfaces instead of pretending the
/// key works.
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;

    private readonly HwndSource? _source;
    private readonly int _id;
    private bool _registered;
    private bool _disposed;

    /// <summary>Raised on the UI thread when the key is pressed.</summary>
    public event EventHandler? Pressed;

    /// <summary>False when another application already owns the key combination.</summary>
    public bool IsRegistered => _registered;

    public GlobalHotkey(Window window, int id, int virtualKey)
    {
        _id = id;

        if (virtualKey == 0)
            return;

        try
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
                return;

            _source = HwndSource.FromHwnd(handle);
            _source?.AddHook(Hook);

            _registered = NativeMethods.RegisterHotKey(
                handle, id, NativeMethods.MOD_NOREPEAT, (uint)virtualKey);
        }
        catch
        {
            _registered = false;
        }
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == _id)
        {
            handled = true;

            try
            {
                Pressed?.Invoke(this, EventArgs.Empty);
            }
            catch
            {
                // A failing subscriber must not break the message pump.
            }
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        try
        {
            if (_registered && _source != null)
                NativeMethods.UnregisterHotKey(_source.Handle, _id);
        }
        catch
        {
            // Best effort.
        }

        _registered = false;

        try
        {
            _source?.RemoveHook(Hook);
        }
        catch
        {
            // Best effort.
        }
    }
}
