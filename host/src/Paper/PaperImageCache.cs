using System;
using System.IO;

namespace CodexToolsHost.Paper
{
    internal sealed class PaperImageCache
    {
        private const uint Signature = 0x314d4950; // PIM1
        internal readonly string Mode;
        internal readonly PaperFrame Frame;

        internal PaperImageCache(string mode, byte[] pixels)
            : this(mode, new PaperFrame(pixels, PaperClient.Crc32(pixels)))
        {
        }

        private PaperImageCache(string mode, PaperFrame frame)
        {
            Mode = mode;
            Frame = frame;
        }

        internal static PaperImageCache Read(string path)
        {
            if (path == null) return null;
            try
            {
                using (var file = File.OpenRead(path))
                using (var reader = new BinaryReader(file))
                {
                    if (file.Length != 9 + PaperRender.ByteCount || reader.ReadUInt32() != Signature) return null;
                    byte mode = reader.ReadByte();
                    if (mode > 1) return null;
                    uint crc = reader.ReadUInt32();
                    byte[] pixels = reader.ReadBytes(PaperRender.ByteCount);
                    if (pixels.Length != PaperRender.ByteCount || PaperClient.Crc32(pixels) != crc) return null;
                    return new PaperImageCache(mode == 0 ? PaperGraphics.QrMode : PaperGraphics.PhotoMode,
                        new PaperFrame(pixels, crc));
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal void Save(string path)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(file))
                {
                    writer.Write(Signature);
                    writer.Write((byte)(Mode == PaperGraphics.QrMode ? 0 : 1));
                    writer.Write(Frame.Crc);
                    writer.Write(Frame.Pixels);
                    writer.Flush();
                    file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
