using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using CodexToolsHost.Model;
using CodexToolsHost.Usage;

namespace CodexToolsHost.Paper
{
    public static partial class PaperRender
    {
        public const int Size = 200;
        public const int ByteCount = Size * Size / 8;
        public const int UpdateSeconds = 180;
        public const int StartupTextMaxBytes = 120;
        public const string DefaultStartupText = "Let us go then, you and I,\nWhen the evening is spread out against the sky";
        private const int Left = 12, Right = 188, NoteLines = 6;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly Lazy<Dictionary<char, Glyph>> Round16 =
            new Lazy<Dictionary<char, Glyph>>(LoadGlyphs);

        internal static string NormalizeStartupText(string text)
        {
            string value = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (value.Length == 0) return DefaultStartupText;
            if (Encoding.UTF8.GetByteCount(value) > StartupTextMaxBytes)
                throw new ArgumentException("启动页最多容纳 120 个 UTF-8 字节。");
            return value;
        }

        public static byte[] Startup(string text)
        {
            string value = NormalizeStartupText(text);
            var page = new Canvas();
            for (int y = -11; y < 0; y++)
                for (int x = -11; x <= 11; x++)
                    if (x * x + y * y <= 121) page.Dot(168 + x, 31 + y);
            page.Rule(151, 185, 31);
            page.Rule(162, 179, 35);
            if (value == DefaultStartupText)
            {
                page.Text("Let us go then,", 18, 39);
                page.Text("you and I,", 18, 59, 2);
                page.Rule(18, 181, 98);
                page.Text("When the evening", 18, 108);
                page.Text("is spread out", 18, 127);
                page.Text("against the sky", 18, 146);
                page.Text("T. S. Eliot", 18, 173);
                return page.Bytes;
            }

            const int lineWidth = 164;
            var lines = new List<string>();
            foreach (string paragraph in value.Split('\n'))
            {
                int start = 0, width = 0, space = -1;
                for (int index = 0; index < paragraph.Length; index++)
                {
                    int advance = GlyphFor(paragraph[index]).Width;
                    if (width + advance > lineWidth)
                    {
                        int end = space > start ? space : index;
                        lines.Add(paragraph.Substring(start, end - start).TrimEnd());
                        start = end;
                        while (start < paragraph.Length && paragraph[start] == ' ') start++;
                        index = start - 1;
                        width = 0;
                        space = -1;
                        continue;
                    }
                    if (paragraph[index] == ' ') space = index;
                    width += advance;
                }
                lines.Add(paragraph.Substring(start).TrimEnd());
                if (lines.Count > 6) throw new ArgumentException("启动页最多排 6 行。");
            }
            int top = 47 + (135 - 16 - (lines.Count - 1) * 21) / 2;
            for (int i = 0; i < lines.Count; i++) page.Text(lines[i], 18, top + i * 21);
            return page.Bytes;
        }

        public static byte[] Note(string text, DateTimeOffset syncedAt)
        {
            return Note(text, syncedAt, true, false);
        }

        internal static byte[] Note(string text, DateTimeOffset syncedAt, bool showSyncTime, bool autoNumber = false)
        {
            int left = autoNumber ? 8 : Left;
            int right = autoNumber ? 192 : Right;
            int bodyLeft = autoNumber ? 22 : Left;
            int maxWidth = right - bodyLeft;
            var lines = new List<KeyValuePair<string, int>>();
            int nextNumber = 1;
            foreach (string paragraph in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                bool hasNumber = autoNumber && paragraph.Trim().Length > 0;
                int lineNumber = hasNumber ? nextNumber++ : 0;
                int width = 0, start = 0;
                for (int i = 0; i < paragraph.Length; ++i)
                {
                    int advance = GlyphFor(paragraph[i]).Width;
                    if (width + advance > maxWidth)
                    {
                        lines.Add(new KeyValuePair<string, int>(paragraph.Substring(start, i - start), lineNumber));
                        lineNumber = 0;
                        start = i;
                        width = 0;
                    }
                    width += advance;
                }
                lines.Add(new KeyValuePair<string, int>(paragraph.Substring(start), lineNumber));
                if (lines.Count > NoteLines)
                    throw new ArgumentException(autoNumber
                        ? "便签最多 6 行，自动编号时每行最多 10 个全宽字符。"
                        : "便签最多 6 行，每行最多 11 个全宽字符。");
            }
            var page = new Canvas();
            page.Text("便签", left, 6, bold: true);
            RightMediumText(page, Time(syncedAt, showSyncTime ? "MM/dd HH:mm" : "MM/dd"), right, 8);
            page.Rule(left, right - 1, 26);
            page.Rule(left, right - 1, 27);
            for (int i = 0; i < lines.Count; i++)
            {
                int y = 37 + i * 27;
                if (autoNumber && lines[i].Value > 0)
                    PaperPixelFont.DrawMedium(lines[i].Value.ToString(Invariant) + ".", left, y + 2, page.Dot);
                page.Text(lines[i].Key, bodyLeft, y, bold: true);
            }
            return page.Bytes;
        }

