using System;
using System.Management;
using System.Text;
using CodexToolsHost.Updates;

namespace CodexToolsHost.Protocol
{
    public sealed class R02DeviceInfo
    {
        public const string Model = "B-EPAPER-R02";
        private const string UsbPrefix = @"USB\VID_0483&PID_5740\";
        public string Serial { get; private set; }
        public string Version { get; private set; }
        public byte PageProtocol { get; private set; }
        public bool SupportsReaderControl { get; private set; }
        public bool SupportsBookWeight { get; private set; }
        public bool SupportsBookFlow { get; private set; }
        public bool SupportsBookSize { get; private set; }
        public bool SupportsFileBooks { get; private set; }
        public bool SupportsBooks { get; private set; }
        public bool SupportsShelf { get; private set; }
        public bool SupportsAdventure { get; private set; }
        public bool SupportsInkPost { get; private set; }
        public bool SupportsStartupPage { get; private set; }

        public static R02DeviceInfo Parse(byte[] payload)
        {
            if (payload == null || payload.Length < 36 ||
                Encoding.ASCII.GetString(payload, 8, 16).TrimEnd('\0', ' ') != Model)
                return null;
            string serial = Encoding.ASCII.GetString(payload, 24, 12);
            if (!UsbFirmwareUpdater.ValidR02Serial(serial)) return null;
            return new R02DeviceInfo {
                Serial = serial.ToUpperInvariant(),
                Version = payload[0] + "." + payload[1],
                PageProtocol = payload[5],
                SupportsReaderControl = payload.Length >= 37 && (payload[36] & 4) != 0,
                SupportsBookWeight = payload.Length>=37 && (payload[36]&128)!=0 && (payload[0]>0 || payload[1]>=22),
                SupportsBookFlow = payload.Length>=37 && (payload[36]&128)!=0 && (payload[0]>0 || payload[1]>=21),
                SupportsBookSize = payload.Length >= 37 && (payload[36] & 128) != 0,
                SupportsFileBooks = payload.Length >= 37 && (payload[36] & 64) != 0,
                SupportsBooks = payload.Length >= 37 && (payload[36] & 32) != 0,
                SupportsShelf = payload.Length >= 37 && (payload[36] & 16) != 0,
                SupportsAdventure = payload.Length >= 37 && (payload[36] & 8) != 0,
                SupportsInkPost = payload.Length >= 37 && (payload[36] & 2) != 0,
                SupportsStartupPage = payload.Length >= 37 && (payload[36] & 1) != 0
            };
        }

        public static string FindWindowsPort(string serial)
        {
            if (!UsbFirmwareUpdater.ValidR02Serial(serial)) return null;
            return FindPortOrSerial(serial, null);
        }

        internal static string FindWindowsSerial(string port)
        {
            return FindPortOrSerial(null, port);
        }

        private static string FindPortOrSerial(string serial, string portName)
        {
            using (var query = new ManagementObjectSearcher("SELECT DeviceID, PNPDeviceID FROM Win32_SerialPort"))
            using (var ports = query.Get())
                foreach (ManagementObject port in ports)
                    using (port)
                    {
                        string instance = port["PNPDeviceID"] as string;
                        string name = port["DeviceID"] as string;
                        if (instance == null || !instance.StartsWith(UsbPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                        string identifier = instance.Substring(UsbPrefix.Length);
                        if (!UsbFirmwareUpdater.ValidR02Serial(identifier)) continue;
                        if (serial != null && string.Equals(serial, identifier, StringComparison.OrdinalIgnoreCase)) return name;
                        if (portName != null && string.Equals(portName, name, StringComparison.OrdinalIgnoreCase))
                            return identifier.ToUpperInvariant();
                    }
            return null;
        }
    }
}
