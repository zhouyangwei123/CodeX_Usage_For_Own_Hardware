using System;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;
using CodexToolsHost.Core;
using CodexToolsHost.Model;
using CodexToolsHost.Paper;
using CodexToolsHost.Quota;
using CodexToolsHost.Usage;
using CodexToolsHost.Updates;

namespace CodexToolsHost.UI
{
    public sealed partial class TrayApp : ApplicationContext
    {
        private readonly AppConfig _config;
        private readonly BridgeService _bridge;
        private readonly LocalUsageService _usage;
        private readonly ReleaseUpdateService _updates;
        private readonly PaperSync _paper;
        private readonly AntigravityQuotaService _antigravity;
        private readonly NotifyIcon _icon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _statusItem;
        private SettingsForm _settingsForm;
        private QuotaHudForm _quotaHud;
        private ToolStripMenuItem _quotaHudItem;
        private ToolStripMenuItem _quotaHudSizeItem;
        private ToolStripMenuItem _paperHudSizeItem;
        private ToolStripMenuItem _quotaHudOpacityItem;
        private ToolStripMenuItem _quotaHudTopMostItem;
        private ToolStripMenuItem _quotaHudStyleItem;
        private ToolStripMenuItem _quotaHudChartItem;
        private ToolStripMenuItem _updateItem;
        private string _lastBalloonText;
        private DateTime _lastBalloonAt;
        private bool _exiting;
        private bool _bridgeDisposed;
        private bool _servicesDisposed;

        public TrayApp(AppConfig config, BridgeService bridge)
        {
            _config = config;
            _bridge = bridge;
            string codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (string.IsNullOrWhiteSpace(codexHome))
                codexHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            _usage = new LocalUsageService(codexHome) { ExcludeCachedInput = config.ExcludeCachedInput };
            _bridge.UsageSource = _usage;
            if (_bridge.UsesPaper)
            {
                _antigravity = new AntigravityQuotaService();
                _paper = new PaperSync(_bridge, _usage, Path.GetDirectoryName(config.ConfigPath), config, _antigravity);
                _paper.StartBookWatch();
                if(config.BooxEnabled)_paper.ConfigureBoox(true);
            }
            _updates = new ReleaseUpdateService(typeof(TrayApp).Assembly.GetName().Version,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    _bridge.UsesPaper ? "CodexToolsHost-R02" : "CodexToolsHost", "cache"), _bridge.UsesPaper);
            _icon = new NotifyIcon
            {
                Icon = HostApplicationIcon.Shared,
                Text = _bridge.UsesPaper ? "CodeX Tools R0.2" : "CodeX Tools",
                Visible = true
            };