        public static byte[] Quota(QuotaSnapshot data, DateTimeOffset now)
        {
            return Quota(data, now, true, true);
        }

        internal static byte[] Quota(QuotaSnapshot data, DateTimeOffset now, bool showReset, bool showObservation)
        {
            data = data ?? QuotaSnapshot.EmptyStale();
            bool secondary = data.SecondaryWindowMinutes == 10080 ||
                (data.PrimaryWindowMinutes != 10080 && data.SecondaryRemainingPercent.HasValue);
            int? minutes = secondary ? data.SecondaryWindowMinutes : data.PrimaryWindowMinutes;
            int? remaining = secondary ? data.SecondaryRemainingPercent : data.PrimaryRemainingPercent;
            DateTimeOffset? reset = secondary ? data.SecondaryResetsAt : data.PrimaryResetsAt;
            var page = new Canvas();
            page.Text(minutes == 10080 ? "七日剩余额度" : "剩余额度", Left, 12);
            page.RightText(Time(now, "MM/dd"), Right, 12);
            page.Rule(Left, Right - 1, 42);
            string number = remaining.HasValue
                ? Math.Max(0, Math.Min(100, remaining.Value)).ToString(Invariant) : "--";
            if (remaining.HasValue)
            {
                int width = page.Number(number, Left, 54, 136, 74);
                page.Number("%", Left + width + 10, 101, 26, 27);
            }
            else page.Text(number, Left, 38, 6);
            page.Rule(Left, Right - 1, 145);
            if (showReset)
            {
                page.Text("重置", Left, 153);
                page.RightText(reset.HasValue ? Time(reset.Value, "MM/dd HH:mm") : "--", Right, 153);
            }
            if (showObservation)
            {
                page.Text("更新", Left, 175);
                string observed = data.ObservedAt == DateTimeOffset.MinValue ? "--" : Time(data.ObservedAt, "HH:mm");
                page.RightText(data.IsStale && observed != "--" ? "过期 " + observed : observed, Right, 175);
            }
            else if (data.IsStale && remaining.HasValue) page.Text("过期", Left, 175);
            return page.Bytes;
        }

        public static long[] ClosedBuckets(UsageReport report, DateTimeOffset now, out DateTimeOffset end)
        {
            long cadence = TimeSpan.FromSeconds(UpdateSeconds).Ticks;
            end = new DateTimeOffset(now.UtcTicks - now.UtcTicks % cadence, TimeSpan.Zero);
            DateTimeOffset first = end.AddHours(-1);
            var values = new long[20];
            if (report == null || report.RecentActivity == null) return values;
            foreach (UsageActivityEvent item in report.RecentActivity)
            {
                if (item == null || item.Time < first || item.Time >= end) continue;
                int bucket = (int)((item.Time.UtcTicks - first.UtcTicks) / cadence);
                values[bucket] = checked(values[bucket] + item.InputTokens + item.OutputTokens);
            }
            return values;
        }

        public static byte[] Curve(UsageReport report, DateTimeOffset now)
        {
            return Curve(report, now, false);
        }

