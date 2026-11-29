using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace CodexToolsHost.Updates
{
    public sealed class UsbFirmwareUpdater
    {
        private readonly Func<string[],int,string> _run;
        private readonly Action<int> _delay;
        public UsbFirmwareUpdater(Func<string[],int,string> run, Action<int> delay)
        { _run=run; _delay=delay; }

        internal static string[] UsbConnection(string output)
        {
            string[] ports=Regex.Matches(output ?? "",@"\bUSB\d+\b",RegexOptions.IgnoreCase)
                .Cast<Match>().Select(m=>m.Value.ToUpperInvariant()).Distinct().ToArray();
            if(ports.Length>1) throw new IOException("检测到多个DFU设备，请只连接要更新的这一台。");
            if(ports.Length==0)return null;
            Match serial=Regex.Match(output,@"Serial number\s*:\s*([A-Za-z0-9]+)",RegexOptions.IgnoreCase);
            if(!serial.Success)throw new IOException("DFU设备未提供可识别的序列号，停止升级。");
            return new[]{"-c","port="+ports[0],"sn="+serial.Groups[1].Value};
        }

        public static string DetectDfuSerial(string output)
        {
            string[] connection=UsbConnection(output);
            if(connection==null)throw new IOException("未发现DFU设备，请按住KEY1上电并检查驱动。");
            return connection[2].Substring(3);
        }

        internal static bool ValidR02Serial(string serial)
        {
            return Regex.IsMatch(serial ?? "", @"\A[0-9A-Fa-f]{12}\z");
        }

        internal static KeyValuePair<string, string>[] R02Devices(string output)
        {
            var devices = new List<KeyValuePair<string, string>>();
            foreach (string block in Regex.Split(output ?? "", @"(?im)^[ \t]*Device Index[ \t]*:[ \t]*").Skip(1))
            {
                var port = Regex.Match(block, @"\A(USB[0-9]+)[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                var serial = Regex.Match(block, @"(?im)^[ \t]*Serial number[ \t]*:[ \t]*([0-9a-f]{12})[ \t]*\r?$");
                if (port.Success && serial.Success)
                    devices.Add(new KeyValuePair<string, string>(port.Groups[1].Value.ToUpperInvariant(),
                        serial.Groups[1].Value.ToUpperInvariant()));
            }
            return devices.ToArray();
        }

        private static string[] R02Connection(string output, string serial)
        {
            var devices = R02Devices(output);
            var matches = devices.Where(device => device.Value == serial).ToArray();
            if (matches.Length == 0) return null;
            if (matches.Length != 1 || devices.Count(device => device.Key == matches[0].Key) != 1)
                throw new IOException("DFU 序列号或端口重复，已停止升级。");
            return new[] { "-c", "port=" + matches[0].Key, "sn=" + serial };
        }

        public string Update(byte[] image, string backupRoot, string expectedSerial,
                             Action enterDfu, Action<string> progress)
        {
            if (!Regex.IsMatch(expectedSerial ?? "", @"\A[A-Za-z0-9]+\z"))
                throw new IOException("必须先确认待升级设备的USB序列号。");
            return UpdateCore(image, backupRoot, enterDfu, progress, false, expectedSerial, null);
        }

        public string UpdateR02(byte[] image, string backupRoot, string expectedSerial,
            Action enterDfu, Func<string, string, bool> confirmApplication, Action<string> progress)
        {
            if (!ValidR02Serial(expectedSerial))
                throw new InvalidDataException("请选择待升级的 R0.2 序列号。");
            if (confirmApplication == null) throw new ArgumentNullException("confirmApplication");
            return UpdateCore(image, backupRoot, enterDfu, progress, true, expectedSerial.ToUpperInvariant(), confirmApplication);
        }

        private string UpdateCore(byte[] image, string backupRoot, Action enterDfu, Action<string> progress,
            bool r02, string expectedSerial, Func<string, string, bool> confirmApplication)
        {
            /* Validation precedes any device command or reset. Freeze caller bytes. */
            image = image == null ? null : (byte[])image.Clone();
            uint target = r02 ? FirmwareImage.R02Target : FirmwareImage.Target;
            FirmwareImage.Validate(image,false,true,target);
            string directory=Path.Combine(backupRoot,DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
            Directory.CreateDirectory(directory);
            string staged=Path.Combine(directory,"new-application.bin");
            File.WriteAllBytes(staged,image);
            progress("正在进入USB升级模式…");
            if(enterDfu!=null) enterDfu();
            string[] connection=null;
            for(int attempt=0;attempt<20;attempt++)
            {
                string listing = _run(new[]{"-l","usb"},10000);
                connection = r02 ? R02Connection(listing, expectedSerial) : UsbConnection(listing);
                if(connection!=null)
                {
                    if(!r02 && !string.Equals(connection[2],"sn="+expectedSerial,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("DFU设备与升级前确认的板卡不一致，已停止，未读取或改写该设备。");
                    break;
                }
                _delay(500);
            }
            if(connection==null)throw new IOException(r02
                ? "未找到序列号 " + expectedSerial + " 的 DFU 设备。请检查 USB 连接或按住侧键上电。"
                : "未发现DFU设备。请检查DFU驱动，或按住KEY1插入USB后重试。");
            Func<string[],int,string> command=delegate(string[] args,int timeout) {
                return _run(connection.Concat(args).ToArray(),timeout);
            };
            if (r02)
            {
                string capacityFile = Path.Combine(directory, "flash-capacity.bin");
                command(new[] { "-u", "0x1FFF75E0", "2", capacityFile }, 15000);
                byte[] capacity = File.ReadAllBytes(capacityFile);
                if (capacity.Length != 2 || BitConverter.ToUInt16(capacity, 0) != 256)
                    throw new InvalidDataException("R0.2 需要 256 KiB 的 STM32G474。");
            }
            string bootFile=Path.Combine(directory,"installed-boot.bin");
            command(new[]{"-u","0x08000000","8192",bootFile},15000);
            FirmwareImage.Validate(File.ReadAllBytes(bootFile),true,false,target);
            string optionsFile=Path.Combine(directory,"option-bytes.bin");
            command(new[]{"-u","0x1FFF7800","44",optionsFile},15000);
            byte[] options = File.ReadAllBytes(optionsFile);
            if (r02) FirmwareImage.ValidateR02Options(options);
            else FirmwareImage.ProtectedEndPage(options);

            progress("正在备份原应用…");
            string backup=Path.Combine(directory,"previous-application.bin");
            command(new[]{"-u","0x08002000","57344",backup},30000);
            if(new FileInfo(backup).Length!=FirmwareImage.AppCapacity)
                throw new IOException("原应用备份不完整，已停止升级。");

            progress("正在写入并校验固件 "+FirmwareImage.Version(image)+"…");
            command(new[]{"-w",staged,"0x08002000","-v"},120000);
            string readback=Path.Combine(directory,"readback.bin");
            command(new[]{"-u","0x08002000",image.Length.ToString(),readback},30000);
            if(!File.ReadAllBytes(readback).SequenceEqual(image))
                throw new IOException("固件回读校验不一致。请保留 USB 连接并重新升级。");
            progress("回读校验通过，正在重启…");
            Exception restartError = null;
            try { command(new[]{"-s","0x08000000"},15000); }
            catch(Exception ex) {
                if (!r02)
                    throw new IOException("固件已写入且回读校验通过，但自动重启未确认，请重新上电。备份："+directory,ex);
                restartError = ex;
            }
            if (r02 && !confirmApplication(expectedSerial, FirmwareImage.Version(image)))
                throw new IOException("应用已通过回读校验，重新枚举的串口尚未报告预期版本。请重新上电。备份：" + directory,
                    restartError);
            return directory;
        }
    }
}
