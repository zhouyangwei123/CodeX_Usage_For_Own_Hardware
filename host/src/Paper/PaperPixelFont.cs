using System;
using System.Collections.Generic;
using System.Globalization;

namespace CodexToolsHost.Paper
{
    public static class PaperPixelFont
    {
        internal const int Height = 9;
        public const int MediumHeight = 13;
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

        // PixelMedium. Each row starts at the glyph's leftmost column. Digits are
        // tabular (six columns), leaving room for a 20-character phone and a date.
        private static readonly Dictionary<char, byte[]> MediumGlyphs = LoadGlyphs(new[]
        {
            "0 1E 3F 33 33 33 33 33 33 33 33 33 3F 1E",
            "1 0C 1C 3C 2C 0C 0C 0C 0C 0C 0C 0C 3F 3F",
            "2 1E 3F 33 03 03 06 0C 0C 18 30 30 3F 3F",
            "3 3E 3F 03 03 03 1E 1E 03 03 03 03 3F 3E",
            "4 06 0E 0E 16 16 26 36 36 3F 3F 06 06 06",
            "5 3F 3F 30 30 30 3E 3F 03 03 03 33 3F 1E",
            "6 1E 3F 30 30 30 3E 3F 33 33 33 33 3F 1E",
            "7 3F 3F 03 03 06 06 0C 0C 18 18 18 18 18",
            "8 1E 3F 33 33 33 3F 1E 3F 33 33 33 3F 1E",
            "9 1E 3F 33 33 33 33 3F 1F 03 03 03 3F 1E",
            "A 1C 3E 36 63 63 63 63 7F 7F 63 63 63 63",
            "B 7E 7F 63 63 63 7E 7E 63 63 63 63 7F 7E",
            "C 1F 3F 60 60 60 60 60 60 60 60 60 3F 1F",
            "D 7C 7E 67 63 63 63 63 63 63 63 67 7E 7C",
            "E 7F 7F 60 60 60 7E 7E 60 60 60 60 7F 7F",
            "F 7F 7F 60 60 60 7E 7E 60 60 60 60 60 60",
            "G 1F 3F 60 60 60 60 67 67 63 63 63 3F 1F",
            "H 63 63 63 63 63 7F 7F 63 63 63 63 63 63",
            "I 0F 0F 06 06 06 06 06 06 06 06 06 0F 0F",
            "J 0F 0F 03 03 03 03 03 03 03 33 33 3F 1E",
            "K 63 66 66 6C 78 70 78 6C 6C 66 66 63 63",
            "L 60 60 60 60 60 60 60 60 60 60 60 7F 7F",
            "M C3 C3 E7 E7 FF DB DB C3 C3 C3 C3 C3 C3",
            "N 63 63 73 73 7B 6B 6B 6F 67 67 63 63 63",
            "O 1C 3E 63 63 63 63 63 63 63 63 63 3E 1C",
            "P 7E 7F 63 63 63 63 7F 7E 60 60 60 60 60",
            "Q 1C 3E 63 63 63 63 63 63 63 6B 67 3E 1B",
            "R 7E 7F 63 63 63 63 7E 7C 6C 66 66 63 63",
            "S 1F 3F 60 60 60 3E 1E 03 03 03 03 7E 7C",
            "T 3F 3F 0C 0C 0C 0C 0C 0C 0C 0C 0C 0C 0C",
            "U 63 63 63 63 63 63 63 63 63 63 63 3E 1C",
            "V 63 63 63 63 63 63 63 63 36 36 3E 1C 1C",
            "W C3 C3 C3 C3 C3 C3 DB DB FF FF E7 E7 C3",
            "X 63 63 36 36 1C 1C 1C 1C 36 36 63 63 63",
            "Y 63 63 63 36 36 1C 18 18 18 18 18 18 18",
            "Z 7F 7F 03 06 06 0C 18 18 30 30 60 7F 7F",
            "a 00 00 00 00 1E 3F 03 1F 3F 33 33 3F 1F",
            "b 30 30 30 30 3E 3F 33 33 33 33 33 3F 3E",
            "c 00 00 00 00 1F 3F 30 30 30 30 30 3F 1F",
            "d 03 03 03 03 1F 3F 33 33 33 33 33 3F 1F",
            "e 00 00 00 00 1E 3F 33 33 3F 3E 30 3F 1F",
            "f 07 0F 0C 0C 1F 1F 0C 0C 0C 0C 0C 0C 0C",
            "g 00 00 00 00 3F 7F 63 63 7F 3F 03 3F 3E",
            "h 30 30 30 30 3E 3F 33 33 33 33 33 33 33",
            "i 03 03 00 00 03 03 03 03 03 03 03 03 03",
            "j 03 03 00 00 03 03 03 03 03 03 03 0F 0E",
            "k 30 30 30 30 33 36 36 3C 38 3C 36 33 33",
            "l 0E 0E 06 06 06 06 06 06 06 06 06 0F 0F",
            "m 00 00 00 00 EE FF DB DB DB DB DB DB DB",
            "n 00 00 00 00 3E 3F 33 33 33 33 33 33 33",
            "o 00 00 00 00 1E 3F 33 33 33 33 33 3F 1E",
            "p 00 00 00 3E 3F 33 33 33 33 3F 3E 30 30",
            "q 00 00 00 1F 3F 33 33 33 33 3F 1F 03 03",
            "r 00 00 00 00 1E 1F 19 18 18 18 18 18 18",
            "s 00 00 00 00 0F 1F 18 1E 0F 03 03 1F 1E",
            "t 00 0C 0C 0C 1F 1F 0C 0C 0C 0C 0C 0F 07",
            "u 00 00 00 00 33 33 33 33 33 33 33 3F 1F",
            "v 00 00 00 00 33 33 33 33 33 33 1E 1E 0C",
            "w 00 00 00 00 C3 C3 C3 DB DB DB FF E7 C3",
            "x 00 00 00 00 33 33 1E 1E 0C 1E 1E 33 33",
            "y 00 00 00 33 33 33 33 33 3F 1F 03 3F 3E",
            "z 00 00 00 00 3F 3F 06 06 0C 18 18 3F 3F",
            "% E3 E3 E6 06 0C 0C 18 18 30 30 67 C7 C7",
            ": 00 00 00 03 03 00 00 00 03 03 00 00 00",
            "/ 03 03 03 06 06 06 0C 0C 0C 18 18 18 18",
            "- 00 00 00 00 00 3F 3F 00 00 00 00 00 00",
            ". 00 00 00 00 00 00 00 00 00 00 03 03 03",
            "! 03 03 03 03 03 03 03 03 00 00 03 03 03",
            "+ 00 00 00 0C 0C 3F 3F 0C 0C 00 00 00 00",
            "( 03 06 06 0C 0C 0C 0C 0C 0C 0C 06 06 03",
            ") 0C 06 06 03 03 03 03 03 03 03 06 06 0C",
            "= 00 00 00 00 3F 3F 00 00 3F 3F 00 00 00",
            "| 03 03 03 03 03 03 03 03 03 03 03 03 03",
            "\" 1B 1B 1B 1B 00 00 00 00 00 00 00 00 00",
            "# 36 36 36 7F 7F 36 36 36 7F 7F 36 36 36",
            "$ 0C 1F 3F 30 30 3E 1F 03 03 33 3F 3E 0C",
            "& 3C 7E 66 66 3C 38 7B 6F 66 66 6E 7B 3F",
            "' 03 03 03 03 00 00 00 00 00 00 00 00 00",
            "* 00 63 36 1C 7F 1C 36 63 00 00 00 00 00",
            ", 00 00 00 00 00 00 00 00 00 03 03 03 06",
            "; 00 00 00 03 03 00 00 00 00 03 03 03 06",
            "< 00 03 06 0C 18 30 30 18 0C 06 03 00 00",
            "> 00 30 18 0C 06 03 03 06 0C 18 30 00 00",
            "? 1E 3F 33 03 06 0C 0C 0C 00 00 0C 0C 0C",
            "@ 3C 7E C3 CF DB DB DB DB DE CF C0 7C 3C",
            "[ 0F 0F 0C 0C 0C 0C 0C 0C 0C 0C 0C 0F 0F",
            "\\ 18 18 18 0C 0C 0C 06 06 06 03 03 03 03",
            "] 0F 0F 03 03 03 03 03 03 03 03 03 0F 0F",
            "^ 0C 0C 1E 1E 33 33 00 00 00 00 00 00 00",
            "_ 00 00 00 00 00 00 00 00 00 00 00 3F 3F",
            "` 06 06 03 03 00 00 00 00 00 00 00 00 00",
            "{ 07 0F 0C 0C 0C 0C 18 0C 0C 0C 0C 0F 07",
            "} 1C 1E 06 06 06 06 03 06 06 06 06 1E 1C",
            "~ 00 00 00 00 00 38 7B 6F 07 00 00 00 00",
            "  00 00 00 00 00 00 00 00 00 00 00 00 00"
        }, MediumHeight);

