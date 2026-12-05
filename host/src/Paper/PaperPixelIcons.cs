using System;

namespace CodexToolsHost.Paper
{
    internal static class PaperPixelIcons
    {
        private static readonly byte[] ResetRows = { 0x1d, 0x23, 0x47, 0x40, 0x41, 0x22, 0x1c };

        internal static void Reset(int x, int y, Action<int, int> pixel)
        {
            for (int row = 0; row < ResetRows.Length; row++)
                for (int col = 0; col < 7; col++)
                    if ((ResetRows[row] & (0x40 >> col)) != 0) pixel(x + col, y + row);
        }

        internal static void CrescentAndStars(int x, int y, Action<int, int> pixel)
        {
            for (int row = 0; row < 20; row++)
                for (int col = 0; col < 20; col++)
                {
                    int dx = col - 8, dy = row - 10;
                    int cutX = col - 12, cutY = row - 6;
                    if (dx * dx + dy * dy <= 72 && cutX * cutX + cutY * cutY > 58)
                        pixel(x + col, y + row);
                }
            Cross(x + 11, y + 2, pixel);
            Cross(x + 17, y + 6, pixel);
            Cross(x + 17, y + 13, pixel);
        }

        private static void Cross(int x, int y, Action<int, int> pixel)
        {
            pixel(x, y);
            pixel(x - 1, y);
            pixel(x + 1, y);
            pixel(x, y - 1);
            pixel(x, y + 1);
        }

        internal static void StampFrame(int x, int y, int width, int height, Action<int, int> pixel)
        {
            for (int row = 0; row < height; row++)
                for (int col = 0; col < width; col++)
                {
                    int edge = Math.Min(Math.Min(row, height - 1 - row), Math.Min(col, width - 1 - col));
                    if (edge < 2 || edge == 4) pixel(x + col, y + row);
                }
        }
    }
}
