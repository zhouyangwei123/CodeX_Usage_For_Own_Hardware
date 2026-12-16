using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using ThreadMonitor = System.Threading.Monitor;
using CodexToolsHost.Protocol;

namespace CodexToolsHost.Paper
{
    public sealed class PaperStatus
    {
        public byte Selected { get; private set; }
        public byte Rendered { get; private set; }
        public bool DisplayFault { get; private set; }
        public byte AvailablePages { get; private set; }
        public uint RenderedCrc { get; private set; }

        internal PaperStatus(byte[] data)
        {
            Selected = data[0];
            Rendered = data[1];
            DisplayFault = data[2] != 0;
            AvailablePages = data[3];
            RenderedCrc = BitConverter.ToUInt32(data, 4);
        }
    }

    public sealed class PaperStartupState
    {
        public string Text { get; private set; }
        public uint ImageCrc { get; private set; }

        internal PaperStartupState(string text, uint imageCrc)
        {
            Text = text;
            ImageCrc = imageCrc;
        }
    }

    public sealed partial class PaperClient : IDisposable
    {
        public const byte StartupPage = 3;
        private const int StartupMetadataBytes = 128;
        private static readonly Encoding StartupEncoding = new UTF8Encoding(false, true);
        private readonly IDeviceLink _link;
        private readonly Func<bool> _ready;
        private readonly object _transfer = new object(), _response = new object();
        private ushort _transaction, _wantedId;
        private byte _wantedType;
        private byte[] _ack;
        private int _connection;
        private int _readerAck=-1;
        internal void StartReader(Func<bool> stillCurrent,bool prepare=false)
        {
            lock(_transfer)
            {
                int connection;
                lock(_response)
                {
                    connection=_connection;
                    CheckConnection(connection);
                    if(!stillCurrent())throw new IOException("设备已变化，请重新连接。");
                    _readerAck=-1;
                }
                if(!_link.Send(FrameCodec.MsgReaderEnter,Encoding.ASCII.GetBytes(prepare?"R02MSC0L":"R02MSC01")))
                    throw new IOException("未能发送读卡器启动指令。");
                var wait=Stopwatch.StartNew();
                lock(_response)
                {
                    while(_readerAck<0 && wait.ElapsedMilliseconds<2500)
                    {
                        CheckConnection(connection);
                        ThreadMonitor.Wait(_response,Math.Max(1,2500-(int)wait.ElapsedMilliseconds));
                    }
                    if(_readerAck<0)throw new IOException("设备未确认。请查看墨水屏或等待重新连接。");
                    if(_readerAck!=0)throw new IOException("设备正忙，请松开侧键，等刷新完成再试。");
                }
            }
        }
        private int _startupRevision;
        private bool _disposed;
        private PaperStatus _status;
        private InkStatus _ink;
        internal InkStatus Ink { get { lock(_response) return _ink; } }
        internal bool InkCommand(byte op, byte value, ushort revision)
        {
            return _ready() && _link.Send(FrameCodec.MsgInkCtrl, new byte[] {
                op, value, (byte)revision, (byte)(revision >> 8) });
        }
        private PaperStartupState _startup;

        public PaperClient(IDeviceLink link, Func<bool> ready = null)
        {
            _link = link;
            _ready = ready ?? (() => link.IsConnected);
            _link.FrameReceived += Receive;
            _link.Disconnected += Reset;
        }

        public PaperStatus Status { get { lock (_response) return _status; } }
        public PaperStartupState Startup { get { lock (_response) return _startup; } }

        public bool Query()
        {
            return _ready() && _link.Send(FrameCodec.MsgPaperQuery, null);
        }

        public bool QueryStartup()
        {
            return _ready() && _link.Send(FrameCodec.MsgPaperStartupQuery, null);
        }

