using System;
using System.Collections.Generic;
using System.Linq;
using ColorOptimizer.Models;

namespace ColorOptimizer.Services;

/// <summary>
/// CRUD over the user's looks (Feature 5). Keeps <see cref="AppSettings"/> as
/// the single source of truth and raises <see cref="Changed"/> so the UI can
/// refresh without polling.
/// </summary>
public sealed class PresetService
{
    private readonly AppSettings _settings;
    private readonly SettingsService _store;

    public PresetService(AppSettings settings, SettingsService store)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>Raised after any add, rename, delete or binding change.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<LookPreset> Presets => _settings.Presets;

    /// <summary>Every process name currently bound to any look.</summary>
    public IEnumerable<string> WatchedProcesses =>
        _settings.Presets.SelectMany(p => p.Processes).Distinct(StringComparer.OrdinalIgnoreCase);

    public LookPreset Create(string name)
    {
        var preset = _settings.CaptureAs(name);
        preset.Id = Guid.NewGuid().ToString("N");
        _settings.Presets.Add(preset);
        Persist();
        return preset;
    }

    /// <summary>Copies any preset — including a built-in — into an editable user preset.</summary>
    public LookPreset Duplicate(LookPreset source)
    {
        if (source == null)
            throw new ArgumentNullException(nameof(source));

        var copy = source.Clone();
        copy.Name = MakeUniqueName(source.Name);

        _settings.Presets.Add(copy);
        Persist();
        return copy;
    }

    public bool Rename(LookPreset preset, string newName)
    {
        if (preset == null || string.IsNullOrWhiteSpace(newName))
            return false;

        var trimmed = newName.Trim();
        if (trimmed.Length > 40)
            trimmed = trimmed.Substring(0, 40);

        if (string.Equals(preset.Name, trimmed, StringComparison.Ordinal))
            return false;

        preset.Name = trimmed;
        Persist();
        return true;
    }

    /// <summary>Deletes a user preset. Built-ins are refused rather than silently ignored.</summary>
    public bool Delete(LookPreset preset, out string? error)
    {
        error = null;

        if (preset == null)
        {
            error = "No look selected.";
            return false;
        }

        if (preset.BuiltIn)
        {
            error = $"\"{preset.Name}\" ships with Color Optimizer and cannot be deleted. Duplicate it instead.";
            return false;
        }

        if (!_settings.Presets.Remove(preset))
        {
            error = "That look no longer exists.";
            return false;
        }

        if (_settings.ActivePresetId == preset.Id)
            _settings.ActivePresetId = null;

        Persist();
        return true;
    }

    /// <summary>Binds a preset to a process name, normalising paths and quoting.</summary>
    public bool AssignProcess(LookPreset preset, string processName)
    {
        if (preset == null)
            return false;

        var name = AppSettings.NormaliseProcessName(processName);
        if (string.IsNullOrWhiteSpace(name))
            return false;

        // One process may only be bound to one look, otherwise activation order
        // would be arbitrary. Rebinding is an explicit move, not a duplicate.
        foreach (var other in _settings.Presets.Where(p => p != preset))
            other.Processes.RemoveAll(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));

        if (!preset.Processes.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)))
            preset.Processes.Add(name);

        Persist();
        return true;
    }

    public bool UnassignProcess(LookPreset preset, string processName)
    {
        if (preset == null)
            return false;

        var name = AppSettings.NormaliseProcessName(processName);
        int removed = preset.Processes.RemoveAll(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));

        if (removed > 0)
        {
            Persist();
            return true;
        }

        return false;
    }

    /// <summary>Adds a preset parsed from a share code.</summary>
    public LookPreset Import(LookPreset preset)
    {
        if (preset == null)
            throw new ArgumentNullException(nameof(preset));

        preset.Id = Guid.NewGuid().ToString("N");
        preset.BuiltIn = false;
        preset.Name = MakeUniqueName(preset.Name);

        _settings.Presets.Add(preset);
        Persist();
        return preset;
    }

    public LookPreset? FindByProcess(string processName) => _settings.PresetForProcess(processName);

    public LookPreset? FindById(string? id) => _settings.FindPreset(id);

    /// <summary>Ensures "Dark rooms", "Dark rooms (2)", "Dark rooms (3)" ...</summary>
    private string MakeUniqueName(string desired)
    {
        var baseName = string.IsNullOrWhiteSpace(desired) ? "New look" : desired.Trim();

        if (!_settings.Presets.Any(p => string.Equals(p.Name, baseName, StringComparison.OrdinalIgnoreCase)))
            return baseName;

        for (int i = 2; i < 1000; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (!_settings.Presets.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }

        return $"{baseName} ({Guid.NewGuid():N})";
    }

    private void Persist()
    {
        // SaveNow, not Save: creating, renaming, deleting or rebinding a preset is
        // a discrete user action that happens once, not a slider drag. The
        // debounce exists to absorb hundreds of colour changes per second; using
        // it here would mean a preset created a moment before a crash is gone.
        _store.SaveNow(_settings);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