            var menu = new ContextMenuStrip();
            _menu = menu;
            _statusItem = new ToolStripMenuItem(_bridge.UsesPaper ? PaperMenuStatus() : _bridge.BuildSummaryText()) { Enabled = false };
            ToolStripMenuItem migrationItem = !_bridge.UsesPaper && _config.RemovedSwitchBindingMigrated
                ? new ToolStripMenuItem("旧版账号切换绑定已停用；请在按键与旋钮中检查")
                    { Enabled = false }
                : null;
            var settingsItem = new ToolStripMenuItem("打开设置…");
            _updateItem = new ToolStripMenuItem("软件更新…");
            var refreshItem = new ToolStripMenuItem("刷新额度");
            _quotaHudItem = new ToolStripMenuItem(_bridge.UsesPaper ? "显示桌面浮窗" : "显示额度与 API 余额");
            _quotaHudSizeItem = new ToolStripMenuItem(_bridge.UsesPaper ? "浮窗尺寸" : "血条尺寸");
            foreach (int percent in new[] { 40, 50, 60, 65, 70, 75, 80, 90, 100, 110, 125 })
                AddSizeOption(_quotaHudSizeItem, percent + "%", percent, value => _config.QuotaHudScalePercent = value);
            if (_bridge.UsesPaper)
            {
                _paperHudSizeItem = new ToolStripMenuItem("浮窗尺寸");
                foreach (int pixels in new[] { 200, 220, 240, 260, 280, 300, 350, 400 })
                    AddSizeOption(_paperHudSizeItem, pixels + " px", pixels, value => _config.PaperHudSizePixels = value);
            }
            _quotaHudOpacityItem = new ToolStripMenuItem(_bridge.UsesPaper ? "浮窗透明度" : "血条透明度");
            AddOpacityOption(_quotaHudOpacityItem, "35%", 0.35d);
            AddOpacityOption(_quotaHudOpacityItem, "50%", 0.50d);
            AddOpacityOption(_quotaHudOpacityItem, "70%", 0.70d);
            AddOpacityOption(_quotaHudOpacityItem, "90%", 0.90d);
            AddOpacityOption(_quotaHudOpacityItem, "100%", 1.0d);
            _quotaHudTopMostItem = new ToolStripMenuItem("始终置顶");
            _quotaHudStyleItem = new ToolStripMenuItem("浮窗外观");
            _quotaHudChartItem = new ToolStripMenuItem("显示 Token 曲线");
            AddStyleOption(_quotaHudStyleItem, "柔光玻璃", "glass");
            AddStyleOption(_quotaHudStyleItem, "极简清晰", "minimal");
            AddStyleOption(_quotaHudStyleItem, "经典双色", "classic");
            AddStyleOption(_quotaHudStyleItem, _bridge.UsesPaper ? "像素风" : "像素 OLED", "pixel");
            if (_bridge.UsesPaper) AddStyleOption(_quotaHudStyleItem, "同步墨水屏", "paper");
            var usageSource = new ToolStripMenuItem("用量来源");
            foreach (string scope in new[] { "account", "local" })
            {
                var option = new ToolStripMenuItem(scope == "account" ? "整个账号 · 按日汇总" : "本机全部会话 · 输出速率与用量") { Tag = scope };
                option.Click += delegate { _bridge.SetUsageScope((string)option.Tag); SaveConfigQuietly(); SyncSettingsHud(); };
                usageSource.DropDownItems.Add(option);
            }
            menu.Opening += delegate {
                foreach (ToolStripMenuItem option in usageSource.DropDownItems)
                    option.Checked = (string)option.Tag == AppConfig.NormalizeUsageScope(_config.UsageDisplayScope);
            };
            var exitItem = new ToolStripMenuItem("退出");

