using System;
using System.Collections.Generic;
using System.Text;

namespace Whiter.SmokeTests;

/// <summary>
/// An independent QR reader used only by the tests. It is written from the
/// decoding side of the specification rather than by reusing the encoder's code
/// paths, so a mistake in bit placement, masking or interleaving has to be made
/// twice, in opposite directions, to slip through.
///
/// It also verifies every block's Reed-Solomon syndromes. A codeword block whose
/// syndromes are all zero is a mathematically valid RS codeword — that check
/// does not depend on how the encoder built its generator polynomial.
/// </summary>
internal static class QrDecoder
{
    private static readonly int[] TotalCodewords =
        { 0, 26, 44, 70, 100, 134, 172, 196, 242, 292, 346 };

    private static readonly int[] EcPerBlock =
        { 0, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18 };

    private static readonly int[][] DataBlockSizes =
    {
        Array.Empty<int>(),
        new[] { 19 }, new[] { 34 }, new[] { 55 }, new[] { 80 }, new[] { 108 },
        new[] { 68, 68 }, new[] { 78, 78 }, new[] { 97, 97 }, new[] { 116, 116 },
        new[] { 68, 68, 69, 69 }
    };

    public static bool TryDecode(bool[,] modules, out string text, out string? error) =>
        TryDecode(modules, out text, out error, out _);

    public static bool TryDecode(bool[,] modules, out string text, out string? error, out bool ecValid)
    {
        text = string.Empty;
        error = null;
        ecValid = true;

        int size = modules.GetLength(0);
        int version = (size - 17) / 4;

        if (version < 1 || version > 10 || (size - 17) % 4 != 0)
        {
            error = $"unexpected matrix size {size}";
            return false;
        }

        // --- format information (first copy) ---
        int bits = 0;

        for (int i = 0; i <= 5; i++)
            bits |= (modules[8, i] ? 1 : 0) << i;

        bits |= (modules[8, 7] ? 1 : 0) << 6;
        bits |= (modules[8, 8] ? 1 : 0) << 7;
        bits |= (modules[7, 8] ? 1 : 0) << 8;

        for (int i = 9; i < 15; i++)
            bits |= (modules[14 - i, 8] ? 1 : 0) << i;

        int format = bits ^ 0x5412;
        int eccLevel = (format >> 13) & 0b11;
        int mask = (format >> 10) & 0b111;

        if (eccLevel != 0b01)
        {
            error = $"expected error correction level L, got {eccLevel}";
            return false;
        }

        // --- rebuild reserved map so we know which modules hold data ---
        var reserved = ReservedMap(size, version);

        // --- read the bit stream in zig-zag order ---
        var bitsList = new List<bool>(TotalCodewords[version] * 8);
        bool upward = true;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;

            for (int step = 0; step < size; step++)
            {
                int row = upward ? size - 1 - step : step;

                for (int k = 0; k < 2; k++)
                {
                    int column = right - k;

                    if (reserved[row, column])
                        continue;

                    bool value = modules[row, column] ^ MaskBit(mask, row, column);
                    bitsList.Add(value);
                }
            }

            upward = !upward;
        }

        // --- assemble codewords ---
        int total = TotalCodewords[version];
        var codewords = new byte[total];

        if (bitsList.Count < total * 8)
            Console.WriteLine($"        [qr] read {bitsList.Count} data modules, expected at least {total * 8}");

