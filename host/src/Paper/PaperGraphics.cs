using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace CodexToolsHost.Paper
{
    public static partial class PaperGraphics
    {
        internal const int MaxImageBytes = 2 * 1024 * 1024;
        private const int MaxSourcePixels = 16000000;

        public static byte[] ImageFrame(byte[] data, string fit = "contain", string dither = "floyd")
        {
            if (data == null || data.Length == 0 || data.Length > MaxImageBytes)
                throw new ArgumentException("图片大小须在 1 字节至 2 MB 之间。");
            if (fit != "cover" && fit != "contain") throw new ArgumentException("fit 须为 cover 或 contain。");
            if (dither != "floyd" && dither != "none") throw new ArgumentException("dither 须为 floyd 或 none。");

            const int size = PaperRender.Size;
            try
            {
                using (var input = new MemoryStream(data, false))
                using (var source = Image.FromStream(input, false, false))
                using (var scaled = new Bitmap(size, size, PixelFormat.Format24bppRgb))
                {
                    Guid format = source.RawFormat.Guid;
                    if (format != ImageFormat.Png.Guid && format != ImageFormat.Bmp.Guid && format != ImageFormat.Jpeg.Guid)
                        throw new ArgumentException("图片须为 PNG、BMP 或 JPEG。");
                    if ((long)source.Width * source.Height > MaxSourcePixels)
                        throw new ArgumentException("原图不得超过 1600 万像素。");
                    double horizontal = (double)size / source.Width, vertical = (double)size / source.Height;
                    double ratio = fit == "cover" ? Math.Max(horizontal, vertical) : Math.Min(horizontal, vertical);
                    // Crop in source coordinates so even very wide images have a small destination rectangle.
                    float width = (float)Math.Min(source.Width, size / ratio);
                    float height = (float)Math.Min(source.Height, size / ratio);
                    int scaledWidth = Math.Max(1, (int)Math.Round(width * ratio));
                    int scaledHeight = Math.Max(1, (int)Math.Round(height * ratio));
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
                    return Binarize(scaled, dither == "floyd");
                }
            }
            catch (ExternalException) { throw new ArgumentException("无法解码图片。"); }
            catch (OutOfMemoryException) { throw new ArgumentException("无法解码图片或图片尺寸过大。"); }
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