            if (_bridge.UsesPaper)
            {
                var hudOptions = new ToolStripMenuItem("浮窗设置");
                hudOptions.DropDownItems.AddRange(new ToolStripItem[] {
                    _quotaHudStyleItem, _quotaHudSizeItem, _paperHudSizeItem, _quotaHudOpacityItem,
                    _quotaHudTopMostItem, _quotaHudChartItem });
                var gameUsage = new ToolStripMenuItem("阅读时浮窗显示用量") {
                    Checked = _config.PaperGameUsage, CheckOnClick = true };
                gameUsage.CheckedChanged += delegate {
                    _config.PaperGameUsage = gameUsage.Checked;
                    SaveConfigQuietly(); SyncSettingsHud();
                };
                hudOptions.DropDownItems.Add(gameUsage);
                var boox=new ToolStripMenuItem("BOOX 翻页");
                var booxStatus=new ToolStripMenuItem { Enabled=false };
                var enable=new ToolStripMenuItem("监控时用 A/B 控制小白马") {CheckOnClick=true,Checked=_config.BooxEnabled};
                var arrows=new ToolStripMenuItem("改用左右方向键") {CheckOnClick=true,Checked=_config.BooxArrows};
                var retry=new ToolStripMenuItem("重新启动蓝牙键盘");
                enable.CheckedChanged+=delegate{
                    _config.BooxEnabled=enable.Checked;
                    _paper.ConfigureBoox(enable.Checked);SaveConfigQuietly();
                };
                arrows.CheckedChanged+=delegate{_config.BooxArrows=arrows.Checked;SaveConfigQuietly();};
                retry.Click+=delegate{if(enable.Checked)_paper.ConfigureBoox(true);};
                boox.DropDownItems.AddRange(new ToolStripItem[]{booxStatus,new ToolStripSeparator(),enable,arrows,retry});
                boox.DropDownOpening+=delegate{
                    booxStatus.Text="BOOX P6+ · "+_paper.BooxStatus;
                    arrows.Enabled=retry.Enabled=enable.Checked;
                };
                var reader = new ToolStripMenuItem("启动 TF 读卡器");
                var books=new ToolStripMenuItem("电子书…");
                books.Click+=delegate{OpenBooks();};
                menu.Opening += delegate { reader.Enabled=_paper.CanOpenReader && !_paper.BookWriting; };
                reader.Click += async delegate {
                    reader.Enabled=false;
                    try { await _paper.OpenReaderAsync(); }
                    catch(Exception ex) { if(!_exiting)MessageBox.Show(ex.Message,"TF 读卡器",MessageBoxButtons.OK,MessageBoxIcon.None); }
                };
                menu.Items.AddRange(new ToolStripItem[] {
                    _statusItem, new ToolStripSeparator(), settingsItem, refreshItem, _quotaHudItem,
                    hudOptions, usageSource, books, boox, reader, new ToolStripSeparator(), _updateItem, exitItem });
                if (!SystemInformation.HighContrast) PaperUiStyle.StyleMenu(menu);
            }
            else
            {
                var oledItem = new ToolStripMenuItem("循环 OLED 页面", null, delegate { _bridge.CycleOledPage(); });
                var oledAutoItem = new ToolStripMenuItem("开启 OLED 自动轮播", null, delegate { _bridge.SetOledPage(2); });
                var rgbItem = new ToolStripMenuItem("RGB 模式");
                rgbItem.DropDownItems.AddRange(new ToolStripItem[] {
                    new ToolStripMenuItem("状态色", null, delegate { _bridge.SetRgbMode("status"); }),
                    new ToolStripMenuItem("常亮", null, delegate { _bridge.SetRgbMode("solid"); }),
                    new ToolStripMenuItem("呼吸", null, delegate { _bridge.SetRgbMode("breath"); }),
                    new ToolStripMenuItem("彩虹", null, delegate { _bridge.SetRgbMode("rainbow"); }),
                    new ToolStripMenuItem("波动", null, delegate { _bridge.SetRgbMode("wave"); }),
                    new ToolStripMenuItem("闪烁", null, delegate { _bridge.SetRgbMode("blink"); }),
                    new ToolStripMenuItem("关闭", null, delegate { _bridge.SetRgbMode("off"); }) });
                menu.Items.AddRange(new ToolStripItem[] {
                    _statusItem, new ToolStripSeparator(), settingsItem, _updateItem, refreshItem, _quotaHudItem,
                    _quotaHudStyleItem, _quotaHudChartItem, usageSource, _quotaHudSizeItem, _quotaHudOpacityItem,
                    _quotaHudTopMostItem, oledItem, oledAutoItem, rgbItem, new ToolStripSeparator(), exitItem });
            }
            if (migrationItem != null) menu.Items.Insert(1, migrationItem);
            _icon.ContextMenuStrip = menu;
            if (_paper != null)
            {
                SystemEvents.SessionSwitch += OnSessionSwitch;
                SystemEvents.SessionEnding += OnSessionEnding;
            }

            menu.Opening += delegate { UpdateHudMenuChecks(); };
            _icon.DoubleClick += delegate { SafeInvoke(OpenSettings); };

            settingsItem.Click += delegate { OpenSettings(); };
            _updateItem.Click += delegate { OpenSettings(); _settingsForm.ShowUpdates(); };
            refreshItem.Click += async delegate
            {
                if (_paper == null || !_paper.IsReady)
                {
                    _bridge.RefreshQuota();
                    if (_antigravity != null) await _antigravity.RefreshNowAsync();
                    return;
                }
                try { await _paper.RefreshAsync(); }
                catch (IOException ex) { ShowPaperMenuNotice(ex.Message); }
                catch (Exception) { ShowPaperMenuNotice("墨水屏同步失败"); }
            };
            _quotaHudItem.Click += delegate { ToggleQuotaHud(); };
            _quotaHudChartItem.Click += delegate { if (_quotaHud != null) _quotaHud.ToggleChart(); };
            _quotaHudTopMostItem.Click += delegate
            {
                _config.QuotaHudTopMost = !_config.QuotaHudTopMost;
                if (_quotaHud != null) _quotaHud.ApplyDisplaySettings();
                SyncSettingsHud();
                SaveConfigQuietly();
                UpdateHudMenuChecks();
            };
            exitItem.Click += delegate { ExitApp(); };

