using System;
using System.IO;
using System.Text;

namespace CodexToolsHost.Paper
{
    internal sealed class PaperFrame
    {
        internal readonly byte[] Pixels;
        internal readonly uint Crc;

        internal PaperFrame(byte[] pixels) : this(pixels, PaperClient.Crc32(pixels)) { }

        internal PaperFrame(byte[] pixels, uint crc)
        {
            Pixels = pixels;
            Crc = crc;
        }
    }

    internal sealed class PaperNoteCache
    {
        private const uint Signature = 0x31544e50; // PNT1
        private const int MaxTextBytes = 2048;
        private static readonly Encoding TextEncoding = new UTF8Encoding(false, true);
        internal readonly string Text;
        internal readonly PaperFrame Frame;

        internal PaperNoteCache(string text, PaperFrame frame)
        {
            Text = text;
            Frame = frame;
        }

        internal static PaperNoteCache Read(string path)
        {
            if (path == null) return null;
            try
            {
                using (var file = File.OpenRead(path))
                using (var reader = new BinaryReader(file))
                {
                    if (reader.ReadUInt32() != Signature) return null;
                    uint crc = reader.ReadUInt32();
                    int length = reader.ReadInt32();
                    if (length < 0 || length > MaxTextBytes ||
                        file.Length != 12 + length + PaperRender.ByteCount) return null;
                    string text = TextEncoding.GetString(reader.ReadBytes(length));
                    byte[] pixels = reader.ReadBytes(PaperRender.ByteCount);
                    if (pixels.Length != PaperRender.ByteCount || PaperClient.Crc32(pixels) != crc) return null;
                    return new PaperNoteCache(text, new PaperFrame(pixels, crc));
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (DecoderFallbackException) { return null; }
        }

        internal void Save(string path)
        {
            byte[] text = TextEncoding.GetBytes(Text);
            if (text.Length > MaxTextBytes) throw new IOException("便签超出桌面缓存容量。");
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(file))
                {
                    writer.Write(Signature);
                    writer.Write(Frame.Crc);
                    writer.Write(text.Length);
                    writer.Write(text);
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
