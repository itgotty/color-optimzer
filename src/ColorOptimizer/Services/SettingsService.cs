using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using ColorOptimizer.Models;

namespace ColorOptimizer.Services;

/// <summary>
/// Loads and saves settings as JSON in %APPDATA%\ColorOptimizer\settings.json.
///
/// Writes are debounced: dragging a slider raises hundreds of change events and
/// a synchronous file write per event makes the UI stutter (and hammers the
/// disk). <see cref="Save"/> queues a flush ~400 ms later; <see cref="Flush"/>
/// forces it immediately and is called on exit.
///
/// The directory is injectable so the persistence path can be exercised by the
/// smoke tests against a temporary folder instead of the real user profile.
/// </summary>
public sealed class SettingsService : IDisposable
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly Timer _debounce;
    private readonly string _directory;
    private readonly string _filePath;

    private AppSettings? _pending;
    private bool _dirty;
    private bool _disposed;

    public SettingsService()
        : this(null)
    {
    }

    /// <param name="directory">
    /// Folder to store settings.json in. Null means <c>%APPDATA%\ColorOptimizer</c>.
    /// </param>
    public SettingsService(string? directory)
    {
        if (directory == null)
            MigrateFromLegacyDirectory();

        _directory = directory ?? DefaultDirectory;
        _filePath = Path.Combine(_directory, "settings.json");

        _debounce = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// Where settings live. Three sources, in order:
    ///   1. the <c>COLOROPTIMIZER_DATA_DIR</c> environment variable —
    ///   2. a <c>portable.txt</c> file next to the executable (portable installs,
    ///      and the only way the app can be started without touching %APPDATA%);
    ///   3. <c>%APPDATA%\ColorOptimizer</c>.
    ///
    /// A portable.txt containing a path uses that path; an empty one means a
    /// <c>data</c> folder beside the exe.
    /// </summary>
    public static string DefaultDirectory
    {
        get
        {
            var fromEnvironment = Environment.GetEnvironmentVariable("COLOROPTIMIZER_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(fromEnvironment))
                return fromEnvironment!;

            try
            {
                var marker = Path.Combine(AppContext.BaseDirectory, "portable.txt");

                if (File.Exists(marker))
                {
                    var contents = File.ReadAllText(marker).Trim();

                    return string.IsNullOrWhiteSpace(contents)
                        ? Path.Combine(AppContext.BaseDirectory, "data")
                        : contents;
                }
            }
            catch
            {
                // Fall through to the roaming profile.
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ColorOptimizer");
        }
    }

    public string SettingsPath => _filePath;

    /// <summary>Why the last write failed, or null when it succeeded.</summary>
    public string? LastWriteError { get; private set; }

    /// <summary>
    /// Copies settings and the library once from the old "Whiter" folder, so
    /// renaming the product does not silently lose the user's looks.
    /// </summary>
    private static void MigrateFromLegacyDirectory() =>
        MigrateLegacyDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    /// <summary>
    /// Copies settings and the library once from the old product name, so renaming
    /// does not silently lose the user's looks. Split out from the caller so it can
    /// be tested against temporary folders.
    /// </summary>
    internal static bool MigrateLegacyDirectory(string appDataRoot)
    {
        try
        {
            var legacy = Path.Combine(appDataRoot, "Whiter");
            var current = Path.Combine(appDataRoot, "ColorOptimizer");

            if (!Directory.Exists(legacy) || Directory.Exists(current))
                return false;

            Directory.CreateDirectory(current);
            bool copied = false;

            foreach (var name in new[] { "settings.json", "library.json", "diagnostics.txt", "error.log" })
            {
                var from = Path.Combine(legacy, name);

                if (!File.Exists(from))
                    continue;

                File.Copy(from, Path.Combine(current, name), overwrite: false);
                copied = true;
            }

            return copied;
        }
        catch
        {
            // A failed migration must not block start-up.
            return false;
        }
    }
    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var json = File.ReadAllText(_filePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
                settings.EnsureValid();
                settings.AfterLoad();
                return settings;
            }
        }
        catch
        {
            // A corrupt file falls back to defaults rather than blocking start-up.
        }

        var fresh = new AppSettings();
        fresh.AfterLoad();
        return fresh;
    }

    /// <summary>Queues a debounced write. Safe to call from the UI thread on every change.</summary>
    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _pending = settings;
            _dirty = true;
        }

        try
        {
            _debounce.Change(400, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
            // Shutting down; Flush already ran.
        }
    }

    /// <summary>Writes immediately if anything is pending. Called on exit.</summary>
    public void Flush()
    {
        AppSettings? toWrite;
        lock (_gate)
        {
            if (!_dirty || _pending == null)
                return;

            toWrite = _pending;
            _dirty = false;
        }

        // A write can fail transiently: antivirus scanning the fresh file, another
        // process holding a handle for a moment. Retrying a few times is the
        // difference between "saved" and "silently lost", which is exactly the bug
        // this code was written to fix once already.
        string? lastError = null;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                toWrite.EnsureValid();
                Directory.CreateDirectory(_directory);

                // Write to a temp file and swap, so a crash mid-write cannot leave
                // a truncated settings.json behind. File.Move with overwrite is
                // used instead of File.Replace: ReplaceFile fails on some
                // filesystems, which silently dropped every save after the first.
                var temp = _filePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(toWrite, Options));
                File.Move(temp, _filePath, overwrite: true);

                LastWriteError = null;
                return;
            }
            catch (Exception ex)
            {
                lastError = ex.GetType().Name + ": " + ex.Message;

                try
                {
                    Thread.Sleep(60);
                }
                catch
                {
                    // Ignore.
                }
            }
        }

        LastWriteError = lastError;
    }

    /// <summary>Immediate, synchronous write — used when the user clicks Apply.</summary>
    public void SaveNow(AppSettings settings)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _pending = settings;
            _dirty = true;
        }

        Flush();
    }

    public void Dispose()
    {
        Flush();

        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
        }

        _debounce.Dispose();
    }
}
