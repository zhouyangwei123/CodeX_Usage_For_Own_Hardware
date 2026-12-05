using System;
using System.IO;
using CodexToolsHost.Updates;

internal static class UsbRecoveryTests
{
    private const string Serial = "A1B2C3D4E5F6";

    private sealed class Device
    {
        public string Listing = "Device Index : USB3\nSerial number : " + Serial;
        public int Capacity = 256;
        public int WrpStart = 127;
        public int WrpEnd;
        public int PcropStart = 32767;
        public int PcropEnd;
        public int Writes;
        public bool CorruptReadback;
        public byte[] Boot;
        public byte[] App;

        public string Run(string[] args, int timeout)
        {
            if (args[0] == "-l") return Listing;
            if (args[1] != "port=USB3" || args[2] != "sn=" + Serial)
                throw new Exception("USB writes must be bound to the intended target");
            if (args[3] == "-w") { Writes++; return ""; }
            if (args[3] == "-s") return "";
            byte[] result;
            switch (args[4])
            {
                case "0x1FFF75E0": result = BitConverter.GetBytes((ushort)Capacity); break;
                case "0x1FFF7800":
                    result = new byte[44];
                    BitConverter.GetBytes(0xFFEFF8AAu).CopyTo(result, 0);
                    BitConverter.GetBytes(PcropStart).CopyTo(result, 8);
                    BitConverter.GetBytes(PcropEnd).CopyTo(result, 16);
                    BitConverter.GetBytes(3 << 16).CopyTo(result, 24);
                    BitConverter.GetBytes(WrpStart | (WrpEnd << 16)).CopyTo(result, 32);
                    break;
                case "0x08000000": result = new byte[8192]; Boot.CopyTo(result, 0); break;
                case "0x08002000":
                    result = new byte[int.Parse(args[5])];
                    if (Writes > 0)
                    {
                        App.CopyTo(result, 0);
                        if (CorruptReadback) result[30] ^= 1;
                    }
                    break;
                default: throw new Exception("Unexpected read");
            }
            File.WriteAllBytes(args[6], result);
            return "";
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    private static bool Rejected(Action update)
    {
        try { update(); return false; }
        catch (IOException) { return true; }
        catch (InvalidDataException) { return true; }
    }

    public static int Main(string[] args)
    {
        var app = File.ReadAllBytes(Path.Combine(args[0], "Application-R02.bin"));
        var boot = File.ReadAllBytes(Path.Combine(args[0], "Bootloader-R02.bin"));
        Func<Device, string, Func<string, string, bool>, string> update = (device, serial, confirm) =>
           new UsbFirmwareUpdater(device.Run, _ => {})
               .UpdateR02(app, args[1], serial, null, confirm, _ => {});
        Func<Device> sample = () => new Device { Boot = boot, App = app };
        Func<string, string, bool> confirms = (id, version) =>
            id == Serial && version == FirmwareImage.Version(app);

        var current = sample();
        current.Listing = "Device Index : USB1\nSerial number : 313131313131\n" + current.Listing;
        Require(Directory.Exists(update(current, Serial, confirms)) && current.Writes == 1, "Target bound across multiple DFU entries with a verified restart");
        var wrong = sample();
        wrong.Listing = wrong.Listing.Replace(Serial, "000000000001");
        Require(Rejected(() => update(wrong, Serial, confirms)) && wrong.Writes == 0, "Rejected CDC-to-DFU target substitution");
        var duplicate = sample();
        duplicate.Listing += "\nDevice Index : USB4\nSerial number : " + Serial;
        Require(Rejected(() => update(duplicate, Serial, confirms)) && duplicate.Writes == 0, "Rejected ambiguous target");
        var capacity = sample();
        capacity.Capacity = 128;
        Require(Rejected(() => update(capacity, Serial, confirms)) && capacity.Writes == 0, "Rejected wrong physical capacity");
        var writeProtected = sample();
        writeProtected.WrpStart = 8;
        writeProtected.WrpEnd = 10;
        Require(Rejected(() => update(writeProtected, Serial, confirms)) && writeProtected.Writes == 0, "Rejected WRP1B in application");
        var readProtected = sample();
        readProtected.PcropStart = readProtected.PcropEnd = 0x400;
        Require(Rejected(() => update(readProtected, Serial, confirms)) && readProtected.Writes == 0, "Rejected PCROP1 in application");
        var damaged = sample();
        damaged.CorruptReadback = true;
        Require(Rejected(() => update(damaged, Serial, confirms)) && damaged.Writes == 1, "Rejected readback mismatch");
        var offline = sample();
        Require(Rejected(() => update(offline, Serial, (id, version) => false)) && offline.Writes == 1, "Reported missing post-update CDC handshaking");
        return 0;
    }
}
