using System;
using System.Collections.Generic;

namespace Whiter.Services;

/// <summary>
/// Minimal QR encoder for the phone-pairing URL (Feature 9).
///
/// Scope is deliberately narrow, because every capability not needed here is a
/// capability that cannot be wrong:
///   • byte mode only — a URL is ASCII;
///   • error correction level L — the code is read off a screen, not scanned
///     from a coffee-stained sticker;
///   • versions 1 to 10 — version 10 holds ~270 bytes, far more than a LAN URL;
///   • all eight masks are generated and the best one is chosen by the spec's
///     penalty rules, rather than hardcoding mask 0.
///
/// No package dependency: QRCoder would need a NuGet restore, and the whole
/// point of this file is that the app builds offline.
///
/// The output is verified in the test suite by an independently written decoder
/// plus a Reed-Solomon syndrome check — see tests/Whiter.SmokeTests.
/// </summary>
public static class QrCode
{
    // Per version 1..10, error correction level L (ISO/IEC 18004 tables 9-2, 9-3).
    private static readonly int[] TotalCodewords =
        { 0, 26, 44, 70, 100, 134, 172, 196, 242, 292, 346 };

    private static readonly int[] EcCodewordsPerBlock =
        { 0, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18 };

    private static readonly int[][] DataBlockSizes =
    {
        Array.Empty<int>(),
        new[] { 19 },
        new[] { 34 },
        new[] { 55 },
        new[] { 80 },
        new[] { 108 },
        new[] { 68, 68 },
        new[] { 78, 78 },
        new[] { 97, 97 },
        new[] { 116, 116 },
        new[] { 68, 68, 69, 69 }
    };

