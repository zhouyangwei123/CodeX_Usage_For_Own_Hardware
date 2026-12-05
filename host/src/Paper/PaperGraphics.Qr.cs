using System;
using System.Text;

namespace CodexToolsHost.Paper
{
    public static partial class PaperGraphics
    {
        // QR Model 2, versions 1–6. All blocks in each supported version/level have equal length.
        private static readonly int[] TotalCodewords = { 26, 44, 70, 100, 134, 172 };
        private static readonly int[,] ErrorCodewords = { { 7, 10, 15, 20, 26, 18 }, { 10, 16, 26, 18, 24, 16 } };
        private static readonly int[,] BlockCounts = { { 1, 1, 1, 1, 1, 2 }, { 1, 1, 1, 2, 2, 4 } };
        private static readonly Encoding QrEncoding = new UTF8Encoding(false, true);

        internal static bool[,] QrModules(string data, string level)
        {
            if (string.IsNullOrEmpty(data)) throw new ArgumentException("二维码 data 不能为空。");
            if (level != "L" && level != "M") throw new ArgumentException("二维码 ec 须为 L 或 M。");
            if (data.Length > 134) throw new ArgumentException("二维码 data 超出此纠错等级的 UTF-8 容量。");
            int correction = level == "L" ? 0 : 1;
            byte[] payload = QrEncoding.GetBytes(data);
            bool eci = Array.Exists(payload, value => value >= 128);
            int requiredBits = (eci ? 24 : 12) + payload.Length * 8;
            for (int i = 0; i < TotalCodewords.Length; ++i)
            {
                int blocks = BlockCounts[correction, i], errorLength = ErrorCodewords[correction, i];
                int capacity = TotalCodewords[i] - blocks * errorLength;
                if (requiredBits > capacity * 8) continue;

                var codewords = new byte[capacity];
                int position = 0;
                if (eci)
                {
                    AppendBits(codewords, ref position, 7, 4); // ECI mode
                    AppendBits(codewords, ref position, 26, 8); // UTF-8 assignment
                }
                AppendBits(codewords, ref position, 4, 4); // Byte mode
                AppendBits(codewords, ref position, payload.Length, 8);
                foreach (byte value in payload) AppendBits(codewords, ref position, value, 8);
                position += Math.Min(4, capacity * 8 - position); // Terminator (zero bits)
                for (int pad = (position + 7) / 8, value = 0xEC; pad < capacity; ++pad, value ^= 0xFD)
                    codewords[pad] = (byte)value;
                return new QrSymbol(i + 1, correction == 0).Encode(Interleave(codewords, blocks, errorLength));
            }
            throw new ArgumentException("二维码 data 超出此纠错等级的 UTF-8 容量。");
        }

        private static void AppendBits(byte[] target, ref int position, int value, int count)
        {
            for (int bit = count - 1; bit >= 0; --bit, ++position)
                if ((value & (1 << bit)) != 0) target[position / 8] |= (byte)(128 >> (position % 8));
        }

        private static byte[] Interleave(byte[] data, int blocks, int errorLength)
        {
            // Build the Reed–Solomon generator with roots alpha^0 through alpha^(errorLength-1).
            var generator = new byte[errorLength + 1];
            generator[0] = 1;
            for (int root = 1, degree = 0; degree < errorLength; ++degree, root = Multiply(root, 2))
                for (int j = degree + 1; j > 0; --j)
                    generator[j] ^= (byte)Multiply(generator[j - 1], root);

            int length = data.Length / blocks;
            var result = new byte[data.Length + blocks * errorLength];
            for (int block = 0; block < blocks; ++block)
            {
                var remainder = new byte[length + errorLength];
                Array.Copy(data, block * length, remainder, 0, length);
                for (int j = 0; j < length; ++j)
                {
                    result[j * blocks + block] = data[block * length + j];
                    int coefficient = remainder[j];
                    for (int k = 1; k <= errorLength; ++k)
                        remainder[j + k] ^= (byte)Multiply(coefficient, generator[k]);
                }
                for (int j = 0; j < errorLength; ++j)
                    result[data.Length + j * blocks + block] = remainder[length + j];
            }
            return result;
        }

        private static int Multiply(int left, int right)
        {
            int product = 0;
            while (right != 0)
            {
                if ((right & 1) != 0) product ^= left;
                left <<= 1;
                if (left >= 256) left ^= 0x11D;
                right >>= 1;
            }
            return product;
        }

        private sealed class QrSymbol
        {
            private readonly int _size;
            private readonly bool _levelL;
            private readonly bool[,] _modules, _reserved;

            internal QrSymbol(int version, bool levelL)
            {
                _size = 17 + version * 4;
                _levelL = levelL;
                _modules = new bool[_size, _size];
                _reserved = new bool[_size, _size];
                for (int index = 8; index < _size - 8; ++index)
                {
                    Set(index, 6, index % 2 == 0);
                    Set(6, index, index % 2 == 0);
                }
                Pattern(3, 3, 4, 2);
                Pattern(_size - 4, 3, 4, 2);
                Pattern(3, _size - 4, 4, 2);
                if (version > 1) Pattern(_size - 7, _size - 7, 2, 1);
                Format(0);
            }

