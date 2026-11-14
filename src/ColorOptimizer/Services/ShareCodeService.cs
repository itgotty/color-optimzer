using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using ColorOptimizer.Models;

namespace ColorOptimizer.Services;

/// <summary>
/// Encodes a look as a short, offline, self-validating string (Feature 8).
///
/// Format: Crockford Base32 of <c>json-bytes || crc32</c>, one contiguous
/// string, typically ~100 characters and hard-limited to 200.
///
/// Why Base32 instead of the Base64URL the brief suggested:
/// the requirement is a compact code that <em>tolerates look-alike characters</em>
/// (0/O, 1/l/I). Base64URL cannot do that honestly — it uses 0, O, 1, l and I as
/// five distinct symbols, so any fixed normalisation corrupts valid codes, and an
/// exhaustive search is exponential in the number of ambiguous positions (a real
/// code has 15+). Crockford Base32 removes the ambiguity at the source: its
/// alphabet is 0-9 A-Z minus I, L, O and U, so the decoder can map 0/O and 1/I/L
/// onto one symbol without ever being wrong, and it is case-insensitive too.
/// The cost is ~25% more characters, which the 200 character budget absorbs.
///
/// The CRC32 covers the JSON bytes and is appended before encoding, so a
/// mistyped or truncated code is rejected before anything is applied. It proves
/// integrity, not authorship — the name inside is self-declared.
/// </summary>
public static class ShareCodeService
{
    public const int MaxCodeLength = 200;