        for (int i = 0; i < total * 8 && i < bitsList.Count; i++)
        {
            if (bitsList[i])
                codewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));
        }

        // --- de-interleave ---
        var sizes = DataBlockSizes[version];
        int ec = EcPerBlock[version];
        var blocks = new byte[sizes.Length][];

        for (int b = 0; b < sizes.Length; b++)
            blocks[b] = new byte[sizes[b] + ec];

        int index = 0;
        int maxData = 0;
        foreach (int s in sizes)
            maxData = Math.Max(maxData, s);

        for (int i = 0; i < maxData; i++)
        {
            for (int b = 0; b < sizes.Length; b++)
            {
                if (i < sizes[b])
                    blocks[b][i] = codewords[index++];
            }
        }

        for (int i = 0; i < ec; i++)
        {
            for (int b = 0; b < sizes.Length; b++)
                blocks[b][sizes[b] + i] = codewords[index++];
        }

        // --- RS syndrome check: every block must be a valid codeword ---
        // Reported separately from the payload so a wrong EC block can be told
        // apart from a wrong data block.
        for (int b = 0; b < blocks.Length; b++)
        {
            for (int s = 0; s < ec; s++)
            {
                byte syndrome = Evaluate(blocks[b], AlphaPower(s));

                if (syndrome != 0)
                    ecValid = false;
            }
        }

        // --- parse the data ---
        var stream = new List<byte>();
        for (int b = 0; b < blocks.Length; b++)
        {
            for (int i = 0; i < sizes[b]; i++)
                stream.Add(blocks[b][i]);
        }

        // Rebuild the data stream in block order (the loop above is index-based).
        var dataBits = new bool[stream.Count * 8];
        for (int i = 0; i < stream.Count; i++)
        {
            for (int bit = 0; bit < 8; bit++)
                dataBits[i * 8 + bit] = ((stream[i] >> (7 - bit)) & 1) != 0;
        }

        int position = 0;

        int Read(int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++)
                value = (value << 1) | (dataBits[position++] ? 1 : 0);
            return value;
        }

        int mode = Read(4);
        if (mode != 0b0100)
        {
            error = $"expected byte mode, got {mode}";
            return false;
        }

        int length = Read(version <= 9 ? 8 : 16);
        var payload = new byte[length];

        for (int i = 0; i < length; i++)
            payload[i] = (byte)Read(8);

        text = Encoding.UTF8.GetString(payload);
        return true;
    }

    private static bool[,] ReservedMap(int size, int version)
    {
        var reserved = new bool[size, size];

        void Mark(int r0, int c0, int r1, int c1)
        {
            for (int r = Math.Max(0, r0); r <= Math.Min(size - 1, r1); r++)
                for (int c = Math.Max(0, c0); c <= Math.Min(size - 1, c1); c++)
                    reserved[r, c] = true;
        }

        Mark(0, 0, 8, 8);
        Mark(0, size - 8, 8, size - 1);

        // Bottom-left: the finder plus separator covers columns 0-7; the second
        // copy of the format information runs up column 8 for the last 7 rows.
        // (size-8, 8) is therefore a data module, not a reserved one.
        Mark(size - 8, 0, size - 1, 7);
        Mark(size - 7, 8, size - 1, 8);

        // The always-dark module sits at (size-8, 8) and is not data.
        Mark(size - 8, 8, size - 8, 8);

        Mark(6, 0, 6, size - 1);
        Mark(0, 6, size - 1, 6);

        int[] centres = version switch
        {
            1 => Array.Empty<int>(),
            2 => new[] { 6, 18 },
            3 => new[] { 6, 22 },
            4 => new[] { 6, 26 },
            5 => new[] { 6, 30 },
            6 => new[] { 6, 34 },
            7 => new[] { 6, 22, 38 },
            8 => new[] { 6, 24, 42 },
            9 => new[] { 6, 26, 46 },
            _ => new[] { 6, 28, 50 }
        };

        foreach (int row in centres)
        {
            foreach (int column in centres)
            {
                bool corner = (row == 6 && column == 6) ||
                              (row == 6 && column == size - 7) ||
                              (row == size - 7 && column == 6);

                if (!corner)
                    Mark(row - 2, column - 2, row + 2, column + 2);
            }
        }

        if (version >= 7)
        {
            Mark(0, size - 11, 5, size - 9);
            Mark(size - 11, 0, size - 9, 5);
        }

        return reserved;
    }

    private static bool MaskBit(int mask, int row, int column) => mask switch
    {
        0 => (row + column) % 2 == 0,
        1 => row % 2 == 0,
        2 => column % 3 == 0,
        3 => (row + column) % 3 == 0,
        4 => (row / 2 + column / 3) % 2 == 0,
        5 => (row * column) % 2 + (row * column) % 3 == 0,
        6 => ((row * column) % 2 + (row * column) % 3) % 2 == 0,
        _ => ((row + column) % 2 + (row * column) % 3) % 2 == 0
    };

    // -------------------------------------------------------------- GF(256) --

    private static readonly byte[] Exp = BuildExp();
    private static readonly byte[] Log = BuildLog();

    private static byte[] BuildExp()
    {
        var table = new byte[512];
        int value = 1;

        for (int i = 0; i < 255; i++)
        {
            table[i] = (byte)value;
            value <<= 1;
            if ((value & 0x100) != 0)
                value ^= 0x11D;
        }

        for (int i = 255; i < 512; i++)
            table[i] = table[i - 255];

        return table;
    }

    private static byte[] BuildLog()
    {
        var table = new byte[256];
        int value = 1;

        for (int i = 0; i < 255; i++)
        {
            table[value] = (byte)i;
            value <<= 1;
            if ((value & 0x100) != 0)
                value ^= 0x11D;
        }

        return table;
    }

    private static byte Multiply(byte a, byte b)
    {
        if (a == 0 || b == 0)
            return 0;

        return Exp[Log[a] + Log[b]];
    }

    private static byte AlphaPower(int power) => Exp[power % 255];

    /// <summary>Evaluates the codeword polynomial at α^power (Horner's rule).</summary>
    private static byte Evaluate(byte[] codeword, byte alphaPower)
    {
        byte result = 0;

        foreach (byte b in codeword)
            result = (byte)(Multiply(result, alphaPower) ^ b);

        return result;
    }
}
