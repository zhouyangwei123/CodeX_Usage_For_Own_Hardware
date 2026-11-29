using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CodexToolsHost.Core;
using CodexToolsHost.Updates;

namespace CodexToolsHost.UI
{
    public sealed class FirmwareUpdatePanel : UserControl
    {
        private readonly BridgeService _bridge;
        private readonly Form _owner;
        private readonly TextBox _firmware = new TextBox { Dock=DockStyle.Fill, ReadOnly=true };
        private readonly TextBox _programmer = new TextBox { Dock=DockStyle.Fill, ReadOnly=true };
        private readonly TextBox _target = new TextBox { Dock=DockStyle.Fill, ReadOnly=true };
        private readonly Label _status = new Label { Dock=DockStyle.Fill, AutoSize=true };
        private readonly Button _update = new Button { Text="开始 USB 升级", AutoSize=true };
        private readonly ComboBox _dfuSerials = new ComboBox { Dock=DockStyle.Fill, DropDownStyle=ComboBoxStyle.DropDownList };
        private readonly ToolTip _paths = new ToolTip();
        private bool _busy;
        internal bool IsBusy { get { return _busy; } }
        public FirmwareUpdatePanel(BridgeService bridge, Form owner)
        {
            _bridge=bridge; _owner=owner; Dock=DockStyle.Fill; Padding=new Padding(18, 14, 18, 12);
            AutoScroll=true;
            var layout=new TableLayoutPanel { Dock=DockStyle.Top, AutoSize=true, ColumnCount=2 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            int row = 0;
            if (bridge.UsesPaper)
            {
                Label heading = PaperUiStyle.Heading("USB 固件升级");
                layout.Controls.Add(heading, 0, row++);
                layout.SetColumnSpan(heading, 2);
            }
            var intro=new Label { AutoSize=true, Margin=new Padding(3,3,3,16),
                Text=bridge.UsesPaper
                    ? "USB 升级会核对设备序列号、备份应用并回读校验。\n"+
                      "需要恢复时，按住 R0.2 右侧键插入 USB，松开后扫描 DFU。"
                    : "首次使用需用 ST-Link 安装完整镜像。之后可在此通过 USB 更新应用固件。\n"+
                      "设备无法正常连接时，按住 KEY1（PC3）上电进入恢复模式，再执行升级。"+
                      "更新前会备份原应用，写入后回读校验。"};
            layout.Controls.Add(intro,0,row++); layout.SetColumnSpan(intro,2);
            layout.Controls.Add(new Label { Text="应用固件（Application-*.bin）", AutoSize=true },0,row++);
            layout.Controls.Add(_firmware,0,row);
            var selectFirmware=new Button { Text="选择固件", Dock=DockStyle.Fill };
            PaperUiStyle.FitAction(selectFirmware);
            selectFirmware.Click+=delegate { Choose(_firmware,"应用固件|Application-*.bin|BIN文件|*.bin"); };
            layout.Controls.Add(selectFirmware,1,row++);
            layout.Controls.Add(new Label { Text="STM32CubeProgrammer 命令行工具",AutoSize=true,Margin=new Padding(3,14,3,3) },0,row++);
            layout.Controls.Add(_programmer,0,row);
            var selectTool=new Button { Text="选择工具",Dock=DockStyle.Fill };
            PaperUiStyle.FitAction(selectTool);
            selectTool.Click+=delegate { Choose(_programmer,"STM32_Programmer_CLI.exe|STM32_Programmer_CLI.exe"); };
            layout.Controls.Add(selectTool,1,row++);
            foreach (TextBox path in new[] { _firmware, _programmer })
            {
                path.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                path.TextChanged += delegate { _paths.SetToolTip(path, path.Text); };
            }
            if (bridge.UsesPaper)
            {
                layout.Controls.Add(new Label { Text="断电恢复时选择 DFU 序列号",AutoSize=true,
                    Margin=new Padding(3,14,3,3) },0,row++);
                layout.Controls.Add(_dfuSerials,0,row);
                _dfuSerials.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                var detect = new Button { Text="扫描 DFU", Dock=DockStyle.Fill };
                PaperUiStyle.FitAction(detect);
                detect.Click += async delegate { await DetectDfu(detect); };
                layout.Controls.Add(detect,1,row++);
            }
            else
            {
                layout.Controls.Add(new Label { Text="目标设备序列号（升级前确认）", AutoSize=true, Margin=new Padding(3,14,3,3) },0,row++);
                layout.Controls.Add(_target,0,row);
                var detect=new Button { Text="识别设备",Dock=DockStyle.Fill };
                PaperUiStyle.FitAction(detect);
                detect.Click+=delegate {
                    if(_busy)return;
                    try {
                        _target.Text=_bridge.IsDeviceConnected ? _bridge.FirmwareUpdateSerial :
                            UsbFirmwareUpdater.DetectDfuSerial(new CubeProgrammer(_programmer.Text).Run(new[]{"-l","usb"},10000));
                        ShowProgress("目标已识别："+_target.Text+"。升级只操作此设备。");
                    } catch(Exception ex){_target.Clear();ShowProgress(ex.Message);}
                };
                layout.Controls.Add(detect,1,row++);
            }
            _update.Margin=new Padding(3,20,3,12);
            PaperUiStyle.FitAction(_update);
            _update.Click+=StartUpdate;
            layout.Controls.Add(_update,0,row++);
            _status.Text="请选择固件和烧录工具。升级期间保持 USB 连接。";
            layout.Controls.Add(_status,0,row); layout.SetColumnSpan(_status,2);
            Controls.Add(layout);
            PaperUiStyle.WrapLabel(intro, layout);
            PaperUiStyle.WrapLabel(_status, layout);
            _owner.FormClosing+=PreventClose;
        }
        private void Choose(TextBox target,string filter)
        {
            if(_busy)return;
            using(var dialog=new OpenFileDialog { Filter=filter,CheckFileExists=true })
                if(dialog.ShowDialog(this)==DialogResult.OK)target.Text=dialog.FileName;
        }
        private void PreventClose(object sender,FormClosingEventArgs e)
        { if(_busy)e.Cancel=true; }

        private async Task DetectDfu(Button button)
        {
            if (_busy) return;
            button.Enabled = false;
            try
            {
                var programmer = new CubeProgrammer(_programmer.Text);
                var ids = await Task.Run(() => UsbFirmwareUpdater.R02Devices(programmer.Run(new[] {"-l", "usb"}, 10000))
                    .Select(device => device.Value).Distinct().ToArray());
                if (IsDisposed) return;
                _dfuSerials.Items.Clear();
                _dfuSerials.Items.AddRange(ids);
                if (ids.Length == 1) _dfuSerials.SelectedIndex = 0;
                ShowProgress(ids.Length == 0 ? "未发现 DFU 设备。" : "请选择要恢复的设备序列号。");
            }
            catch (Exception ex) { ShowProgress(ex.Message); }
            finally { if (!IsDisposed) button.Enabled = true; }
        }
        private void ShowProgress(string text)
        {
            if(IsDisposed)return;
            if(InvokeRequired) { BeginInvoke(new Action<string>(ShowProgress),text); return; }
            _status.Text=text;
        }
        private async void StartUpdate(object sender,EventArgs e)
        {
            if(_busy)return;
            try
            {
                byte[] image=File.ReadAllBytes(_firmware.Text);
                bool r02 = _bridge.UsesPaper;
                FirmwareImage.Validate(image,false,true,r02 ? FirmwareImage.R02Target : FirmwareImage.Target);
                var programmer=new CubeProgrammer(_programmer.Text);
                bool connected=_bridge.IsDeviceConnected;
                string serial = null;
                if (r02)
                {
                    var info = _bridge.PaperIdentity;
                    serial = connected ? info == null ? null : info.Serial : _dfuSerials.SelectedItem as string;
                    if (!UsbFirmwareUpdater.ValidR02Serial(serial))
                        throw new IOException("请连接 R0.2，或在 DFU 列表中选择设备序列号。");
                }
                else if(connected && !_bridge.SupportsUsbUpdate)
                    throw new InvalidOperationException("当前固件没有USB升级入口，请先用ST-Link安装首次完整镜像。");
                string target=r02 ? serial : (connected ? _bridge.FirmwareUpdateSerial : _target.Text);
                if(string.IsNullOrEmpty(target))throw new InvalidOperationException("请先点击“识别设备”，确认恢复模式中的目标板卡。");
                _target.Text=target;
                if(MessageBox.Show(this,"将升级至固件 "+FirmwareImage.Version(image)+
                    "。目标设备："+target+"。请保持USB供电。是否开始？",
                    "USB 固件升级",MessageBoxButtons.OKCancel,MessageBoxIcon.None)!=DialogResult.OK)return;
                if(!_bridge.TryBeginFirmwareUpdate())throw new InvalidOperationException("已有固件升级正在进行。");
                _busy=true; _update.Enabled=false;
                string backupRoot=Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),r02 ? "CodexToolsHost-R02" : "CodexToolsHost","firmware-backups");
                string backup=await Task.Run(delegate {
                    var updater=new UsbFirmwareUpdater(programmer.Run,Thread.Sleep);
                    if (r02)
                        return updater.UpdateR02(image, backupRoot, serial,
                            () => _bridge.EnterR02FirmwareUpdate(serial, connected),
                            _bridge.ConfirmR02Firmware, ShowProgress);
                    return updater.Update(image,backupRoot,target,delegate {
                        if(connected)_bridge.EnterFirmwareUpdate(target);
                        else _bridge.PauseDeviceForUpdate();
                    },ShowProgress);
                });
                ShowProgress((r02 ? "升级完成，设备已报告新版本。备份 " :
                    "写入及回读校验完成，已请求设备重启。备份：") + backup);
            }
            catch(Exception ex) { ShowProgress(ex.Message); }
            finally {
                try
                {
                    if (_busy)
                    {
                        if (_bridge.UsesPaper) _bridge.FinishR02FirmwareUpdate();
                        else _bridge.ResumeDeviceAfterUpdate();
                    }
                }
                finally
                {
                    if (_busy) _bridge.EndFirmwareUpdate();
                    _busy=false; _update.Enabled=true;
                }
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _owner.FormClosing -= PreventClose;
                _paths.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