            _bridge.StatusChanged += delegate(string text) { SafeInvoke(delegate { UpdateStatus(text); }); };
            if (!_bridge.UsesPaper)
                _bridge.Balloon += delegate(string message) { SafeInvoke(delegate { ShowBalloon(message); }); };
            _bridge.ShowSettingsRequested += delegate { SafeInvoke(OpenSettings); };

            _bridge.Start();
            _quotaHud = new QuotaHudForm(_config, _bridge.Codex, _bridge.DeepSeek,
                delegate { _bridge.RefreshQuota(); }, _bridge, _usage, _paper, _antigravity);
            _quotaHud.ChartExpansionChanged += delegate { UpdateHudMenuChecks(); SyncSettingsHud(); };
            _quotaHud.PaperStartupOrReceiptRequested += OpenPaperStartupOrReceiptEditor;
            _quotaHud.PaperNoteEditRequested += OpenPaperNoteEditor;
            _quotaHud.OpenBooksRequested += OpenBooks;
            if (_config.QuotaHudVisible) _quotaHud.ShowPassive();
            if (_antigravity != null) _antigravity.Start();
            _usage.Start();
            _updates.Changed += OnUpdateChanged;
            _updates.Start(_config.UpdateChecksEnabled);
            UpdateHudMenuChecks();
        }

        private void SafeInvoke(Action action)
        {
            try
            {
                Form host = Program.MainFormHandle;
                if (host == null)
                {
                    action();
                }
                else if (host.InvokeRequired)
                {
                    /* 确保句柄存在后再封送到 UI 线程，避免在串口/定时器线程上创建窗体 */
                    if (!host.IsHandleCreated)
                        host.CreateControl();
                    if (host.IsHandleCreated)
                        host.BeginInvoke(action);
                    else
                        action();
                }
                else
                {
                    action();
                }
            }
            catch (Exception) { }
        }

        private void UpdateStatus(string text)
        {
            _statusItem.Text = _bridge.UsesPaper ? PaperMenuStatus() : text ?? "";
            string tray = text ?? "CodeX Tools";
            if (tray.Length > 62) tray = tray.Substring(0, 62);
            _icon.Text = tray;
        }

        private string PaperMenuStatus()
        {
            if (_bridge.IsFirmwareUpdateInProgress) return "R0.2 · 正在升级";
            if (!_bridge.IsDeviceConnected) return "R0.2 · 未连接";
            var identity = _bridge.PaperIdentity;
            return identity == null ? "R0.2 · 正在识别" : "R0.2 · " + _bridge.DevicePort + " · 固件 " + identity.Version;
        }

        private void ShowPaperMenuNotice(string text)
        {
            UpdateStatus(text);
            _statusItem.Text = text;
        }

        private void ShowBalloon(string message)
        {
            DateTime now = DateTime.Now;
            if (message == _lastBalloonText && (now - _lastBalloonAt).TotalSeconds < 5) return;
            _lastBalloonText = message;
            _lastBalloonAt = now;
            _icon.BalloonTipTitle = "CodeX Tools";
            _icon.BalloonTipText = message;
            _icon.ShowBalloonTip(2500);
        }

        private void OpenBooks(){OpenSettings();_settingsForm.ShowBooks();}

        private void OpenSettings()
        {
            if (_settingsForm == null || _settingsForm.IsDisposed)
            {
                _settingsForm = new SettingsForm(_config, _bridge, _usage, _updates, _paper);
                _settingsForm.HudDisplaySettingsChanged += ApplyHudSettings;
                _settingsForm.FormClosed += delegate { _settingsForm = null; };
            }
            _settingsForm.Show();
            if (_settingsForm.WindowState == FormWindowState.Minimized)
                _settingsForm.WindowState = FormWindowState.Normal;
            _settingsForm.BringToFront();
        }