        internal static byte[] Curve(UsageReport report, DateTimeOffset now, bool relativeLabels)
        {
            DateTimeOffset end;
            long[] values = ClosedBuckets(report, now, out end);
            UsageActivitySnapshot availability = UsageActivity.Create(report, now);
            bool draw = availability.IsReady && !availability.IsStale && report.FilesPending == 0;
            var page = new Canvas();
            page.Text("最近一小时", Left, 10);
            page.RightText(Time(end, "MM/dd"), Right, 10);
            long top = 0, total = 0;
            foreach (long value in values)
            {
                top = Math.Max(top, value);
                total = checked(total + value);
            }
            string unit = top >= 1000000 ? "百万" : "千";
            double divisor = top >= 1000000 ? 1000000 : 1000;
            page.Text(unit + " Token / 3 分钟", Left, 32);
            if (!draw)
                page.Text(availability.Status, 64, 92);
            else
                Plot(page, values, top, divisor);
            if (relativeLabels)
            {
                PaperPixelFont.Draw("-60M", 32, 146, 1, page.Dot);
                PaperPixelFont.Draw("-30M", 97, 146, 1, page.Dot);
                RightPixelText(page, "0M", Right, 146);
            }
            else
            {
                page.Text(Time(end.AddHours(-1), "HH:mm"), 32, 142);
                page.Text(Time(end.AddMinutes(-30), "HH:mm"), 91, 142);
                page.RightText(Time(end, "HH:mm"), Right, 142);
            }
            page.Rule(Left, Right - 1, 165);
            page.Text("合计", Left, 173);
            string totalText = total >= 10000 ? (total / 10000.0).ToString("0.#", Invariant) + " 万" : total.ToString(Invariant);
            page.RightText(draw ? (availability.IsPartial ? "≥" : "") + totalText + " Token" : "--", Right, 173);
            return page.Bytes;
        }

        private static void Plot(Canvas page, long[] values, long peak, double divisor)
        {
            const int x0 = 32, x1 = 187, y0 = 136, height = 73;
            double desired = Math.Max(1, Math.Ceiling(peak / (3 * divisor)));
            double quantum = Math.Pow(10, Math.Floor(Math.Log10(desired)));
            double step = Math.Ceiling(desired / quantum) * quantum;
            double top = step * divisor * 3;
            for (int i = 0; i <= 3; ++i)
            {
                int y = y0 - i * height / 3;
                page.RightText((step * i).ToString("0", Invariant), x0 - 4, y - 9);
                if (i != 0)
                    for (int x = x0; x <= x1; x += 4) page.Dot(x, y);
            }
            page.Rule(x0, x1, y0);
            page.Vertical(x0, y0 - height, y0);
            int lastY = y0;
            for (int i = 0; i < values.Length; ++i)
            {
                int x = x0 + i * (x1 - x0) / values.Length;
                int xx = x0 + (i + 1) * (x1 - x0) / values.Length;
                int y = y0 - (int)(height * (values[i] / top));
                int topY = Math.Min(lastY, y) - 1;
                int bottomY = Math.Max(lastY, y);
                page.Vertical(x, topY, bottomY);
                page.Vertical(x + 1, topY, bottomY);
                page.Rule(x, xx, y - 1);
                page.Rule(x, xx, y);
                lastY = y;
            }
        }

        public static Bitmap Preview(byte[] data)
        {
            if (data == null || data.Length != ByteCount) throw new ArgumentException("Invalid paper frame");
            var bitmap = new Bitmap(Size, Size, PixelFormat.Format1bppIndexed);
            var palette = bitmap.Palette;
            palette.Entries[0] = Color.Black;
            palette.Entries[1] = Color.White;
            bitmap.Palette = palette;
            var bits = bitmap.LockBits(new Rectangle(0, 0, Size, Size), ImageLockMode.WriteOnly, bitmap.PixelFormat);
            try
            {
                for (int y = 0; y < Size; ++y)
                    Marshal.Copy(data, y * (Size / 8), IntPtr.Add(bits.Scan0, y * bits.Stride), Size / 8);
            }
            finally { bitmap.UnlockBits(bits); }
            return bitmap;
        }

        private static string Time(DateTimeOffset point, string format)
        {
            return point.ToLocalTime().ToString(format, Invariant);
        }

        internal static bool HasGlyph(char character) { return Round16.Value.ContainsKey(character); }

        private static Glyph GlyphFor(char character)
        {
            Glyph glyph;
            if (!Round16.Value.TryGetValue(character, out glyph))
                throw new ArgumentException("16 像素圆体缺少字符 U+" + ((int)character).ToString("X4", Invariant) + "。");
            return glyph;
        }

