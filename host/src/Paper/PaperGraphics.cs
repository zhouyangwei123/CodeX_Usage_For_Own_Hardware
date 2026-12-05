using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace CodexToolsHost.Paper
{
    public static class PaperGraphics
    {
        internal const int MaxImageBytes = 2 * 1024 * 1024;
        internal const string QrMode = "qr", PhotoMode = "photo";
        private const int MaxSourcePixels = 16000000;
        private const int QrInkThreshold = 95, QrMargin = 12;

        public static byte[] ImageFrame(byte[] data, string fit, string dither)
        {
            return ImageFrame(data, fit, dither, PhotoMode);
        }

        public static byte[] ImageFrame(byte[] data, string fit = "contain", string dither = "floyd",
            string mode = PhotoMode)
        {
            if (data == null || data.Length == 0 || data.Length > MaxImageBytes)
                throw new ArgumentException("图片大小须在 1 字节至 2 MB 之间。");
            if (mode != QrMode && mode != PhotoMode) throw new ArgumentException("mode 须为 qr 或 photo。");
            if (mode == PhotoMode)
            {
                if (fit != "cover" && fit != "contain") throw new ArgumentException("fit 须为 cover 或 contain。");
                if (dither != "floyd" && dither != "none") throw new ArgumentException("dither 须为 floyd 或 none。");
            }

            try
            {
                using (var input = new MemoryStream(data, false))
                using (var source = Image.FromStream(input, false, false))
                {
                    Guid format = source.RawFormat.Guid;
                    if (format != ImageFormat.Png.Guid && format != ImageFormat.Bmp.Guid && format != ImageFormat.Jpeg.Guid)
                        throw new ArgumentException("图片须为 PNG、BMP 或 JPEG。");
                    if ((long)source.Width * source.Height > MaxSourcePixels)
                        throw new ArgumentException("原图不得超过 1600 万像素。");
                    return mode == QrMode ? QrFrame(source) : PhotoFrame(source, fit == "cover", dither == "floyd");
                }
            }
            catch (ExternalException) { throw new ArgumentException("无法解码图片。"); }
            catch (OutOfMemoryException) { throw new ArgumentException("无法解码图片或图片尺寸过大。"); }
        }

        private static byte[] PhotoFrame(Image source, bool cover, bool floyd)
        {
            const int size = PaperRender.Size;
            double horizontal = (double)size / source.Width, vertical = (double)size / source.Height;
            double ratio = cover ? Math.Max(horizontal, vertical) : Math.Min(horizontal, vertical);
            // Crop in source coordinates so even very wide images have a small destination rectangle.
            float width = (float)Math.Min(source.Width, size / ratio);
            float height = (float)Math.Min(source.Height, size / ratio);
            int scaledWidth = Math.Max(1, (int)Math.Round(width * ratio));
            int scaledHeight = Math.Max(1, (int)Math.Round(height * ratio));
            using (var scaled = new Bitmap(size, size, PixelFormat.Format24bppRgb))
            {
                using (var graphics = Graphics.FromImage(scaled))
                using (var edges = new ImageAttributes())
                {
                    graphics.Clear(Color.White);
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    edges.SetWrapMode(WrapMode.TileFlipXY);
                    graphics.DrawImage(source, new Rectangle((size - scaledWidth) / 2, (size - scaledHeight) / 2,
                        scaledWidth, scaledHeight), (source.Width - width) / 2, (source.Height - height) / 2,
                        width, height, GraphicsUnit.Pixel, edges);
                }
                return Binarize(scaled, floyd);
            }
        }

        private static byte[] QrFrame(Image source)
        {
            int width = source.Width, height = source.Height;
            var bounds = new Rectangle(0, 0, width, height);
            var ink = new byte[width * height];
            Rectangle crop;
            using (var flattened = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                using (var graphics = Graphics.FromImage(flattened))
                {
                    graphics.Clear(Color.White);
                    graphics.DrawImage(source, bounds, bounds, GraphicsUnit.Pixel);
                }
                crop = FindInkBand(flattened, ink);
            }

            const int size = PaperRender.Size, target = size - 2 * QrMargin;
            var output = new byte[PaperRender.ByteCount];
            for (int i = 0; i < output.Length; ++i) output[i] = 0xff;
            if (crop.IsEmpty) return output;

            int side = Math.Max(crop.Width, crop.Height);
            Rectangle sample = crop;
            if (Math.Min(crop.Width, crop.Height) * 10 >= side * 9)
                sample = new Rectangle(crop.X - (side - crop.Width) / 2, crop.Y - (side - crop.Height) / 2, side, side);
            int scaledWidth = Math.Max(1, (int)Math.Round((double)target * sample.Width / side));
            int scaledHeight = Math.Max(1, (int)Math.Round((double)target * sample.Height / side));
            int left = (size - scaledWidth) / 2, top = (size - scaledHeight) / 2;
            for (int y = 0; y < scaledHeight; ++y)
            {
                int sy = sample.Y + (int)((2L * y + 1) * sample.Height / (2 * scaledHeight));
                for (int x = 0; x < scaledWidth; ++x)
                {
                    int sx = sample.X + (int)((2L * x + 1) * sample.Width / (2 * scaledWidth));
                    if (!crop.Contains(sx, sy) || ink[sy * width + sx] == 0) continue;
                    int screenX = left + x;
                    output[(top + y) * (size / 8) + screenX / 8] &= (byte)~(128 >> (screenX % 8));
                }
            }
            return output;
        }

        private static Rectangle FindInkBand(Bitmap image, byte[] ink)
        {
            int width = image.Width, height = image.Height, gap = Math.Max(12, height / 40);
            var row = new byte[width * 3];
            Rectangle band = Rectangle.Empty, largest = Rectangle.Empty;
            var bits = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, image.PixelFormat);
            try
            {
                for (int y = 0; y < height; ++y)
                {
                    Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                    int minX = width, maxX = -1;
                    for (int x = 0; x < width; ++x)
                    {
                        int i = 3 * x;
                        int distanceFromWhite = 255 - Math.Min(row[i], Math.Min(row[i + 1], row[i + 2]));
                        if (distanceFromWhite < QrInkThreshold) continue;
                        ink[y * width + x] = 1;
                        minX = Math.Min(minX, x);
                        maxX = x;
                    }
                    if (maxX < 0) continue;
                    var rowBounds = new Rectangle(minX, y, maxX - minX + 1, 1);
                    if (band.IsEmpty || y - band.Bottom >= gap)
                    {
                        largest = LargerBand(largest, band);
                        band = rowBounds;
                    }
                    else band = Rectangle.Union(band, rowBounds);
                }
            }
            finally { image.UnlockBits(bits); }
            return LargerBand(largest, band);
        }

        private static Rectangle LargerBand(Rectangle first, Rectangle second)
        {
            int firstArea = first.Width * first.Height, secondArea = second.Width * second.Height;
            return secondArea > firstArea || secondArea == firstArea && second.Height > first.Height ? second : first;
        }

        private static byte[] Binarize(Bitmap image, bool floyd)
        {
            const int size = PaperRender.Size;
            var output = new byte[PaperRender.ByteCount];
            var current = new double[size + 2];
            var next = new double[size + 2];
            for (int y = 0; y < size; ++y)
            {
                for (int x = 0; x < size; ++x)
                {
                    Color color = image.GetPixel(x, y);
                    double ink = (299 * color.R + 587 * color.G + 114 * color.B) / 1000.0 + current[x + 1];
                    bool white = ink >= 128;
                    if (white) output[y * (size / 8) + x / 8] |= (byte)(128 >> (x % 8));
                    if (floyd)
                    {
                        double error = (ink - (white ? 255 : 0)) / 16;
                        current[x + 2] += 7 * error;
                        next[x] += 3 * error;
                        next[x + 1] += 5 * error;
                        next[x + 2] += error;
                    }
                }
                var previous = current;
                current = next;
                next = previous;
                Array.Clear(next, 0, next.Length);
            }
            return output;
        }
    }
}