        internal void OpenPaperSettings()
        {
            OpenSettings();
            _settingsForm.ShowPaperPage();
        }

        private void OpenPaperStartupOrReceiptEditor()
        {
            OpenSettings();
            _settingsForm.Activate();
            _settingsForm.ShowPaperStartupOrReceiptEditor();
        }

        private void OpenPaperNoteEditor()
        {
            OpenSettings();
            _settingsForm.Activate();
            _settingsForm.ShowPaperNoteEditor();
        }

        private void ToggleQuotaHud()
        {
            if (_quotaHud == null) return;
            if (_quotaHud.Visible)
            {
                _quotaHud.HideFromTray();
                _config.QuotaHudVisible = false;
            }
            else
            {
                _quotaHud.ShowFromTray();
                _config.QuotaHudVisible = true;
            }
            UpdateHudMenuChecks();
            SaveConfigQuietly();
            SyncSettingsHud();
        }

        private void UpdateHudMenuChecks()
        {
            if (_quotaHudItem != null)
                _quotaHudItem.Checked = _quotaHud != null && _quotaHud.Visible;
            if (_quotaHudTopMostItem != null)
                _quotaHudTopMostItem.Checked = _config.QuotaHudTopMost;
            if (_quotaHudChartItem != null)
            {
                _quotaHudChartItem.Enabled = _config.QuotaHudStyle != "paper";
                _quotaHudChartItem.Checked = _config.QuotaHudChartExpanded;
            }
            UpdateScaleMenuChecks();
            UpdateOpacityMenuChecks();
            if (_quotaHudStyleItem != null)
                foreach (ToolStripMenuItem option in _quotaHudStyleItem.DropDownItems)
                    option.Checked = (string)option.Tag == AppConfig.NormalizeQuotaHudStyle(_config.QuotaHudStyle);
        }

        private void AddStyleOption(ToolStripMenuItem parent, string label, string style)
        {
            var option = new ToolStripMenuItem(label) { Tag = style };
            option.Click += delegate
            {
                _config.QuotaHudStyle = style;
                if (_quotaHud != null) _quotaHud.ApplyDisplaySettings();
                SyncSettingsHud();
                SaveConfigQuietly(); UpdateHudMenuChecks();
            };
            parent.DropDownItems.Add(option);
        }

        private void ApplyHudSettings()
        {
            if (_quotaHud == null) return;
            _quotaHud.ApplyDisplaySettings();
            if (_config.QuotaHudVisible) _quotaHud.ShowPassive(); else _quotaHud.HideFromTray();
            UpdateHudMenuChecks();
        }

        private void SyncSettingsHud()
        {
            if (_settingsForm != null && !_settingsForm.IsDisposed) _settingsForm.SyncHudSettingsFromConfig();
        }

        private void DisposeServices()
        {
            if (_servicesDisposed) return;
            _servicesDisposed = true;
            if (_settingsForm != null) { _settingsForm.Dispose(); _settingsForm = null; }
            if (_paper != null)
            {
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                SystemEvents.SessionEnding -= OnSessionEnding;
                _paper.Dispose();
            }
            if (_antigravity != null) _antigravity.Dispose();
            _usage.Dispose();
            _updates.Changed -= OnUpdateChanged;
            _updates.Dispose();
        }

