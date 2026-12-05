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
    }
}