        private sealed class Glyph
        {
            public readonly int Width;
            public readonly byte[] Bits;
            public Glyph(int width, byte[] bits) { Width = width; Bits = bits; }
        }

        private static Dictionary<char, Glyph> LoadGlyphs()
        {
            using (var asset = typeof(PaperRender).Assembly.GetManifestResourceStream("CodexToolsHost.Paper.Round16"))
            using (var compressed = new GZipStream(asset, CompressionMode.Decompress))
            using (var reader = new BinaryReader(compressed))
            {
                if (reader.ReadInt32() != 0x36315052) throw new InvalidDataException("圆体资源损坏。");
                int count = reader.ReadUInt16();
                var result = new Dictionary<char, Glyph>(count);
                for (int i = 0; i < count; ++i)
                    result.Add((char)reader.ReadUInt16(), new Glyph(reader.ReadByte(), reader.ReadBytes(32)));
                return result;
            }
        }

        private sealed class Canvas
        {
            public readonly byte[] Bytes = new byte[ByteCount];
            public Canvas() { for (int i = 0; i < Bytes.Length; ++i) Bytes[i] = 0xff; }
            public void Dot(int x, int y) { Pixel(x, y, true); }
            public void WhiteDot(int x, int y) { Pixel(x, y, false); }

            private void Pixel(int x, int y, bool black)
            {
                if ((uint)x < Size && (uint)y < Size)
                {
                    int index = y * (Size / 8) + x / 8;
                    int mask = 128 >> (x % 8);
                    Bytes[index] = (byte)(black ? Bytes[index] & ~mask : Bytes[index] | mask);
                }
            }
            public void Rule(int a, int b, int y) { for (int x = a; x <= b; ++x) Dot(x, y); }
            public void Vertical(int x, int a, int b) { for (int y = a; y <= b; ++y) Dot(x, y); }
            public int Number(string text, int x, int y, int width, int height)
            {
                using (var family = new Font("Bahnschrift", 72, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var path = new GraphicsPath())
                using (var bitmap = new Bitmap(width, height))
                {
                    path.AddString(text, family.FontFamily, (int)family.Style, 72, PointF.Empty,
                        StringFormat.GenericTypographic);
                    RectangleF bounds = path.GetBounds();
                    float scale = Math.Min(width / bounds.Width, height / bounds.Height);
                    float scaledHeight = bounds.Height * scale;
                    using (var transform = new Matrix(scale, 0, 0, scale, -bounds.X * scale,
                        height - scaledHeight - bounds.Y * scale))
                        path.Transform(transform);
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        graphics.Clear(Color.White);
                        graphics.SmoothingMode = SmoothingMode.None;
                        graphics.FillPath(Brushes.Black, path);
                    }
                    int advance = (int)Math.Ceiling(bounds.Width * scale);
                    for (int row = 0; row < height; row++)
                        for (int col = 0; col < advance && col < width; col++)
                            if (bitmap.GetPixel(col, row).R < 128) Dot(x + col, y + row);
                    return advance;
                }
            }
            public void RightText(string value, int x, int y, bool bold = false)
            {
                int width = 0;
                foreach (char character in value) width += GlyphFor(character).Width;
                Text(value, x - width, y, bold: bold);
            }
            public void Text(string value, int x, int y, int scale = 1, bool white = false, bool bold = false)
            {
                foreach (char character in value)
                {
                    Glyph glyph = GlyphFor(character);
                    for (int row = 0; row < 16; ++row)
                        for (int col = 0; col < glyph.Width; ++col)
                            if (GlyphPixel(glyph, row, col))
                            {
                                bool widen = bold && scale == 1 && col + 2 < glyph.Width &&
                                    !GlyphPixel(glyph, row, col + 1) && !GlyphPixel(glyph, row, col + 2);
                                for (int dy = 0; dy < scale; ++dy)
                                {
                                    for (int dx = 0; dx < scale; dx++)
                                        Pixel(x + col * scale + dx, y + row * scale + dy, !white);
                                    if (widen)
                                        Pixel(x + col + 1, y + row + dy, !white);
                                }
                            }
                    x += glyph.Width * scale;
                }
            }
            private static bool GlyphPixel(Glyph glyph, int row, int col)
            {
                return (glyph.Bits[row * 2 + col / 8] & (128 >> (col % 8))) != 0;
            }
        }
    }
}