        private static readonly Dictionary<char, int> MediumWidths = LoadMediumWidths();

        private static Dictionary<char, int> LoadMediumWidths()
        {
            var widths = new Dictionary<char, int>();
            foreach (var glyph in MediumGlyphs)
            {
                int bits = 0, width = 0;
                foreach (byte row in glyph.Value) bits |= row;
                for (; bits != 0; bits >>= 1) width++;
                widths.Add(glyph.Key, glyph.Key == ' ' ? 3 : width);
            }
            return widths;
        }

        private static Dictionary<char, byte[]> LoadGlyphs(string[] definitions, int height = Height)
        {
            var glyphs = new Dictionary<char, byte[]>();
            foreach (string definition in definitions)
            {
                var rows = new byte[height];
                for (int y = 0; y < height; y++)
                    rows[y] = byte.Parse(definition.Substring(2 + y * 3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                glyphs.Add(definition[0], rows);
            }
            return glyphs;
        }

        internal static bool HasGlyph(char character) { return Glyphs.ContainsKey(character); }

        public static bool HasMediumGlyph(char character) { return MediumGlyphs.ContainsKey(character); }

        public static int MeasureMedium(string text)
        {
            int width = 0;
            foreach (char character in text) width += MediumWidths[character] + 1;
            return Math.Max(0, width - 1);
        }

        public static void DrawMedium(string text, int x, int y, Action<int, int> dot)
        {
            foreach (char character in text)
            {
                byte[] rows = MediumGlyphs[character];
                int width = MediumWidths[character];
                for (int row = 0; row < MediumHeight; row++)
                    for (int col = 0; col < width; col++)
                        if ((rows[row] & (1 << (width - col - 1))) != 0) dot(x + col, y + row);
                x += width + 1;
            }
        }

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