            internal bool[,] Encode(byte[] codewords)
            {
                int bit = 0;
                bool upward = true;
                for (int right = _size - 1; right > 0; right -= 2, upward = !upward)
                {
                    if (right == 6) --right; // Skip the timing column.
                    for (int row = 0; row < _size; ++row)
                    {
                        int y = upward ? _size - 1 - row : row;
                        for (int x = right; x >= right - 1; --x)
                            if (!_reserved[x, y] && bit < codewords.Length * 8)
                            {
                                _modules[x, y] = (codewords[bit / 8] & (128 >> (bit % 8))) != 0;
                                ++bit;
                            }
                    }
                }
                int bestScore = int.MaxValue, bestMask = 0;
                for (int mask = 0; mask < 8; ++mask)
                {
                    Format(mask);
                    ApplyMask(mask);
                    int score = Penalty();
                    if (score < bestScore) { bestScore = score; bestMask = mask; }
                    ApplyMask(mask);
                }
                Format(bestMask);
                ApplyMask(bestMask);
                return _modules;
            }

            private void Set(int x, int y, bool dark)
            {
                if (x < 0 || y < 0 || x >= _size || y >= _size) return;
                _modules[x, y] = dark;
                _reserved[x, y] = true;
            }

            private void Pattern(int centerX, int centerY, int radius, int whiteRing)
            {
                for (int y = -radius; y <= radius; ++y)
                    for (int x = -radius; x <= radius; ++x)
                    {
                        int distance = Math.Max(Math.Abs(x), Math.Abs(y));
                        Set(centerX + x, centerY + y, distance != whiteRing && distance != 4);
                    }
            }

            private void Format(int mask)
            {
                int format = (_levelL ? 8 : 0) | mask;
                int bch = format << 10;
                for (int bit = 14; bit >= 10; --bit)
                    if ((bch & (1 << bit)) != 0) bch ^= 0x537 << (bit - 10);
                int encoded = ((format << 10) | bch) ^ 0x5412;
                for (int bit = 0; bit < 15; ++bit)
                {
                    bool dark = (encoded & (1 << bit)) != 0;
                    if (bit < 8)
                    {
                        Set(8, bit < 6 ? bit : bit + 1, dark);
                        Set(_size - 1 - bit, 8, dark);
                    }
                    else
                    {
                        Set(bit == 8 ? 7 : 14 - bit, 8, dark);
                        Set(8, _size - 15 + bit, dark);
                    }
                }
                Set(8, _size - 8, true);
            }

            private void ApplyMask(int mask)
            {
                for (int y = 0; y < _size; ++y)
                    for (int x = 0; x < _size; ++x)
                        if (!_reserved[x, y] && MaskApplies(mask, x, y)) _modules[x, y] = !_modules[x, y];
            }

            private static bool MaskApplies(int mask, int x, int y)
            {
                switch (mask)
                {
                    case 0: return (x + y) % 2 == 0;
                    case 1: return y % 2 == 0;
                    case 2: return x % 3 == 0;
                    case 3: return (x + y) % 3 == 0;
                    case 4: return (x / 3 + y / 2) % 2 == 0;
                    case 5: return x * y % 2 + x * y % 3 == 0;
                    case 6: return (x * y % 2 + x * y % 3) % 2 == 0;
                    default: return ((x + y) % 2 + x * y % 3) % 2 == 0;
                }
            }

            private int Penalty()
            {
                int score = 0, dark = 0;
                for (int i = 0; i < _size; ++i)
                {
                    score += LinePenalty(i, true) + LinePenalty(i, false);
                    for (int x = 0; x < _size; ++x)
                    {
                        bool value = _modules[x, i];
                        if (value) ++dark;
                        if (x > 0 && i > 0 && value == _modules[x - 1, i] &&
                            value == _modules[x, i - 1] && value == _modules[x - 1, i - 1]) score += 3;
                    }
                }
                return score + 10 * (Math.Abs(dark * 20 - _size * _size * 10) / (_size * _size));
            }

            private int LinePenalty(int line, bool horizontal)
            {
                int score = 0, run = 0, pattern = 0;
                bool last = false;
                for (int i = 0; i < _size + 4; ++i)
                {
                    bool inSymbol = i < _size;
                    bool value = inSymbol && (horizontal ? _modules[i, line] : _modules[line, i]);
                    pattern = ((pattern << 1) & 0x7FF) | (value ? 1 : 0);
                    if (i >= 6 && (pattern == 0x05D || pattern == 0x5D0)) score += 40;
                    if (!inSymbol) continue;
                    run = value == last ? run + 1 : 1;
                    if (run >= 5) score += run == 5 ? 3 : 1;
                    last = value;
                }
                return score;
            }
        }
    }
}
