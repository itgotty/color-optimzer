using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ColorOptimizer.Models;

namespace ColorOptimizer.Services;

/// <summary>A curated look in the Library tab (Feature 7).</summary>
public sealed class LibraryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Untitled";
    public string Author { get; set; } = "Color Optimizer";
    public List<string> Tags { get; set; } = new();

    public int Saturation { get; set; } = 100;
    public int Vibrance { get; set; }
    public double Hue { get; set; }
    public double Contrast { get; set; } = 100;
    public double Gamma { get; set; } = 1.0;

    public LookPreset ToPreset() => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Name = Name,
        Author = Author,
        Tags = new List<string>(Tags),
        Saturation = Saturation,
        Vibrance = Vibrance,
        Hue = Hue,
        Contrast = Contrast,
        Gamma = Gamma,
        BuiltIn = false
    };

    /// <summary>
    /// A deterministic sample colour derived from the look's saturation, used as
    /// the thumbnail gradient. It is a generator, not a photograph — a real
    /// screenshot per look would mean shipping binary assets and claiming they
    /// show something they do not.
    /// </summary>
    public string ThumbnailFrom
    {
        get
        {
            int r = Math.Clamp(40 + Saturation / 4, 0, 255);
            int g = Math.Clamp(60 + Saturation / 3, 0, 255);
            int b = Math.Clamp(120 + Saturation / 3, 0, 255);
            return $"#{r:X2}{g:X2}{b:X2}";
        }
    }

    /// <summary>The darker end of the thumbnail gradient.</summary>
    public string ThumbnailTo
    {
        get
        {
            int r = Math.Clamp(10 + Saturation / 10, 0, 255);
            int g = Math.Clamp(14 + Saturation / 8, 0, 255);
            int b = Math.Clamp(28 + Saturation / 6, 0, 255);
            return $"#{r:X2}{g:X2}{b:X2}";
        }
    }
}

/// <summary>
/// The bundled, searchable look collection (Feature 7).
///
/// Sources, merged in order:
///   1. <c>library.json</c> next to the executable (shipped with the build);
///   2. <c>%APPDATA%\Color Optimizer\library.json</c> (user additions, survives updates);
///   3. a small built-in fallback so the tab is never empty if both files are gone.
///
/// Adding a look needs no code change: append an object to either file. Later
/// sources win for the same <c>Id</c>, so a user file can override a shipped entry.
/// </summary>
public sealed class LibraryService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly List<LibraryEntry> _entries = new();

    public IReadOnlyList<LibraryEntry> Entries => _entries;

    public IReadOnlyList<string> Tags =>
        _entries.SelectMany(e => e.Tags)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();

    public static string UserLibraryPath => Path.Combine(SettingsService.DefaultDirectory, "library.json");

    public static string ShippedLibraryPath => Path.Combine(AppContext.BaseDirectory, "library.json");

    public void Load()
    {
        _entries.Clear();

        var byId = new Dictionary<string, LibraryEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in new[] { ShippedLibraryPath, UserLibraryPath })
        {
            foreach (var entry in ReadFile(path))
                byId[entry.Id] = entry;
        }

        if (byId.Count == 0)
        {
            foreach (var entry in FallbackEntries())
                byId[entry.Id] = entry;
        }

        _entries.AddRange(byId.Values.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Name-or-tag substring search. An empty query returns everything.</summary>
    public IReadOnlyList<LibraryEntry> Search(string? query, string? tag = null)
    {
        IEnumerable<LibraryEntry> results = _entries;

        if (!string.IsNullOrWhiteSpace(tag) && !string.Equals(tag, "All", StringComparison.OrdinalIgnoreCase))
            results = results.Where(e => e.Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)));

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            results = results.Where(e =>
                e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        return results.ToList();
    }

    private static IEnumerable<LibraryEntry> ReadFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return Array.Empty<LibraryEntry>();

            var json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<List<LibraryEntry>>(json, Options);

            return parsed?
                .Where(e => e != null && !string.IsNullOrWhiteSpace(e.Name))
                .ToList() ?? new List<LibraryEntry>();
        }
        catch
        {
            // A malformed file must not break the tab; the other source still loads.
            return Array.Empty<LibraryEntry>();
        }
    }

    private static IEnumerable<LibraryEntry> FallbackEntries() => new List<LibraryEntry>
    {
        new() { Id = "lib-dark-rooms", Name = "Dark rooms", Author = "Color Optimizer", Tags = { "dark", "interior" },
                Saturation = 160, Vibrance = 40, Hue = 0, Contrast = 108, Gamma = 1.25 },
        new() { Id = "lib-treelines", Name = "Treelines", Author = "Color Optimizer", Tags = { "outdoor", "foliage" },
                Saturation = 175, Vibrance = 55, Hue = 4, Contrast = 106, Gamma = 1.10 },
        new() { Id = "lib-night-maps", Name = "Night maps", Author = "Color Optimizer", Tags = { "dark", "night" },
                Saturation = 150, Vibrance = 35, Hue = 0, Contrast = 104, Gamma = 1.35 },
        new() { Id = "lib-snow-glare", Name = "Snow glare", Author = "Color Optimizer", Tags = { "bright", "snow" },
                Saturation = 120, Vibrance = 10, Hue = 0, Contrast = 92, Gamma = 0.85 },
        new() { Id = "lib-smoke-dust", Name = "Smoke and dust", Author = "Color Optimizer", Tags = { "competitive", "contrast" },
                Saturation = 190, Vibrance = 60, Hue = -6, Contrast = 118, Gamma = 1.05 },
        new() { Id = "lib-long-range", Name = "Long range", Author = "Color Optimizer", Tags = { "competitive", "clarity" },
                Saturation = 145, Vibrance = 30, Hue = 0, Contrast = 115, Gamma = 1.00 },
        new() { Id = "lib-bright-sky", Name = "Bright sky", Author = "Color Optimizer", Tags = { "bright", "outdoor" },
                Saturation = 125, Vibrance = 15, Hue = 0, Contrast = 96, Gamma = 0.90 }
    };
}