        private async void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason != SessionSwitchReason.SessionLock) return;
            try { await _paper.TryEndOfDayAsync(true).ConfigureAwait(false); }
            catch (Exception) { /* A failed background write must not interrupt locking Windows. */ }
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            if (e.Reason != SessionEndReasons.SystemShutdown) return;
            // Windows may terminate the process as soon as the session-ending handler returns.
            // Give an eligible transfer a bounded opportunity to finish and persist its result.
            try { _paper.TryEndOfDayAsync(true).Wait(TimeSpan.FromSeconds(4)); }
            catch (AggregateException) { }
        }

        private void OnUpdateChanged()
        {
            SafeInvoke(delegate
            {
                if (_exiting) return;
                UpdateSnapshot snapshot = _updates.Snapshot;
                _updateItem.Text = snapshot.State == UpdateCheckState.UpdateAvailable
                    ? "发现新版本 " + snapshot.LatestTag + "…" : "软件更新…";
            });
        }

        private void UpdateScaleMenuChecks()
        {
            bool paper = _paperHudSizeItem != null && _config.QuotaHudStyle == "paper";
            _quotaHudSizeItem.Available = !paper;
            if (_paperHudSizeItem != null) _paperHudSizeItem.Available = paper;
            ToolStripMenuItem sizes = paper ? _paperHudSizeItem : _quotaHudSizeItem;
            int chosen = paper ? _config.PaperHudSizePixels : _config.QuotaHudScalePercent;
            foreach (ToolStripMenuItem option in sizes.DropDownItems)
                option.Checked = (int)option.Tag == chosen;
        }

        private void UpdateOpacityMenuChecks()
        {
            if (_quotaHudOpacityItem == null) return;
            foreach (ToolStripItem item in _quotaHudOpacityItem.DropDownItems)
            {
                ToolStripMenuItem option = item as ToolStripMenuItem;
                if (option == null) continue;
                double value = Convert.ToDouble(option.Tag);
                option.Checked = Math.Abs(value - _config.QuotaHudOpacity) < 0.001d;
            }
        }

        private void AddSizeOption(ToolStripMenuItem parent, string text, int size, Action<int> setSize)
        {
            var option = new ToolStripMenuItem(text) { Tag = size };
            option.Click += delegate
            {
                setSize(size);
                if (_quotaHud != null) _quotaHud.ApplyDisplaySettings();
                SyncSettingsHud();
                SaveConfigQuietly();
                UpdateHudMenuChecks();
            };
            parent.DropDownItems.Add(option);
        }

        private void AddOpacityOption(ToolStripMenuItem parent, string text, double opacity)
        {
            ToolStripMenuItem option = new ToolStripMenuItem(text);
            option.Tag = opacity;
            option.Click += delegate
            {
                _config.QuotaHudOpacity = opacity;
                if (_quotaHud != null) _quotaHud.ApplyDisplaySettings();
                SyncSettingsHud();
                SaveConfigQuietly();
                UpdateHudMenuChecks();
            };
            parent.DropDownItems.Add(option);
        }

        private void SaveConfigQuietly()
        {
            try { _config.Save(); }
            catch (Exception) { }
        }

        private void DisposeHudWindows()
        {
            if (_quotaHud != null)
            {
                _quotaHud.BeginShutdown();
                _quotaHud.Close();
                _quotaHud.Dispose();
                _quotaHud = null;
            }
        }

        private void ExitApp()
        {
            if (_exiting) return;
            if (_bridge.IsFirmwareUpdateInProgress)
            {
                _statusItem.Text = "固件升级进行中，请等待完成后退出";
                return;
            }
            _exiting = true;
            _config.QuotaHudVisible = _quotaHud != null && _quotaHud.Visible;
            DisposeHudWindows();
            DisposeServices();
            SaveConfigQuietly();
            _icon.Visible = false;
            _icon.Dispose();
            if (!_bridgeDisposed)
            {
                _bridge.Dispose();
                _bridgeDisposed = true;
            }
            ExitThread();
        }

        protected override void ExitThreadCore()
        {
            if (_bridge.IsFirmwareUpdateInProgress) return;
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (!_exiting)
                {
                    _exiting = true;
                    _config.QuotaHudVisible = _quotaHud != null && _quotaHud.Visible;
                    DisposeHudWindows();
                    SaveConfigQuietly();
                }
                try { _icon.Visible = false; _icon.Dispose(); } catch (Exception) { }
                _menu.Dispose();
                DisposeServices();
                if (!_bridgeDisposed)
                {
                    try { _bridge.Dispose(); } catch (Exception) { }
                    _bridgeDisposed = true;
                }
            }
            base.Dispose(disposing);
        }
    }

}