    // Row and column centres of the alignment patterns.
    private static readonly int[][] AlignmentCentres =
    {
        Array.Empty<int>(),
        Array.Empty<int>(),
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 },
        new[] { 6, 22, 38 },
        new[] { 6, 24, 42 },
        new[] { 6, 26, 46 },
        new[] { 6, 28, 50 }
    };

    private const int MaxVersion = 10;

    /// <summary>Encodes text as a QR matrix; true = dark module. Returns null if it does not fit.</summary>
    public static bool[,]? Encode(string text)
    {
        if (text == null)
            throw new ArgumentNullException(nameof(text));

        byte[] payload = System.Text.Encoding.UTF8.GetBytes(text);
        int version = ChooseVersion(payload.Length);

        if (version == 0)
            return null;

        byte[] codewords = BuildCodewords(payload, version);
        var matrix = new QrMatrix(version);

        matrix.DrawFunctionPatterns();
        matrix.PlaceData(codewords);

        int bestMask = -1;
        int bestPenalty = int.MaxValue;
        bool[,]? best = null;

        for (int mask = 0; mask < 8; mask++)
        {
            matrix.ApplyMask(mask);
            matrix.DrawFormatInfo(mask);

            int penalty = matrix.Penalty();
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
                best = matrix.Snapshot();
            }

            matrix.ApplyMask(mask); // XOR twice restores the original.
        }

        return best;
    }

    private static int ChooseVersion(int payloadLength)
    {
        for (int version = 1; version <= MaxVersion; version++)
        {
            int dataCodewords = 0;
            foreach (int size in DataBlockSizes[version])
                dataCodewords += size;

            int countBits = version <= 9 ? 8 : 16;
            int neededBits = 4 + countBits + payloadLength * 8;
            int capacityBits = dataCodewords * 8;

            if (neededBits <= capacityBits)
                return version;
        }

        return 0;
    }

    private static byte[] BuildCodewords(byte[] payload, int version)
    {
        int dataCodewords = 0;
        foreach (int size in DataBlockSizes[version])
            dataCodewords += size;

        var bits = new BitList(dataCodewords * 8);

        bits.Append(0b0100, 4);                                  // byte mode
        bits.Append(payload.Length, version <= 9 ? 8 : 16);       // character count
        foreach (byte b in payload)
            bits.Append(b, 8);

        // Terminator, then pad to a byte boundary.
        int capacity = dataCodewords * 8;
        bits.Append(0, Math.Min(4, capacity - bits.Length));

        while (bits.Length % 8 != 0)
            bits.Append(0, 1);

        byte[] data = bits.ToBytes();

        // Pad codewords alternate 0xEC / 0x11.
        var padded = new List<byte>(data);
        bool flip = false;
        while (padded.Count < dataCodewords)
        {
            padded.Add(flip ? (byte)0x11 : (byte)0xEC);
            flip = !flip;
        }

        // Split into blocks, compute EC per block, then interleave.
        var dataBlocks = new List<byte[]>();
        var ecBlocks = new List<byte[]>();
        int offset = 0;

        foreach (int size in DataBlockSizes[version])
        {
            var block = new byte[size];
            Array.Copy(padded.ToArray(), offset, block, 0, size);
            offset += size;

            dataBlocks.Add(block);
            ecBlocks.Add(ReedSolomon.ComputeRemainder(block, EcCodewordsPerBlock[version]));
        }

        var result = new List<byte>(TotalCodewords[version]);

        int maxData = 0;
        foreach (var block in dataBlocks)
            maxData = Math.Max(maxData, block.Length);

        for (int i = 0; i < maxData; i++)
        {
            foreach (var block in dataBlocks)
            {
                if (i < block.Length)
                    result.Add(block[i]);
            }
        }

        for (int i = 0; i < EcCodewordsPerBlock[version]; i++)
        {
            foreach (var block in ecBlocks)
                result.Add(block[i]);
        }

        return result.ToArray();
    }

    // ---------------------------------------------------------------- matrix --

    private sealed class QrMatrix
    {
        private readonly int _version;
        private readonly int _size;
        private readonly bool[,] _modules;
        private readonly bool[,] _reserved;

        public QrMatrix(int version)
        {
            _version = version;
            _size = version * 4 + 17;
            _modules = new bool[_size, _size];
            _reserved = new bool[_size, _size];
        }

        public bool[,] Snapshot()
        {
            var copy = new bool[_size, _size];
            Array.Copy(_modules, copy, _modules.Length);
            return copy;
        }

        private void Set(int row, int column, bool dark)
        {
            _modules[row, column] = dark;
            _reserved[row, column] = true;
        }

        public void DrawFunctionPatterns()
        {
            // Timing patterns.
            for (int i = 0; i < _size; i++)
            {
                Set(6, i, i % 2 == 0);
                Set(i, 6, i % 2 == 0);
            }

            // Finder patterns plus separators.
            DrawFinder(3, 3);
            DrawFinder(3, _size - 4);
            DrawFinder(_size - 4, 3);

            // Alignment patterns, skipping the three finder corners.
            var centres = AlignmentCentres[_version];
            foreach (int row in centres)
            {
                foreach (int column in centres)
                {
                    bool nearFinder =
                        (row == 6 && column == 6) ||
                        (row == 6 && column == _size - 7) ||
                        (row == _size - 7 && column == 6);

                    if (!nearFinder)
                        DrawAlignment(row, column);
                }
            }

            // Reserve the format areas (real bits are written per mask).
            DrawFormatInfo(0);

            if (_version >= 7)
                DrawVersionInfo();
        }

        private void DrawFinder(int centreRow, int centreColumn)
        {
            for (int dr = -4; dr <= 4; dr++)
            {
                for (int dc = -4; dc <= 4; dc++)
                {
                    int row = centreRow + dr;
                    int column = centreColumn + dc;

                    if (row < 0 || row >= _size || column < 0 || column >= _size)
                        continue;

                    int distance = Math.Max(Math.Abs(dr), Math.Abs(dc));
                    Set(row, column, distance != 2 && distance != 4);
                }
            }
        }

        private void DrawAlignment(int centreRow, int centreColumn)
        {
            for (int dr = -2; dr <= 2; dr++)
            {
                for (int dc = -2; dc <= 2; dc++)
                {
                    int distance = Math.Max(Math.Abs(dr), Math.Abs(dc));
                    Set(centreRow + dr, centreColumn + dc, distance != 1);
                }
            }
        }

        public void PlaceData(byte[] codewords)
        {
            int totalBits = codewords.Length * 8;
            int bitIndex = 0;

            bool upward = true;

            for (int right = _size - 1; right >= 1; right -= 2)
            {
                if (right == 6)
                    right = 5; // The vertical timing pattern is not a data column.

                for (int step = 0; step < _size; step++)
                {
                    int row = upward ? _size - 1 - step : step;

                    for (int k = 0; k < 2; k++)
                    {
                        int column = right - k;

                        if (_reserved[row, column])
                            continue;

                        bool dark = false;

                        if (bitIndex < totalBits)
                        {
                            int codeword = codewords[bitIndex >> 3];
                            dark = ((codeword >> (7 - (bitIndex & 7))) & 1) != 0;
                        }

                        _modules[row, column] = dark;
                        bitIndex++;
                    }
                }

                upward = !upward;
            }
        }

        public void ApplyMask(int mask)
        {
            for (int row = 0; row < _size; row++)
            {
                for (int column = 0; column < _size; column++)
                {
                    if (_reserved[row, column])
                        continue;

                    if (IsMasked(mask, row, column))
                        _modules[row, column] = !_modules[row, column];
                }
            }
        }

        private static bool IsMasked(int mask, int row, int column) => mask switch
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

        public void DrawFormatInfo(int mask)
        {
            // Error correction level L is 0b01.
            int data = (0b01 << 3) | mask;
            int bits = FormatBits(data);

            // Copy 1, around the top-left finder.
            for (int i = 0; i <= 5; i++)
                Set(8, i, Bit(bits, i));

            Set(8, 7, Bit(bits, 6));
            Set(8, 8, Bit(bits, 7));
            Set(7, 8, Bit(bits, 8));

            for (int i = 9; i < 15; i++)
                Set(14 - i, 8, Bit(bits, i));

            // Copy 2, split between the other two finders:
            // 7 bits up the left side of the bottom, then 8 bits across the
            // top-right. Getting this split wrong shifts the whole data stream
            // by one module and every Reed-Solomon syndrome fails.
            for (int i = 0; i < 7; i++)
                Set(_size - 1 - i, 8, Bit(bits, i));

            for (int i = 7; i < 15; i++)
                Set(8, _size - 15 + i, Bit(bits, i));

            // The dark module is always set.
            Set(_size - 8, 8, true);
        }

        private void DrawVersionInfo()
        {
            int versionBits = VersionBits(_version);

            for (int i = 0; i < 18; i++)
            {
                bool dark = ((versionBits >> i) & 1) != 0;
                int a = _size - 11 + (i % 3);
                int b = i / 3;

                Set(b, a, dark);
                Set(a, b, dark);
            }
        }

        private static bool Bit(int value, int index) => ((value >> index) & 1) != 0;

        /// <summary>Penalty rules 1-4 from the specification, used to rank masks.</summary>
        public int Penalty()
        {
            int penalty = 0;

            // Rule 1: runs of five or more identical modules.
            for (int row = 0; row < _size; row++)
                penalty += RunPenalty(row, true);

            for (int column = 0; column < _size; column++)
                penalty += RunPenalty(column, false);

            // Rule 2: 2x2 blocks of one colour.
            for (int row = 0; row < _size - 1; row++)
            {
                for (int column = 0; column < _size - 1; column++)
                {
                    bool value = _modules[row, column];

                    if (value == _modules[row, column + 1] &&
                        value == _modules[row + 1, column] &&
                        value == _modules[row + 1, column + 1])
                    {
                        penalty += 3;
                    }
                }
            }

            // Rule 3: finder-like 1:1:3:1:1 patterns.
            penalty += PatternPenalty();

            // Rule 4: deviation of the dark ratio from 50%.
            int dark = 0;
            foreach (bool module in _modules)
            {
                if (module)
                    dark++;
            }

            int total = _size * _size;
            int percent = dark * 100 / total;
            penalty += Math.Abs(percent - 50) / 5 * 10;

            return penalty;
        }

        private int RunPenalty(int index, bool isRow)
        {
            int penalty = 0;
            bool previous = false;
            int run = 0;

            for (int i = 0; i < _size; i++)
            {
                bool value = isRow ? _modules[index, i] : _modules[i, index];

                if (i == 0 || value != previous)
                {
                    if (run >= 5)
                        penalty += 3 + (run - 5);

                    run = 1;
                    previous = value;
                }
                else
                {
                    run++;
                }
            }

            if (run >= 5)
                penalty += 3 + (run - 5);

            return penalty;
        }

        private int PatternPenalty()
        {
            int penalty = 0;

            for (int row = 0; row < _size; row++)
            {
                for (int column = 0; column < _size; column++)
                {
                    if (column + 6 < _size && MatchesFinderPattern(row, column, 0, 1))
                        penalty += 40;

                    if (row + 6 < _size && MatchesFinderPattern(row, column, 1, 0))
                        penalty += 40;
                }
            }

            return penalty;
        }

        /// <summary>
        /// True when the seven modules starting here run dark-light-dark-dark-dark-light-dark
        /// (1:1:3:1:1) along the given direction.
        /// </summary>
        private bool MatchesFinderPattern(int row, int column, int rowStep, int columnStep)
        {
            bool Dark(int offset) => _modules[row + rowStep * offset, column + columnStep * offset];

            return Dark(0) && !Dark(1) && Dark(2) && Dark(3) && Dark(4) && !Dark(5) && Dark(6);
        }
    }

    // ------------------------------------------------------------- BCH codes --

    private static int FormatBits(int data)
    {
        int value = data << 10;
        int remainder = value;

        for (int i = 4; i >= 0; i--)
        {
            if (((remainder >> (i + 10)) & 1) != 0)
                remainder ^= 0x537 << i;
        }

        return ((data << 10) | remainder) ^ 0x5412;
    }

    private static int VersionBits(int version)
    {
        int value = version << 12;
        int remainder = value;

        for (int i = 5; i >= 0; i--)
        {
            if (((remainder >> (i + 12)) & 1) != 0)
                remainder ^= 0x1F25 << i;
        }

        return (version << 12) | remainder;
    }

    // --------------------------------------------------------- bit utilities --

    private sealed class BitList
    {
        private readonly List<bool> _bits;

        public BitList(int capacity)
        {
            _bits = new List<bool>(capacity);
        }

        public int Length => _bits.Count;

        public void Append(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
                _bits.Add(((value >> i) & 1) != 0);
        }

        public byte[] ToBytes()
        {
            var bytes = new byte[(_bits.Count + 7) / 8];

            for (int i = 0; i < _bits.Count; i++)
            {
                if (_bits[i])
                    bytes[i >> 3] |= (byte)(1 << (7 - (i & 7)));
            }

            return bytes;
        }
    }
}