        internal PaperStartupState ReadStartup()
        {
            const int timeoutMs = 1500;
            lock (_transfer)
            {
                int connection, revision;
                lock (_response)
                {
                    connection = _connection;
                    revision = _startupRevision;
                    CheckConnection(connection);
                }
                if (!QueryStartup()) throw new IOException("无法读取设备启动页状态。");
                var wait = Stopwatch.StartNew();
                lock (_response)
                {
                    while (_startupRevision == revision)
                    {
                        CheckConnection(connection);
                        int remaining = timeoutMs - (int)wait.ElapsedMilliseconds;
                        if (remaining <= 0) throw new IOException("读取设备启动页状态超时。");
                        ThreadMonitor.Wait(_response, remaining);
                    }
                    CheckConnection(connection);
                    return _startup;
                }
            }
        }

        public uint SendPage(byte page, byte[] bitmap, bool show)
        {
            return SendPage(page, bitmap, show, null);
        }

        internal uint SendPage(byte page, byte[] bitmap, bool show, Action ensureConnection)
        {
            if (page > 2 || (show && page != 2) || bitmap == null || bitmap.Length != PaperRender.ByteCount)
                throw new ArgumentException("Invalid R0.2 paper page");
            return SendPayload(page, bitmap, show, ensureConnection, ensureConnection);
        }

        public uint SendStartup(byte[] bitmap, string text)
        {
            return SendStartup(bitmap, text, null);
        }

        internal uint SendStartup(byte[] bitmap, string text, Action beforeCommit)
        {
            if (bitmap == null || bitmap.Length != PaperRender.ByteCount)
                throw new ArgumentException("Invalid R0.2 startup bitmap");
            string normalized = PaperRender.NormalizeStartupText(text);
            byte[] encoded = StartupEncoding.GetBytes(normalized);
            var record = new byte[PaperRender.ByteCount + StartupMetadataBytes];
            Array.Copy(bitmap, record, bitmap.Length);
            record[bitmap.Length] = (byte)encoded.Length;
            Array.Copy(encoded, 0, record, bitmap.Length + 1, encoded.Length);
            uint crc = Crc32(bitmap);
            SendPayload(StartupPage, record, false, beforeCommit, afterCommit: connection =>
            {
                lock (_response)
                    if (!_disposed && _connection == connection) UpdateStartup(normalized, crc);
            });
            return crc;
        }

        internal void SendAdventure(byte[] frame,ushort revision,Action check)
        {
            if(frame==null || frame.Length!=PaperRender.ByteCount)throw new InvalidDataException();
            SendPayload(5,frame,false,check,check,null,revision);
        }
        private uint SendPayload(byte page, byte[] bitmap, bool show, Action beforeCommit = null,
            Action beforeBegin = null, Action<int> afterCommit = null, ushort? revision = null)
        {
            lock (_transfer)
            {
                int connection;
                lock (_response) connection = _connection;
                if (beforeBegin != null) beforeBegin();
                uint crc = Crc32(bitmap);
                ushort id = ++_transaction;
                byte[] begin = { page, (byte)(show ? 1 : 0), (byte)id, (byte)(id >> 8), 0, 0, 0, 0 };
                Array.Copy(BitConverter.GetBytes(crc), 0, begin, 4, 4);
                if(revision.HasValue){
                    Array.Resize(ref begin,10);
                    Array.Copy(BitConverter.GetBytes(revision.Value),0,begin,8,2);
                }
                Exchange(FrameCodec.MsgPaperBegin, begin, id, 0, connection);
                for (int offset = 0; offset < bitmap.Length;)
                {
                    int count = Math.Min(FrameCodec.MaxPayload - 4, bitmap.Length - offset);
                    var chunk = new byte[count + 4];
                    chunk[0] = (byte)id;
                    chunk[1] = (byte)(id >> 8);
                    chunk[2] = (byte)offset;
                    chunk[3] = (byte)(offset >> 8);
                    Array.Copy(bitmap, offset, chunk, 4, count);
                    offset += count;
                    Exchange(FrameCodec.MsgPaperData, chunk, id, offset, connection);
                }
                if (beforeCommit != null) beforeCommit();
                Exchange(FrameCodec.MsgPaperEnd, BitConverter.GetBytes(id), id, bitmap.Length, connection);
                if (afterCommit != null) afterCommit(connection);
                return crc;
            }
        }