    /// <summary>Crockford Base32: no I, L, O or U, so no two glyphs can be confused.</summary>
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = null
    };

    /// <summary>Serialises a look into a shareable code.</summary>
    public static string Create(LookPreset preset)
    {
        if (preset == null)
            throw new ArgumentNullException(nameof(preset));

        var payload = new SharePayload
        {
            n = Trim(preset.Name, 40),
            s = preset.Saturation,
            v = preset.Vibrance,
            h = Math.Round(preset.Hue, 2),
            c = Math.Round(preset.Contrast, 2),
            g = Math.Round(preset.Gamma, 2)
        };

        var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, Json));
        var crc = Crc32(json);

        var body = new byte[json.Length + 4];
        Buffer.BlockCopy(json, 0, body, 0, json.Length);
        body[json.Length] = (byte)(crc >> 24);
        body[json.Length + 1] = (byte)(crc >> 16);
        body[json.Length + 2] = (byte)(crc >> 8);
        body[json.Length + 3] = (byte)crc;

        return Base32Encode(body);
    }

    /// <summary>Parses a share code. Returns false with a human-readable reason on failure.</summary>
    public static bool TryParse(string? code, out LookPreset? preset, out string? error)
    {
        preset = null;
        error = null;

        if (string.IsNullOrWhiteSpace(code))
        {
            error = "The code is empty.";
            return false;
        }

        // Strip whitespace and any wrapping quotes a chat client may have added.
        var cleaned = new StringBuilder(code.Length);
        foreach (char ch in code.Trim().Trim('"', '\'', '`'))
        {
            if (!char.IsWhiteSpace(ch) && ch != '-')
                cleaned.Append(ch);
        }

        var text = cleaned.ToString();

        if (text.Length == 0)
        {
            error = "The code is empty.";
            return false;
        }

        if (text.Length > MaxCodeLength)
        {
            error = $"That code is {text.Length} characters — the maximum is {MaxCodeLength}. It may be truncated.";
            return false;
        }

        byte[] body;
        try
        {
            body = Base32Decode(text);
        }
        catch
        {
            error = "That code contains characters a share code never uses. It may have been copied wrong.";
            return false;
        }

        if (body.Length < 5)
        {
            error = "That code is too short to be a Color Optimizer look.";
            return false;
        }

        int payloadLength = body.Length - 4;
        uint expected = ((uint)body[payloadLength] << 24)
                        | ((uint)body[payloadLength + 1] << 16)
                        | ((uint)body[payloadLength + 2] << 8)
                        | body[payloadLength + 3];

        var payloadBytes = new byte[payloadLength];
        Buffer.BlockCopy(body, 0, payloadBytes, 0, payloadLength);

        if (Crc32(payloadBytes) != expected)
        {
            error = "That code is not valid. Check you pasted all of it — a single wrong character breaks the checksum.";
            return false;
        }

        SharePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<SharePayload>(payloadBytes, Json);
        }
        catch
        {
            error = "That code decoded but its contents could not be read.";
            return false;
        }

        if (payload == null)
        {
            error = "That code decoded but its contents were empty.";
            return false;
        }

        preset = new LookPreset
        {
            Name = string.IsNullOrWhiteSpace(payload.n) ? "Imported look" : Trim(payload.n!, 40),
            Saturation = payload.s,
            Vibrance = payload.v,
            Hue = payload.h,
            Contrast = payload.c,
            Gamma = payload.g,
            BuiltIn = false
        };

        // Clamp through the same path the settings file uses, so a crafted code
        // cannot push the engine outside its supported range.
        var probe = new AppSettings { Presets = new List<LookPreset> { preset } };
        probe.EnsureValid();
        preset = probe.Presets[0];

        return true;
    }

    // ------------------------------------------------------------- base32 ----

    private static string Base32Encode(byte[] bytes)
    {
        var builder = new StringBuilder((bytes.Length * 8 + 4) / 5);
        int buffer = 0;
        int bits = 0;

        foreach (byte b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;

            while (bits >= 5)
            {
                bits -= 5;
                builder.Append(Alphabet[(buffer >> bits) & 0x1F]);
            }
        }

        if (bits > 0)
            builder.Append(Alphabet[(buffer << (5 - bits)) & 0x1F]);

        return builder.ToString();
    }

    private static byte[] Base32Decode(string text)
    {
        var output = new List<byte>(text.Length * 5 / 8);
        int buffer = 0;
        int bits = 0;

        foreach (char raw in text)
        {
            int value = DecodeChar(raw);
            if (value < 0)
                throw new FormatException($"Invalid share-code character '{raw}'.");

            buffer = (buffer << 5) | value;
            bits += 5;

            if (bits >= 8)
            {
                bits -= 8;
                output.Add((byte)((buffer >> bits) & 0xFF));
            }
        }

        return output.ToArray();
    }

    /// <summary>
    /// Maps one character to its 5-bit value, folding the look-alikes Crockford
    /// Base32 deliberately excludes. This is the whole tolerance mechanism, and
    /// it is unambiguous by construction rather than by guesswork.
    /// </summary>
    private static int DecodeChar(char raw)
    {
        char c = char.ToUpperInvariant(raw);

        c = c switch
        {
            'O' => '0',
            'I' => '1',
            'L' => '1',
            _ => c
        };

        return Alphabet.IndexOf(c);
    }

    private static string Trim(string? value, int max)
    {
        var text = (value ?? string.Empty).Trim();
        return text.Length <= max ? text : text.Substring(0, max);
    }

    // ------------------------------------------------------------------- CRC32 --

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];

        for (uint i = 0; i < 256; i++)
        {
            uint entry = i;
            for (int bit = 0; bit < 8; bit++)
                entry = (entry & 1) != 0 ? 0xEDB88320u ^ (entry >> 1) : entry >> 1;

            table[i] = entry;
        }

        return table;
    }

    private static uint Crc32(byte[] bytes)
    {
        uint crc = 0xFFFFFFFFu;

        foreach (byte b in bytes)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);

        return crc ^ 0xFFFFFFFFu;
    }
}

/// <summary>
/// Wire format for a share code. Single-letter names because every character of
/// the resulting string counts against the 200 character budget.
/// Declared at namespace level rather than nested so the JSON serializer never
/// has to reach into a non-public type.
/// </summary>
internal sealed class SharePayload
{
    public string? n { get; set; }
    public int s { get; set; }
    public int v { get; set; }
    public double h { get; set; }
    public double c { get; set; }
    public double g { get; set; }
}