/// <summary>Reed-Solomon over GF(256), primitive polynomial 0x11D.</summary>
internal static class ReedSolomon
{
    private static readonly byte[] Exp = new byte[512];
    private static readonly byte[] Log = new byte[256];

    static ReedSolomon()
    {
        int value = 1;

        for (int i = 0; i < 255; i++)
        {
            Exp[i] = (byte)value;
            Log[value] = (byte)i;

            value <<= 1;
            if ((value & 0x100) != 0)
                value ^= 0x11D;
        }

        for (int i = 255; i < 512; i++)
            Exp[i] = Exp[i - 255];
    }

    private static byte Multiply(byte a, byte b)
    {
        if (a == 0 || b == 0)
            return 0;

        return Exp[Log[a] + Log[b]];
    }

    /// <summary>Generator polynomial for a given number of EC codewords.</summary>
    private static byte[] Generator(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1; // Start with the polynomial "1".

        byte root = 1;

        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], root);

                if (j + 1 < degree)
                    result[j] ^= result[j + 1];
            }

            root = Multiply(root, 2);
        }

        return result;
    }

    public static byte[] ComputeRemainder(byte[] data, int ecCount)
    {
        var generator = Generator(ecCount);
        var remainder = new byte[ecCount];

        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ remainder[0]);

            Array.Copy(remainder, 1, remainder, 0, ecCount - 1);
            remainder[ecCount - 1] = 0;

            for (int i = 0; i < ecCount; i++)
                remainder[i] ^= Multiply(generator[i], factor);
        }

        return remainder;
    }

    /// <summary>Test hook: the generator polynomial's coefficients, highest first.</summary>
    internal static byte[] GeneratorForTest(int degree) => Generator(degree);

    /// <summary>Test hook: discrete logarithm in GF(256).</summary>
    internal static int LogForTest(byte value) => value == 0 ? -1 : Log[value];
}
