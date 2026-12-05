using System;
using System.Collections.Generic;
using System.Globalization;

namespace CodexToolsHost.Paper
{
    internal static class PaperPixelFont
    {
        internal const int Height = 9;
        private const int GlyphWidth = 5;

        // PixelBold5x9. Each row is a five-bit mask, most significant bit at the left.
        private static readonly Dictionary<char, byte[]> Glyphs = LoadGlyphs(new[]
        {
            "0 0E 1B 1B 1B 1B 1B 1B 1B 0E",
            "1 06 0E 1E 06 06 06 06 06 1F",
            "2 0E 1B 03 03 06 0C 18 18 1F",
            "3 1E 03 03 03 0E 03 03 03 1E",
            "4 03 07 0F 1B 1B 1F 03 03 03",
            "5 1F 18 18 18 1E 03 03 1B 0E",
            "6 0E 18 18 18 1E 1B 1B 1B 0E",
            "7 1F 03 03 06 06 0C 0C 18 18",
            "8 0E 1B 1B 1B 0E 1B 1B 1B 0E",
            "9 0E 1B 1B 1B 0F 03 03 03 0E",
            "A 0E 1B 1B 1B 1F 1B 1B 1B 1B",
            "B 1E 1B 1B 1B 1E 1B 1B 1B 1E",
            "C 0F 18 18 18 18 18 18 18 0F",
            "D 1E 1B 1B 1B 1B 1B 1B 1B 1E",
            "E 1F 18 18 18 1E 18 18 18 1F",
            "F 1F 18 18 18 1E 18 18 18 18",
            "G 0F 18 18 18 1B 1B 1B 1B 0F",
            "H 1B 1B 1B 1B 1F 1B 1B 1B 1B",
            "I 1F 06 06 06 06 06 06 06 1F",
            "J 07 03 03 03 03 03 03 1B 0E",
            "K 1B 1B 1E 1C 18 1C 1E 1B 1B",
            "L 18 18 18 18 18 18 18 18 1F",
            "M 11 1B 1F 15 15 11 11 11 11",
            "N 11 19 19 1D 15 17 13 13 11",
            "O 0E 1B 1B 1B 1B 1B 1B 1B 0E",
            "P 1E 1B 1B 1B 1E 18 18 18 18",
            "Q 0E 1B 1B 1B 1B 1B 1F 0E 03",
            "R 1E 1B 1B 1B 1E 1C 1E 1B 1B",
            "S 0F 18 18 18 0E 03 03 03 1E",
            "T 1F 06 06 06 06 06 06 06 06",
            "U 1B 1B 1B 1B 1B 1B 1B 1B 0E",
            "V 1B 1B 1B 1B 1B 1B 1B 0E 04",
            "W 11 11 11 11 15 15 1F 1B 11",
            "X 1B 1B 1B 0E 04 0E 1B 1B 1B",
            "Y 1B 1B 1B 1B 0E 06 06 06 06",
            "Z 1F 03 03 06 0C 0C 18 18 1F",
            "a 00 00 00 0E 03 0F 1B 1B 0F",
            "b 18 18 18 1E 1B 1B 1B 1B 1E",
            "c 00 00 00 0F 18 18 18 18 0F",
            "d 03 03 03 0F 1B 1B 1B 1B 0F",
            "e 00 00 00 0E 1B 1F 18 18 0F",
            "f 07 0C 0C 1F 0C 0C 0C 0C 0C",
            "g 00 00 0F 1B 1B 0F 03 03 1E",
            "h 18 18 18 1E 1B 1B 1B 1B 1B",
            "i 06 06 00 0E 06 06 06 06 0F",
            "j 03 03 00 07 03 03 03 1B 0E",
            "k 18 18 18 1B 1E 1C 1E 1B 1B",
            "l 0E 06 06 06 06 06 06 06 0F",
            "m 00 00 00 1A 15 15 15 15 15",
            "n 00 00 00 1E 1B 1B 1B 1B 1B",
            "o 00 00 00 0E 1B 1B 1B 1B 0E",
            "p 00 00 1E 1B 1B 1B 1E 18 18",
            "q 00 00 0F 1B 1B 1B 0F 03 03",
            "r 00 00 00 1F 18 18 18 18 18",
            "s 00 00 00 0F 18 0E 03 03 1E",
            "t 0C 0C 0C 1F 0C 0C 0C 0C 07",
            "u 00 00 00 1B 1B 1B 1B 1B 0F",
            "v 00 00 00 1B 1B 1B 1B 0E 04",
            "w 00 00 00 11 11 15 15 1F 0A",
            "x 00 00 00 1B 1B 0E 0E 1B 1B",
            "y 00 00 1B 1B 1B 0F 03 03 1E",
            "z 00 00 00 1F 03 06 0C 18 1F",
            "% 18 19 1B 06 06 0C 1B 13 03",
            ": 00 00 06 06 00 00 06 06 00",
            "/ 01 03 03 06 06 0C 0C 18 10",
            "- 00 00 00 00 1F 00 00 00 00",
            ". 00 00 00 00 00 00 00 06 06",
            "! 06 06 06 06 06 06 00 06 06",
            "+ 00 00 06 06 1F 06 06 00 00",
            "= 00 00 00 1F 00 1F 00 00 00",
            "( 03 06 0C 0C 0C 0C 0C 06 03",
            ") 18 0C 06 06 06 06 06 0C 18",
            "| 06 06 06 06 06 06 06 06 06",
            "  00 00 00 00 00 00 00 00 00"
        });

        private static Dictionary<char, byte[]> LoadGlyphs(string[] definitions)
        {
            var glyphs = new Dictionary<char, byte[]>();
            foreach (string definition in definitions)
            {
                var rows = new byte[Height];
                for (int y = 0; y < Height; y++)
                    rows[y] = byte.Parse(definition.Substring(2 + y * 3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                glyphs.Add(definition[0], rows);
            }
            return glyphs;
        }

        internal static bool HasGlyph(char character) { return Glyphs.ContainsKey(character); }
        internal static int Advance(char character) { return character == ' ' ? 4 : GlyphWidth + 1; }

        internal static int Measure(string text, int scale)
        {
            int width = 0;
            foreach (char character in text) width += Advance(character);
            return Math.Max(0, width - 1) * scale;
        }

        internal static void Draw(string text, int x, int y, int scale, Action<int, int> pixel)
        {
            foreach (char character in text)
            {
                byte[] rows = Glyphs[character];
                for (int row = 0; row < Height; row++)
                    for (int col = 0; col < GlyphWidth; col++)
                        if ((rows[row] & (1 << (GlyphWidth - col - 1))) != 0)
                            for (int dy = 0; dy < scale; dy++)
                                for (int dx = 0; dx < scale; dx++)
                                    pixel(x + col * scale + dx, y + row * scale + dy);
                x += Advance(character) * scale;
            }
        }
    }
}