        private void Exchange(byte type, byte[] data, ushort id, int offset, int connection)
        {
            lock (_response)
            {
                CheckConnection(connection);
                _wantedType = type;
                _wantedId = id;
                _ack = null;
            }
            if (!_link.Send(type, data)) throw new IOException("墨水屏已断开。");
            var wait = Stopwatch.StartNew();
            byte[] reply;
            lock (_response)
            {
                while (_ack == null && wait.ElapsedMilliseconds < 2500)
                {
                    CheckConnection(connection);
                    ThreadMonitor.Wait(_response, Math.Max(1, 2500 - (int)wait.ElapsedMilliseconds));
                }
                CheckConnection(connection);
                reply = _ack;
                _wantedType = 0;
            }
            if (reply == null) throw new IOException("墨水屏同步超时。");
            if (reply[1] == 4) throw new IOException("板载 Flash 保存画面失败。");
            if (reply[1] != 0 || BitConverter.ToUInt16(reply, 4) != offset)
                throw new IOException("墨水屏拒绝了这次画面传输。");
        }

        private void CheckConnection(int connection)
        {
            if (_disposed || connection != _connection || !_ready())
                throw new IOException("墨水屏当前无法同步。");
        }

        private void Receive(byte type, byte[] data)
        {
            lock (_response)
            {
                if (_disposed) return;
                if(type==0x89 && data.Length>=5 && data[0]==_cardOp && data[1]==_cardSlot &&
                    BitConverter.ToUInt16(data,2)==_cardTag)
                {
                    _cardReply=data;
                    ThreadMonitor.PulseAll(_response);
                }
                else if (type == FrameCodec.MsgAck && data.Length==2 && data[0]==FrameCodec.MsgReaderEnter)
                {
                    _readerAck=data[1];
                    ThreadMonitor.PulseAll(_response);
                }
                else if (type == FrameCodec.MsgInkState && (data.Length==10 || data.Length==15) && data[0] == 1 &&
                    data[1] <= 1 && data[2] <= 1 && data[3] < 42 && data[4] < 8 && data[5] <= 5 && data[6] <= 2)
                    _ink = new InkStatus(data);
                else if (type == FrameCodec.MsgPaperStatus && data.Length == 8)
                    _status = new PaperStatus(data);
                else if (type == FrameCodec.MsgPaperStartupText && data.Length >= 4 &&
                         data.Length <= 4 + PaperRender.StartupTextMaxBytes)
                {
                    try
                    {
                        string value = data.Length == 4 ? PaperRender.DefaultStartupText :
                            StartupEncoding.GetString(data, 4, data.Length - 4);
                        uint crc = BitConverter.ToUInt32(data, 0);
                        UpdateStartup(value, crc);
                        ++_startupRevision;
                        ThreadMonitor.PulseAll(_response);
                    }
                    catch (DecoderFallbackException) { }
                }
                else if (type == FrameCodec.MsgAck && data.Length == 6 &&
                         data[0] == _wantedType && BitConverter.ToUInt16(data, 2) == _wantedId)
                {
                    _ack = data;
                    ThreadMonitor.PulseAll(_response);
                }
            }
        }

        private void UpdateStartup(string text, uint crc)
        {
            if (_startup == null || _startup.ImageCrc != crc || _startup.Text != text)
                _startup = new PaperStartupState(text, crc);
        }

        private void Reset()
        {
            lock (_response)
            {
                ++_connection;
                _ink = null;
                _status = null;
                _startup = null;
                _wantedType = 0;
                ThreadMonitor.PulseAll(_response);
            }
        }

        public static uint Crc32(byte[] data)
        {
            return Crc32(data, 0, data.Length);
        }

        internal static uint Crc32(byte[] data, int start, int count)
        {
            uint crc = 0xffffffffu;
            for (int i = start; i < start + count; i++)
            {
                crc ^= data[i];
                for (int bit = 0; bit < 8; ++bit)
                    crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
            return ~crc;
        }

        public void Dispose()
        {
            _link.FrameReceived -= Receive;
            _link.Disconnected -= Reset;
            lock (_response)
            {
                _disposed = true;
                ThreadMonitor.PulseAll(_response);
            }
        }
    }
}
