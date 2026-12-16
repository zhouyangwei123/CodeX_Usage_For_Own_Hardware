using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO.Ports;
using System.Windows.Forms;
using CodexToolsHost.Core;
using CodexToolsHost.Mijia;
using CodexToolsHost.Model;
using CodexToolsHost.Monitor;
using CodexToolsHost.Protocol;
using CodexToolsHost.Paper;
using CodexToolsHost.Quota;
using CodexToolsHost.Usage;
using CodexToolsHost.Updates;

namespace CodexToolsHost.UI
{
    public sealed class SettingsForm : Form
    {
        private static readonly string[] ActionNames = new string[]
        {
            "none","hotkey","text","launch","focus",
            "launchCodex",
            "restartChatgpt",
            "volumeUp","volumeDown","volumeMute",
            "mediaPlayPause","mediaNext","mediaPrev",
            "scrollUp","scrollDown","cycleOled",
            "rgbStatus","rgbSolid","rgbBreath","rgbRainbow","rgbWave","rgbBlink","rgbOff",
            "refreshQuota","showSettings",
            "mijia1","mijia2","mijia3","mijia4","mijia5","mijia6","mijia7","mijia8"
        };

        private static readonly string[] ActionNamesZh = new string[]
        {
            "无","快捷键","输入文本","启动程序","聚焦窗口",
            "启动 CodeX",
            "重启 ChatGPT APP",
            "音量加","音量减","静音",
            "播放/暂停","下一曲","上一曲",
            "上滚","下滚","切换 OLED 页",
            "RGB 状态色","RGB 常亮","RGB 呼吸","RGB 彩虹","RGB 波动","RGB 闪烁","RGB 关闭",
            "刷新额度","打开设置",
            "米家快捷1","米家快捷2","米家快捷3","米家快捷4",
            "米家快捷5","米家快捷6","米家快捷7","米家快捷8"
        };

        private static readonly string[] EncActionsZh = new string[]
        {
            "音量","滚动","快捷键","切换 OLED 页","无"
        };

        private static readonly string[] EncActions = new string[]
        {
            "volume","scroll","hotkey","cycleOled","none"
        };

        private static readonly string[] RgbModesZh = new string[]
        {
            "状态色","常亮","呼吸","彩虹","波动","闪烁","测试","关闭"
        };

        private static readonly string[] RgbModes = new string[]
        {
            "status","solid","breath","rainbow","wave","blink","test","off"
        };

        private static readonly string[] ApiProvidersZh = new string[]
        {
            "DeepSeek", "硅基流动", "OpenRouter", "自定义"
        };

        private static readonly string[] ApiProvidersEn = CodexToolsHost.Quota.ApiBalanceProvider.KnownProviders;

        private static string ZhToEn(string zh, string[] zhList, string[] enList, string fallback)
        {
            for (int i = 0; i < zhList.Length; i++)
                if (zhList[i] == zh) return enList[i];
            return fallback;
        }

        private static string EnToZh(string en, string[] zhList, string[] enList)
        {
            for (int i = 0; i < enList.Length; i++)
                if (enList[i] == en) return zhList[i];
            return zhList.Length > 0 ? zhList[0] : "";
        }

        private readonly AppConfig _config;
        private readonly BridgeService _bridge;
        private readonly LocalUsageService _usage;
        private readonly ReleaseUpdateService _updates;
        private readonly PaperSync _paper;
        private readonly bool _usePaperPalette;
        private FirmwareUpdatePanel _firmwarePanel;
        public event Action HudDisplaySettingsChanged;
        private static readonly string[] HudStyles = { "glass", "minimal", "classic", "pixel", "paper" };
        private ComboBox _hudStyle;
        private ComboBox _hudPaperPage;
        private NumericUpDown _hudScale;
        private NumericUpDown _hudPaperSize;
        private NumericUpDown _hudOpacity;
        private CheckBox _hudVisible;
        private CheckBox _hudTopMost;
        private HudStylePreview _hudPreview;
        private Label _hudSavedStatus;
        private int _hudDirtyFields;
        private bool _loadingHudSettings;
        private TabControl _tabs;
        private TabPage _booksPage;
        private ReaderPanel _books;
        private TabPage _paperPage;
        private PaperSettingsPanel _paperPanel;
        private Button[] _navigationButtons;
        private TabControl _servicesSections;
        private TabControl _diagnosticsSections;
        private DataGridView _grid;
        private ComboBox _encRotateAction;
        private TextBox _encRotateParam;
        private TextBox _dsKey;
        private TextBox _dsUrl;
        private ComboBox _dsProvider;
        private NumericUpDown _dsRefresh;
        private Label _dsTestResult;
        private ComboBox _quotaDisplaySource;
        private TextBox _goKey;
        private NumericUpDown _goRefresh;
        private Label _goTestResult;
        private Label _goRollingValue;
        private Label _goWeeklyValue;
        private Label _goMonthlyValue;
        private readonly Timer _goDisplayTimer = new Timer();
        private ComboBox _pageCombo;
        private ComboBox _serialPortCombo;
        private ComboBox _rgbMode;
        private NumericUpDown _rgbBrightness;
        private NumericUpDown _rgbPeriod;
        private NumericUpDown _rgbCount;
        private TextBox _rgbColor1;
        private Button _pickColor1;
        private TextBox _rgbStatusIdle;
        private TextBox _rgbStatusRunning;
        private TextBox _rgbStatusWaiting;
        private TextBox _rgbStatusError;
        private TextBox _rgbStatusComplete;
        private TextBox _rgbStatusOffline;
        private Label _portStatusLabel;
        private Label _pcCpuValue;
        private Label _pcGpuValue;
        private Label _pcMemoryValue;
        private Label _pcTemperatureValue;
        private Label _pcGpuTemperatureValue;
        private Label _pcMotherboardTemperatureValue;
        private Label _pcNetworkValue;
        private Label _pcTemperatureSourceValue;
        private Label _pcUpdatedValue;
        private Label _pcStateValue;
        private Label _codexQuotaStatus;
        private Label _codexPrimaryValue;
        private Label _codexSecondaryValue;
        private Label _codexPrimaryCaption;
        private Label _codexSecondaryCaption;
        private Label _codexPrimaryReset;
        private Label _codexSecondaryReset;
        private Label _overviewDeviceHealth;
        private Label _overviewProviderHealth;
        private Label _overviewPcSummary;
        private Label _diagnosticDeviceHealth;
        private Label _diagnosticProviderHealth;
        private PcMetricsSnapshot _latestPcMetrics;
        private Label _migrationNotice;
        private MijiaSettingsPanel _mijiaPanel;

        public SettingsForm(AppConfig config, BridgeService bridge)
            : this(config, bridge, null, null) { }

        public SettingsForm(AppConfig config, BridgeService bridge,
            LocalUsageService usage, ReleaseUpdateService updates, PaperSync paper = null)
        {
            _config = config;
            _bridge = bridge;
            _usage = usage;
            _updates = updates;
            _paper = paper;
            _usePaperPalette = bridge.UsesPaper && !SystemInformation.HighContrast;
            Text = bridge.UsesPaper ? "CodeX Tools R0.2 设置" : "CodeX Tools 设置";
            Icon = HostApplicationIcon.Shared;
            if (bridge.UsesPaper) Font = PaperUiStyle.BodyFont;
            if (_usePaperPalette)
            {
                BackColor = PaperUiStyle.Page;
                ForeColor = PaperUiStyle.Ink;
            }
            Width = 1020;
            Height = 760;
            MinimumSize = new Size(900, 650);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = false;
            MaximizeBox = true;

            BuildTabs();
            BuildBottom();
            _bridge.PcMetricsChanged += SafeUpdatePcMetrics;
            _bridge.Codex.Changed += OnCodexChanged;
            _bridge.DeepSeek.Changed += OnDeepSeekChanged;
            _bridge.OpenCodeGo.Changed += OnOpenCodeGoChanged;
            LoadConfig();
            _goDisplayTimer.Interval = 1000;
            _goDisplayTimer.Tick += delegate
            {
                if (_tabs.SelectedIndex == 0) UpdateOverview();
                if (_tabs.SelectedIndex == 3 && _servicesSections.SelectedIndex == 0) UpdateOpenCodeGoDetails();
                if (_tabs.SelectedIndex == 4) UpdateDiagnostics();
            };
            _goDisplayTimer.Start();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            UpdateOverview();
        }

        private void BuildTabs()
        {
            _tabs = new TabControl { Dock = DockStyle.Fill, Name = "pageTabs",
                Font = PaperUiStyle.BodyFont,
                Appearance = TabAppearance.FlatButtons, SizeMode = TabSizeMode.Fixed,
                ItemSize = new Size(0, 1), TabStop = false };
            _tabs.TabPages.Add(BuildOverviewTab());
            if (_bridge.UsesPaper)
            {
                _paperPage = new TabPage("墨水屏");
                _paperPanel = new PaperSettingsPanel(_paper, _config);
                _paperPage.Controls.Add(_paperPanel);
                _tabs.TabPages.Add(_paperPage);
            }
            else _tabs.TabPages.Add(BuildButtonsAndEncoderTab());
            TabPage display = BuildDisplayTab();
            display.Text = _bridge.UsesPaper ? "桌面浮窗" : "显示与灯效";
            _tabs.TabPages.Add(display);
            _tabs.TabPages.Add(BuildServicesTab());
            _tabs.TabPages.Add(BuildDiagnosticsTab());
            if (_usage != null)
            {
                var usagePage = new TabPage("用量清单") { Padding = new Padding(0) };
                var usagePanel = new UsagePanel(_usage, _bridge, _config) { Dock = DockStyle.Fill };
                if (_paper != null) usagePanel.InputModeChanged += _paper.QueueUsageUpdate;
                usagePage.Controls.Add(usagePanel);
                _tabs.TabPages.Add(usagePage);
            }
            if (_bridge.UsesPaper)
            {
                _booksPage=new TabPage("电子书");
                _books=new ReaderPanel(_paper);
                _booksPage.Controls.Add(_books);
                _tabs.TabPages.Add(_booksPage);
            }
            foreach (TabPage page in _tabs.TabPages)
            {
                if (_usePaperPalette) PaperUiStyle.StyleContent(page, page == _paperPage ? _paperPanel.SyncAction : page==_booksPage?_books.OpenButton:null);
                else if (!_bridge.UsesPaper)
                    page.BackColor = Color.FromArgb(246, 248, 251);
            }
            _tabs.SelectedIndexChanged += delegate
            {
                UpdateNavigationSelection();
                if (_tabs.SelectedIndex == 0) UpdateOverview();
                if (_tabs.SelectedIndex == 3 && _servicesSections.SelectedIndex == 0) UpdateApiBalanceDetails();
                if (_tabs.SelectedIndex == 4)
                {
                    UpdateDiagnostics();
                    if (_diagnosticsSections.SelectedIndex == 0)
                        UpdatePcMetrics(_latestPcMetrics ?? _bridge.PcMetrics);
                }
            };

            Controls.Add(_tabs);
            Panel navigation = BuildNavigation();
            Controls.Add(navigation);
            UpdateNavigationSelection();
        }

        internal void ShowBooks()
        {
            if(_booksPage!=null)_tabs.SelectedTab=_booksPage;
        }
        internal void ShowPaperPage()
        {
            if (_paperPage != null) _tabs.SelectedTab = _paperPage;
        }

        internal void ShowPaperStartupOrReceiptEditor()
        {
            if (_paperPanel == null) return;
            ShowPaperPage();
            _paperPanel.FocusStartupOrReceiptEditor();
        }

        internal void ShowPaperNoteEditor()
        {
            if (_paperPanel == null) return;
            ShowPaperPage();
            _paperPanel.FocusNoteEditor();
        }

        private Panel BuildNavigation()
        {
            bool paper = _bridge.UsesPaper;
            var navigation = new Panel { Name = "settingsNavigation", Dock = DockStyle.Left, Width = paper ? 180 : 192,
                BackColor = paper ? (_usePaperPalette ? PaperUiStyle.Rail : SystemColors.Control) : Color.FromArgb(30, 45, 67),
                Padding = paper ? new Padding(12, 0, 13, 0) : new Padding(0, 0, 1, 0) };
            var header = new Panel { Dock = DockStyle.Top, Height = paper ? 66 : 96 };
            header.Controls.Add(new Label { Text = "CodeX Tools", Dock = DockStyle.Top, Height = 52,
                Padding = paper ? new Padding(11, 12, 0, 0) : new Padding(18, 18, 0, 0),
                TextAlign = paper ? ContentAlignment.MiddleLeft : ContentAlignment.TopLeft,
                ForeColor = paper ? ForeColor : Color.White,
                Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold) });
            if (!paper)
                header.Controls.Add(new Label { Text = "设备与服务", Dock = DockStyle.Bottom,
                    Height = 32, Padding = new Padding(18, 0, 0, 0),
                    ForeColor = Color.FromArgb(180, 198, 219), Font = new Font("Microsoft YaHei UI", 9f) });
            if (_usePaperPalette)
                navigation.Paint += delegate(object sender, PaintEventArgs e)
                {
                    using (var rule = new Pen(PaperUiStyle.Rule))
                        e.Graphics.DrawLine(rule, navigation.Width - 1, 0, navigation.Width - 1, navigation.Height);
                };

            int count = _tabs.TabPages.Count;
            var items = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = count + 1 };
            items.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _navigationButtons = new Button[count];
            for (int index = 0; index < count; index++)
            {
                int selectedIndex = index;
                items.RowStyles.Add(new RowStyle(SizeType.Absolute, paper ? 43 : 52));
                var button = new Button { Text = _tabs.TabPages[index].Text, Dock = DockStyle.Fill,
                    FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                    Margin = paper ? new Padding(0, 2, 0, 2) : Padding.Empty,
                    Padding = new Padding(paper ? 11 : 18, 0, 0, 0), TabIndex = index,
                    Font = _tabs.Font, UseVisualStyleBackColor = false,
                    BackColor = navigation.BackColor };
                button.FlatAppearance.BorderSize = 0;
                button.Click += delegate { _tabs.SelectedIndex = selectedIndex; };
                _navigationButtons[index] = button;
                items.Controls.Add(button, 0, index);
            }
            items.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            navigation.Controls.Add(items);
            navigation.Controls.Add(header);
            return navigation;
        }

        private void UpdateNavigationSelection()
        {
            if (_navigationButtons == null) return;
            for (int index = 0; index < _navigationButtons.Length; index++)
            {
                bool selected = index == _tabs.SelectedIndex;
                var button = _navigationButtons[index];
                if (_usePaperPalette)
                {
                    button.BackColor = selected ? PaperUiStyle.Ink : PaperUiStyle.Rail;
                    button.ForeColor = selected ? Color.White : PaperUiStyle.Ink;
                    button.FlatAppearance.MouseOverBackColor = selected ? PaperUiStyle.Ink : PaperUiStyle.Hover;
                    button.FlatAppearance.MouseDownBackColor = button.FlatAppearance.MouseOverBackColor;
                }
                else if (_bridge.UsesPaper)
                {
                    button.BackColor = selected ? SystemColors.Highlight : SystemColors.Control;
                    button.ForeColor = selected ? SystemColors.HighlightText : SystemColors.ControlText;
                    button.FlatAppearance.MouseOverBackColor = button.BackColor;
                }
                else
                {
                    button.BackColor = selected ? Color.FromArgb(56, 91, 139) : Color.FromArgb(30, 45, 67);
                    button.ForeColor = selected ? Color.White : Color.FromArgb(210, 221, 235);
                    button.FlatAppearance.MouseOverBackColor = Color.FromArgb(48, 69, 97);
                }
            }
        }

        private TabPage BuildOverviewTab()
        {
            var page = new TabPage("总览");
            bool paper = _bridge.UsesPaper;
            Color dataInk = _usePaperPalette ? PaperUiStyle.Ink : Color.FromArgb(33, 55, 83);
            var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1,
                RowCount = 5, Padding = paper ? new Padding(24, 18, 24, 16) : new Padding(18), AutoScroll = true };
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, paper ? 52 : 64));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, paper ? 178 : 176));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, paper ? 105 : 116));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, paper ? 126 : 148));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var heading = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
            heading.Controls.Add(new Label { Text = "总览", Dock = DockStyle.Left, Width = 140,
                Font = paper ? PaperUiStyle.HeadingFont : new Font("Microsoft YaHei UI", 17f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft });
            var refresh = new Button { Name = "refreshQuotaButton", Text = "刷新额度", Width = 110, Height = 32 };
            if (paper) PaperUiStyle.FitAction(refresh);
            var refreshLayout = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 120,
                FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(0, 3, 0, 0) };
            refresh.FlatAppearance.BorderColor = Color.FromArgb(198, 209, 222);
            refresh.Click += delegate { _bridge.RefreshQuota(); UpdateOverview(); };
            refreshLayout.Controls.Add(refresh);
            heading.Controls.Add(refreshLayout);
            content.Controls.Add(heading, 0, 0);

            var quotaCard = CreateOverviewCard(paper ? 5 : 4);
            _codexQuotaStatus = CreateOverviewValue("codexQuotaStatus", "--", Color.DimGray);
            _codexPrimaryValue = CreateOverviewValue("codexPrimaryValue", "--", dataInk);
            _codexSecondaryValue = CreateOverviewValue("codexSecondaryValue", "--", dataInk);
            Label quotaHeading = CreateOverviewTitle("Codex 额度");
            quotaCard.Controls.Add(quotaHeading, 0, 0);
            if (paper)
            {
                quotaCard.ColumnCount = 2;
                quotaCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                quotaCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                foreach (int height in new[] { 30, 22, 41, 24, 26 })
                    quotaCard.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                quotaCard.SetColumnSpan(quotaHeading, 2);
                var muted = _usePaperPalette ? PaperUiStyle.Muted : SystemColors.ControlText;
                _codexPrimaryCaption = CreateOverviewValue("primaryQuotaCaption", "", muted);
                _codexSecondaryCaption = CreateOverviewValue("secondaryQuotaCaption", "", muted);
                _codexPrimaryReset = CreateOverviewValue("primaryQuotaReset", "", muted);
                _codexSecondaryReset = CreateOverviewValue("secondaryQuotaReset", "", muted);
                _codexPrimaryValue.Font = _codexSecondaryValue.Font = PaperUiStyle.MetricFont;
                quotaCard.Controls.Add(_codexPrimaryCaption, 0, 1);
                quotaCard.Controls.Add(_codexSecondaryCaption, 1, 1);
                quotaCard.Controls.Add(_codexPrimaryValue, 0, 2);
                quotaCard.Controls.Add(_codexSecondaryValue, 1, 2);
                quotaCard.Controls.Add(_codexPrimaryReset, 0, 3);
                quotaCard.Controls.Add(_codexSecondaryReset, 1, 3);
                quotaCard.Controls.Add(_codexQuotaStatus, 0, 4);
                quotaCard.SetColumnSpan(_codexQuotaStatus, 2);
            }
            else
            {
                foreach (int height in new[] { 34, 34, 42, 42 })
                    quotaCard.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                quotaCard.Controls.Add(_codexQuotaStatus, 0, 1);
                quotaCard.Controls.Add(_codexPrimaryValue, 0, 2);
                quotaCard.Controls.Add(_codexSecondaryValue, 0, 3);
            }
            content.Controls.Add(quotaCard, 0, 1);

            var healthCards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2,
                RowCount = 1, Margin = new Padding(0) };
            healthCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            healthCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            var deviceCard = CreateOverviewCard(2);
            deviceCard.Margin = new Padding(0, 0, 6, 8);
            deviceCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            deviceCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            deviceCard.Controls.Add(CreateOverviewTitle("设备链路"), 0, 0);
            _overviewDeviceHealth = CreateOverviewValue("deviceHealth", "--", dataInk);
            deviceCard.Controls.Add(_overviewDeviceHealth, 0, 1);
            var providerCard = CreateOverviewCard(2);
            providerCard.Margin = new Padding(6, 0, 0, 8);
            providerCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            providerCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            providerCard.Controls.Add(CreateOverviewTitle("API 服务"), 0, 0);
            _overviewProviderHealth = CreateOverviewValue("providerHealth", "--", dataInk);
            providerCard.Controls.Add(_overviewProviderHealth, 0, 1);
            healthCards.Controls.Add(deviceCard, 0, 0);
            healthCards.Controls.Add(providerCard, 1, 0);
            content.Controls.Add(healthCards, 0, 2);

            var pcCard = CreateOverviewCard(2);
            pcCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            pcCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pcCard.Controls.Add(CreateOverviewTitle("PC 简况"), 0, 0);
            _overviewPcSummary = CreateOverviewValue("overviewPcSummary", "--", dataInk);
            pcCard.Controls.Add(_overviewPcSummary, 0, 1);
            content.Controls.Add(pcCard, 0, 3);
            page.Controls.Add(content);
            return page;
        }

        private TableLayoutPanel CreateOverviewCard(int rows)
        {
            var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1,
                RowCount = rows, Padding = new Padding(16, 10, 16, 8),
                Margin = new Padding(0, 0, 0, 8),
                BackColor = _usePaperPalette ? PaperUiStyle.Surface : SystemColors.Window,
                BorderStyle = _usePaperPalette ? BorderStyle.None : BorderStyle.FixedSingle };
            if (_usePaperPalette)
                card.Paint += delegate(object sender, PaintEventArgs e)
                {
                    using (var pen = new Pen(PaperUiStyle.Rule))
                        e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
                };
            return card;
        }

        private Label CreateOverviewTitle(string title)
        {
            return new Label { Text = title, Dock = DockStyle.Fill,
                Font = _bridge.UsesPaper ? PaperUiStyle.SectionFont : new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
                ForeColor = _usePaperPalette ? PaperUiStyle.Ink : Color.FromArgb(32, 55, 85),
                TextAlign = ContentAlignment.MiddleLeft };
        }

        private static Label CreateOverviewValue(string name, string value, Color color)
        {
            return new Label { Name = name, Text = value, Dock = DockStyle.Fill,
                ForeColor = color, TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true };
        }

        private TabPage BuildButtonsAndEncoderTab()
        {
            var page = new TabPage("按键与旋钮") { Padding = new Padding(12) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1,
                RowCount = 2, AutoScroll = true };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 165));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            TabPage encoder = BuildEncoderTab();
            var encoderBox = new GroupBox { Text = "旋钮", Dock = DockStyle.Fill, Padding = new Padding(8) };
            Control encoderContent = encoder.Controls[0];
            encoderBox.Controls.Add(encoderContent);
            layout.Controls.Add(encoderBox, 0, 0);
            TabPage buttons = BuildButtonsTab();
            var buttonsBox = new GroupBox { Text = "八个按键与旋钮按压", Dock = DockStyle.Fill,
                Padding = new Padding(8) };
            Control buttonContent = buttons.Controls[0];
            buttonsBox.Controls.Add(buttonContent);
            layout.Controls.Add(buttonsBox, 0, 1);
            page.Controls.Add(layout);
            return page;
        }

        private TabPage BuildServicesTab()
        {
            var page = new TabPage("服务与集成") { Padding = new Padding(10) };
            _servicesSections = new TabControl { Name = "servicesSections", Dock = DockStyle.Fill };
            _servicesSections.TabPages.Add(BuildApiBalanceTab());
            _servicesSections.TabPages.Add(BuildMijiaTab());
            _servicesSections.SelectedIndexChanged += delegate
            {
                if (_tabs.SelectedIndex == 3 && _servicesSections.SelectedIndex == 0)
                    UpdateApiBalanceDetails();
            };
            page.Controls.Add(_servicesSections);
            return page;
        }

        private TabPage BuildDiagnosticsTab()
        {
            var page = new TabPage("诊断与设置") { Padding = new Padding(10) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _diagnosticDeviceHealth = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true };
            _diagnosticProviderHealth = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true };
            layout.Controls.Add(_diagnosticDeviceHealth, 0, 0);
            layout.Controls.Add(_diagnosticProviderHealth, 0, 1);
            _diagnosticsSections = new TabControl { Name = "diagnosticsSections", Dock = DockStyle.Fill };
            _diagnosticsSections.TabPages.Add(BuildMonitorTab());
            _diagnosticsSections.TabPages.Add(BuildAboutTab());
            var firmwarePage = new TabPage("设备固件升级");
            _firmwarePanel = new FirmwareUpdatePanel(_bridge, this);
            firmwarePage.Controls.Add(_firmwarePanel);
            _diagnosticsSections.TabPages.Add(firmwarePage);
            if (_updates != null)
            {
                var updatesPage = new TabPage("软件更新");
                updatesPage.Controls.Add(new UpdateSettingsPanel(_updates, _config.UpdateChecksEnabled,
                    delegate(bool enabled)
                    {
                        bool previous = _config.UpdateChecksEnabled;
                        _config.UpdateChecksEnabled = enabled;
                        try { _config.Save(); }
                        catch { _config.UpdateChecksEnabled = previous; throw; }
                    })
                    { Dock = DockStyle.Fill });
                _diagnosticsSections.TabPages.Add(updatesPage);
            }
            _diagnosticsSections.SelectedIndexChanged += delegate
            {
                if (_tabs.SelectedIndex == 4 && _diagnosticsSections.SelectedIndex == 0)
                    UpdatePcMetrics(_latestPcMetrics ?? _bridge.PcMetrics);
            };
            layout.Controls.Add(_diagnosticsSections, 0, 2);
            page.Controls.Add(layout);
            return page;
        }

        private TabPage BuildMijiaTab()
        {
            TabPage page = new TabPage("米家控制");
            _mijiaPanel = new MijiaSettingsPanel(_config.Mijia, _bridge.Mijia);
            _mijiaPanel.Dock = DockStyle.Fill;
            page.Controls.Add(_mijiaPanel);
            return page;
        }

        public void ShowUpdates()
        {
            _tabs.SelectedIndex = 4;
            if (_updates != null) _diagnosticsSections.SelectedIndex = _diagnosticsSections.TabPages.Count - 1;
        }

        private TabPage BuildButtonsTab()
        {
            TabPage page = new TabPage("按键");
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 3 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            _migrationNotice = new Label
            {
                Text = "KEY1–KEY8 与旋钮按压对应下表；保存后立即应用。快捷键参数如 Win+D 或 Ctrl+Shift+K。",
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft
            };
            layout.Controls.Add(_migrationNotice, 0, 0);

            _grid = new DataGridView
            {
                Name = "buttonGrid",
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect
            };
            _grid.Columns.Add("key", "绑定键");
            _grid.Columns.Add("evt", "事件");
            var actionCol = new DataGridViewComboBoxColumn { Name = "action", HeaderText = "动作" };
            foreach (string a in ActionNamesZh) actionCol.Items.Add(a);
            _grid.Columns.Add(actionCol);
            _grid.Columns.Add("param", "参数");
            _grid.Columns["key"].ReadOnly = true;
            _grid.Columns["evt"].ReadOnly = true;
            _grid.Columns["key"].FillWeight = 55;
            _grid.Columns["evt"].FillWeight = 35;
            _grid.Columns["action"].FillWeight = 120;
            _grid.Columns["param"].FillWeight = 90;
            layout.Controls.Add(_grid, 0, 1);

            Button reset = new Button { Text = "恢复默认绑定", Dock = DockStyle.Right };
            reset.Click += delegate { LoadBindingsToGrid(AppConfig.CreateDefault()); };
            layout.Controls.Add(reset, 0, 2);
            page.Controls.Add(layout);
            return page;
        }

        private TabPage BuildEncoderTab()
        {
            TabPage page = new TabPage("编码器");
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(12), RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));

            layout.Controls.Add(new Label { Text = "旋转动作：", TextAlign = ContentAlignment.MiddleRight }, 0, 0);
            _encRotateAction = new ComboBox { Name = "encoderAction", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _encRotateAction.Items.AddRange(EncActionsZh);
            layout.Controls.Add(_encRotateAction, 1, 0);
            _encRotateParam = new TextBox { Dock = DockStyle.Fill };
            layout.Controls.Add(_encRotateParam, 2, 0);

            layout.Controls.Add(new Label
            {
                Text = "音量/滚动参数为步数（默认 1）；快捷键填组合键。每格触发一次动作；旋钮按压在下表绑定。",
                AutoSize = true,
                ForeColor = Color.Gray
            }, 1, 2);
            layout.SetColumnSpan(layout.GetControlFromPosition(1, 2), 2);
            layout.Controls.Add(new Label
            {
                Text = "快捷键示例：Win+D、Ctrl+Alt+Up。",
                AutoSize = true,
                ForeColor = Color.Gray
            }, 1, 3);
            layout.SetColumnSpan(layout.GetControlFromPosition(1, 3), 2);
            page.Controls.Add(layout);
            return page;
        }

        private void RefreshSerialPortList(string requestedPort)
        {
            if (_serialPortCombo == null) return;
            string desired = SerialPortSelection.Normalize(requestedPort);
            var values = new List<string> { SerialPortSelection.Auto };
            try
            {
                string[] detected = SerialPort.GetPortNames();
                foreach (string port in SerialPortSelection.OrderCandidates(detected, null))
                {
                    string normalized = SerialPortSelection.Normalize(port);
                    if (!SerialPortSelection.IsAuto(normalized)
                        && !values.Contains(normalized))
                        values.Add(normalized);
                }
            }
            catch (Exception) { }

            if (!SerialPortSelection.IsAuto(desired) && !values.Contains(desired))
                values.Add(desired);

            _serialPortCombo.Items.Clear();
            foreach (string value in values) _serialPortCombo.Items.Add(ToPortDisplay(value));
            int selected = values.FindIndex(delegate(string value)
            {
                return string.Equals(value, desired, StringComparison.OrdinalIgnoreCase);
            });
            _serialPortCombo.SelectedIndex = selected >= 0 ? selected : 0;
        }

        private string GetSelectedSerialPort()
        {
            if (_serialPortCombo == null || _serialPortCombo.SelectedItem == null)
                return _config.SerialPort;
            return FromPortDisplay(_serialPortCombo.SelectedItem);
        }

        private static string ToPortDisplay(string value)
        {
            return SerialPortSelection.IsAuto(value) ? "自动（协议握手）" : value;
        }

        private static string FromPortDisplay(object value)
        {
            string text = Convert.ToString(value) ?? "";
            return text.StartsWith("自动（协议握手）", StringComparison.Ordinal)
                ? SerialPortSelection.Auto : SerialPortSelection.Normalize(text);
        }

        private TabPage BuildApiBalanceTab()
        {
            TabPage page = new TabPage("API 余额");
            bool paper = _bridge.UsesPaper;
            var layout = new TableLayoutPanel
            {
                Dock = paper ? DockStyle.Top : DockStyle.Fill,
                ColumnCount = 3,
                Padding = paper ? new Padding(16, 12, 18, 6) : new Padding(12),
                RowCount = 15,
                AutoScroll = !paper,
                AutoSize = paper
            };
            for (int row = 0; row < 15; row++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute,
                    row == 5 || row == 9 || row >= 13 ? 62 : 36));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, paper ? 152 : 180));

            layout.Controls.Add(new Label { Text = paper ? "浮窗额度来源" : "血条显示来源：", TextAlign = ContentAlignment.MiddleRight }, 0, 0);
            _quotaDisplaySource = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            _quotaDisplaySource.Items.Add("DeepSeek 官方余额");
            _quotaDisplaySource.Items.Add("OpenCode Go 额度");
            layout.Controls.Add(_quotaDisplaySource, 1, 0);
            layout.Controls.Add(new Label
            {
                Text = paper ? "显示在桌面浮窗" : "悬浮窗同步使用",
                ForeColor = Color.Gray,
                TextAlign = ContentAlignment.MiddleLeft
            }, 2, 0);

            layout.Controls.Add(new Label { Text = "厂商/预设：", TextAlign = ContentAlignment.MiddleRight }, 0, 1);
            _dsProvider = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            _dsProvider.Items.AddRange(ApiProvidersZh);
            _dsProvider.SelectedIndexChanged += delegate { FillProviderPresetUrl(); };
            layout.Controls.Add(_dsProvider, 1, 1);
            layout.Controls.Add(new Label
            {
                Text = "切换后填预设地址",
                ForeColor = Color.Gray,
                TextAlign = ContentAlignment.MiddleLeft
            }, 2, 1);

            layout.Controls.Add(new Label { Text = "API Key：", TextAlign = ContentAlignment.MiddleRight }, 0, 2);
            _dsKey = new TextBox { UseSystemPasswordChar = true };
            layout.Controls.Add(_dsKey, 1, 2);
            layout.Controls.Add(new Label
            {
                Text = "仅保存到本机配置",
                ForeColor = Color.Gray,
                TextAlign = ContentAlignment.MiddleLeft
            }, 2, 2);

            layout.Controls.Add(new Label { Text = "查询地址：", TextAlign = ContentAlignment.MiddleRight }, 0, 3);
            _dsUrl = new TextBox { Text = "https://api.deepseek.com" };
            layout.Controls.Add(_dsUrl, 1, 3);

            layout.Controls.Add(new Label { Text = "刷新间隔(秒)：", TextAlign = ContentAlignment.MiddleRight }, 0, 4);
            _dsRefresh = new NumericUpDown { Minimum = 30, Maximum = 86400, Value = 300 };
            layout.Controls.Add(_dsRefresh, 1, 4);

            Button test = new Button { Text = "测试余额" };
            if (paper) PaperUiStyle.FitAction(test);
            test.Click += delegate
            {
                try
                {
                    var provider = new CodexToolsHost.Quota.ApiBalanceProvider(
                        _dsKey.Text.Trim(), _dsUrl.Text.Trim(), 300, CurrentApiProvider());
                    string result = provider.Fetch();
                    _dsTestResult.Text = "测试结果: " + result;
                }
                catch (Exception ex)
                {
                    _dsTestResult.Text = "测试失败: " + ex.Message;
                }
            };
            layout.Controls.Add(test, 2, 4);

            _dsTestResult = new Label { AutoSize = true, ForeColor = Color.Gray };
            layout.Controls.Add(_dsTestResult, 1, 5);
            layout.SetColumnSpan(_dsTestResult, 2);

            layout.Controls.Add(new Label { Text = "OpenCode Go Key：", TextAlign = ContentAlignment.MiddleRight }, 0, 6);
            _goKey = new TextBox { UseSystemPasswordChar = true };
            layout.Controls.Add(_goKey, 1, 6);
            layout.Controls.Add(new Label
            {
                Text = "在 Go 控制台生成",
                ForeColor = Color.Gray,
                TextAlign = ContentAlignment.MiddleLeft
            }, 2, 6);

            layout.Controls.Add(new Label { Text = "Go 查询地址：", TextAlign = ContentAlignment.MiddleRight }, 0, 7);
            Label goEndpoint = new Label
            {
                Text = OpenCodeGoQuotaProvider.UsageEndpoint,
                AutoSize = false,
                Dock = DockStyle.Fill,
                ForeColor = Color.DimGray,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            layout.Controls.Add(goEndpoint, 1, 7);
            layout.SetColumnSpan(goEndpoint, 2);

            layout.Controls.Add(new Label { Text = "Go 刷新间隔(秒)：", TextAlign = ContentAlignment.MiddleRight }, 0, 8);
            _goRefresh = new NumericUpDown { Minimum = 30, Maximum = 86400, Value = 300 };
            layout.Controls.Add(_goRefresh, 1, 8);
            Button testGo = new Button { Text = "测试 Go 额度" };
            if (paper) PaperUiStyle.FitAction(testGo);
            testGo.Click += delegate
            {
                try
                {
                    using (var provider = new OpenCodeGoQuotaProvider(
                        _goKey.Text.Trim(), (int)_goRefresh.Value))
                    {
                        string testResult = provider.Fetch();
                        _goTestResult.Text = "测试结果: " + testResult + "\r\n"
                            + QuotaHudPresentation.FormatOpenCodeGoSummary(
                                provider.Quota, DateTimeOffset.UtcNow);
                    }
                }
                catch (Exception ex)
                {
                    _goTestResult.Text = "测试失败: " + ex.Message;
                }
            };
            layout.Controls.Add(testGo, 2, 8);

            _goTestResult = new Label { AutoSize = true, ForeColor = Color.Gray, Text = "--" };
            layout.Controls.Add(_goTestResult, 1, 9);
            layout.SetColumnSpan(_goTestResult, 2);

            layout.Controls.Add(new Label { Text = "5h：", TextAlign = ContentAlignment.MiddleRight }, 0, 10);
            _goRollingValue = CreateMonitorValueLabel();
            layout.Controls.Add(_goRollingValue, 1, 10);
            layout.SetColumnSpan(_goRollingValue, 2);

            layout.Controls.Add(new Label { Text = "7d：", TextAlign = ContentAlignment.MiddleRight }, 0, 11);
            _goWeeklyValue = CreateMonitorValueLabel();
            layout.Controls.Add(_goWeeklyValue, 1, 11);
            layout.SetColumnSpan(_goWeeklyValue, 2);

            layout.Controls.Add(new Label { Text = "月：", TextAlign = ContentAlignment.MiddleRight }, 0, 12);
            _goMonthlyValue = CreateMonitorValueLabel();
            layout.Controls.Add(_goMonthlyValue, 1, 12);
            layout.SetColumnSpan(_goMonthlyValue, 2);

            layout.Controls.Add(new Label
            {
                Text = "DeepSeek：GET /user/balance；硅基流动：GET /v1/user/info；OpenRouter：GET /v1/key。\r\n" +
                       "均使用 Bearer 鉴权，余额仅发送到您填写的接口地址；OpenRouter 无上限额度显示为“无限”。",
                AutoSize = true,
                ForeColor = Color.Gray
            }, 1, 13);
            layout.SetColumnSpan(layout.GetControlFromPosition(1, 13), 2);

            layout.Controls.Add(new Label
            {
                Text = "OpenCode Go 返回 5h / 7d / 月度百分比；“余”表示剩余比例，5h→后为滚动窗口重置倒计时。\r\n" +
                       "自定义：请填写返回余额 JSON 的完整接口地址，支持 total_balance / totalBalance / limit_remaining / balance 等字段。",
                AutoSize = true,
                ForeColor = Color.Gray
            }, 1, 14);
            layout.SetColumnSpan(layout.GetControlFromPosition(1, 14), 2);
            FillFormColumns(layout);
            if (paper)
            {
                // Insert section labels while keeping the same settings controls and event handlers.
                foreach (Control child in layout.Controls)
                {
                    int originalRow = layout.GetRow(child);
                    layout.SetRow(child, originalRow + (originalRow >= 6 ? 2 : 1));
                    if (layout.GetColumn(child) == 0 && child is Label)
                        ((Label)child).TextAlign = ContentAlignment.MiddleLeft;
                }
                layout.RowStyles.Insert(0, new RowStyle(SizeType.Absolute, 36));
                layout.RowStyles.Insert(7, new RowStyle(SizeType.Absolute, 37));
                var generalHeading = new Label { Text = "余额服务", Font = PaperUiStyle.SectionFont, AutoSize = true,
                    Margin = new Padding(0, 2, 0, 8) };
                var goHeading = new Label { Text = "OpenCode Go", Font = PaperUiStyle.SectionFont, AutoSize = true,
                    Margin = new Padding(0, 9, 0, 4) };
                layout.Controls.Add(generalHeading, 0, 0);
                layout.SetColumnSpan(generalHeading, 3);
                layout.Controls.Add(goHeading, 0, 7);
                layout.SetColumnSpan(goHeading, 3);
                foreach (int row in new[] { 5, 6, 10, 11, 15, 16 })
                    layout.RowStyles[row].SizeType = SizeType.AutoSize;
                ((Label)layout.GetControlFromPosition(1, 15)).Text =
                    "选择厂商可填入预设地址。自定义服务需填写可返回余额 JSON 的完整查询地址。";
                ((Label)layout.GetControlFromPosition(1, 16)).Text =
                    "Go 额度分别显示 5 小时、7 天和月度剩余比例。重置时间取自查询结果。";
                test.Anchor = testGo.Anchor = AnchorStyles.Left;
                page.AutoScroll = true;
            }
            page.Controls.Add(layout);
            return page;
        }

        private string CurrentApiProvider()
        {
            int idx = _dsProvider == null ? 0 : _dsProvider.SelectedIndex;
            if (idx < 0 || idx >= ApiProvidersEn.Length) idx = 0;
            return ApiProvidersEn[idx];
        }

        private string CurrentQuotaDisplaySource()
        {
            return _quotaDisplaySource != null && _quotaDisplaySource.SelectedIndex == 1
                ? "opencodego" : "deepseek";
        }

        private void FillProviderPresetUrl()
        {
            if (_dsUrl == null) return;
            string current = _dsUrl.Text.Trim();
            bool isPreset = string.IsNullOrEmpty(current);
            foreach (string p in ApiProvidersEn)
            {
                string preset = CodexToolsHost.Quota.ApiBalanceProvider.DefaultBaseUrl(p);
                if (string.Equals(current, preset, StringComparison.OrdinalIgnoreCase))
                {
                    isPreset = true;
                    break;
                }
            }
            if (isPreset)
                _dsUrl.Text = CodexToolsHost.Quota.ApiBalanceProvider.DefaultBaseUrl(CurrentApiProvider());
        }

        private TabPage BuildDisplayTab()
        {
            TabPage page = new TabPage("显示");
            if (_bridge.UsesPaper)
            {
                page.Controls.Add(BuildHudSettings());
                return page;
            }
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3,
                Padding = new Padding(12), RowCount = 13, AutoScroll = true };
            for (int row = 0; row < 13; row++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, row == 12 ? 80 : 38));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));

            layout.Controls.Add(new Label { Text = "默认 OLED 页：", TextAlign = ContentAlignment.MiddleRight }, 0, 0);
            _pageCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            _pageCombo.Items.AddRange(new object[] { "0 额度/账号用量", "1 PC 监控+动画", "2 自动轮播", "4 本机用量" });
            layout.Controls.Add(_pageCombo, 1, 0);

            layout.Controls.Add(new Label { Text = "RGB 模式：", TextAlign = ContentAlignment.MiddleRight }, 0, 1);
            _rgbMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            _rgbMode.Items.AddRange(RgbModesZh);
            layout.Controls.Add(_rgbMode, 1, 1);

            layout.Controls.Add(new Label { Text = "亮度(0-255)：", TextAlign = ContentAlignment.MiddleRight }, 0, 2);
            _rgbBrightness = new NumericUpDown { Minimum = 0, Maximum = 255, Value = 128 };
            layout.Controls.Add(_rgbBrightness, 1, 2);

            layout.Controls.Add(new Label { Text = "动画周期(ms)：", TextAlign = ContentAlignment.MiddleRight }, 0, 3);
            _rgbPeriod = new NumericUpDown { Minimum = 100, Maximum = 60000, Value = 2000 };
            layout.Controls.Add(_rgbPeriod, 1, 3);

            layout.Controls.Add(new Label { Text = "灯珠数量：", TextAlign = ContentAlignment.MiddleRight }, 0, 4);
            _rgbCount = new NumericUpDown { Minimum = 1, Maximum = 16, Value = 3 };
            layout.Controls.Add(_rgbCount, 1, 4);

            layout.Controls.Add(new Label { Text = "动画主色：", TextAlign = ContentAlignment.MiddleRight }, 0, 5);
            _rgbColor1 = new TextBox();
            _pickColor1 = new Button { Text = "选择…" };
            _pickColor1.Click += delegate { PickColor(_rgbColor1); };
            layout.Controls.Add(_rgbColor1, 1, 5);
            layout.Controls.Add(_pickColor1, 2, 5);

            layout.Controls.Add(new Label { Text = "状态色-空闲：", TextAlign = ContentAlignment.MiddleRight }, 0, 6);
            _rgbStatusIdle = new TextBox();
            layout.Controls.Add(_rgbStatusIdle, 1, 6);
            Button pickIdle = new Button { Text = "选择…" };
            pickIdle.Click += delegate { PickColor(_rgbStatusIdle); };
            layout.Controls.Add(pickIdle, 2, 6);

            layout.Controls.Add(new Label { Text = "状态色-运行：", TextAlign = ContentAlignment.MiddleRight }, 0, 7);
            _rgbStatusRunning = new TextBox();
            layout.Controls.Add(_rgbStatusRunning, 1, 7);
            Button pickRunning = new Button { Text = "选择…" };
            pickRunning.Click += delegate { PickColor(_rgbStatusRunning); };
            layout.Controls.Add(pickRunning, 2, 7);

            layout.Controls.Add(new Label { Text = "状态色-等待：", TextAlign = ContentAlignment.MiddleRight }, 0, 8);
            _rgbStatusWaiting = new TextBox();
            layout.Controls.Add(_rgbStatusWaiting, 1, 8);
            Button pickWaiting = new Button { Text = "选择…" };
            pickWaiting.Click += delegate { PickColor(_rgbStatusWaiting); };
            layout.Controls.Add(pickWaiting, 2, 8);

            layout.Controls.Add(new Label { Text = "状态色-错误：", TextAlign = ContentAlignment.MiddleRight }, 0, 9);
            _rgbStatusError = new TextBox();
            layout.Controls.Add(_rgbStatusError, 1, 9);
            Button pickError = new Button { Text = "选择…" };
            pickError.Click += delegate { PickColor(_rgbStatusError); };
            layout.Controls.Add(pickError, 2, 9);

            layout.Controls.Add(new Label { Text = "状态色-完成：", TextAlign = ContentAlignment.MiddleRight }, 0, 10);
            _rgbStatusComplete = new TextBox();
            layout.Controls.Add(_rgbStatusComplete, 1, 10);
            Button pickComplete = new Button { Text = "选择…" };
            pickComplete.Click += delegate { PickColor(_rgbStatusComplete); };
            layout.Controls.Add(pickComplete, 2, 10);

            layout.Controls.Add(new Label { Text = "状态色-离线：", TextAlign = ContentAlignment.MiddleRight }, 0, 11);
            _rgbStatusOffline = new TextBox();
            layout.Controls.Add(_rgbStatusOffline, 1, 11);
            Button pickOffline = new Button { Text = "选择…" };
            pickOffline.Click += delegate { PickColor(_rgbStatusOffline); };
            layout.Controls.Add(pickOffline, 2, 11);

            layout.Controls.Add(new Label
            {
                Text = "动画主色：常亮/呼吸/波动/闪烁等动画使用的颜色（如粉色波浪）；颜色 2 已移除。\r\n" +
                       "“RGB 模式=状态色”时使用下方 6 种状态颜色；OLED 地址/驱动已固定为自动探测。",
                AutoSize = true,
                ForeColor = Color.Gray
            }, 1, 12);
            layout.SetColumnSpan(layout.GetControlFromPosition(1, 12), 2);
            FillFormColumns(layout);
            var sections = new TabControl { Dock = DockStyle.Fill };
            var hudPage = new TabPage("桌面额度浮窗") { Padding = new Padding(16) };
            hudPage.Controls.Add(BuildHudSettings());
            var hardwarePage = new TabPage("OLED 与灯效");
            hardwarePage.Controls.Add(layout);
            sections.TabPages.Add(hudPage);
            sections.TabPages.Add(hardwarePage);
            page.Controls.Add(sections);
            return page;
        }

        private Control BuildHudSettings()
        {
            bool paper = _bridge.UsesPaper;
            int previewRow = paper ? 8 : 7;
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true,
                ColumnCount = 2, RowCount = paper ? previewRow : previewRow + 1,
                Padding = paper ? Padding.Empty : new Padding(12) };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, paper ? 102 : 110));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < previewRow; i++) panel.RowStyles.Add(paper
                ? new RowStyle(SizeType.AutoSize) : new RowStyle(SizeType.Absolute, 46));
            if (!paper) panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 270));
            int choiceWidth = paper ? 176 : 260;
            _hudStyle = new ComboBox { Name = "hudStyle", DropDownStyle = ComboBoxStyle.DropDownList, Width = choiceWidth };
            _hudStyle.Items.AddRange(new object[] { "柔光玻璃", "极简清晰", "经典双色", paper ? "像素风" : "像素 OLED" });
            if (paper) _hudStyle.Items.Add("同步墨水屏");
            string style = AppConfig.NormalizeQuotaHudStyle(_config.QuotaHudStyle);
            _hudStyle.SelectedIndex = Array.IndexOf(HudStyles, style);
            _hudScale = new NumericUpDown { Name = "hudScale", Width = 150, Increment = 5,
                Minimum = HudSizeLimits.MinimumScale, Maximum = HudSizeLimits.MaximumScale,
                Value = QuotaHudPresentation.NormalizeScalePercent(_config.QuotaHudScalePercent) };
            _hudOpacity = new NumericUpDown { Minimum = 35, Maximum = 100, Width = 150,
                Value = (decimal)Math.Max(35, Math.Min(100, Math.Round(_config.QuotaHudOpacity * 100))) };
            _hudVisible = new CheckBox { Text = paper ? "显示桌面浮窗" : "显示额度浮窗", AutoSize = true,
                Checked = _config.QuotaHudVisible };
            _hudTopMost = new CheckBox { Text = "始终置顶", AutoSize = true, Checked = _config.QuotaHudTopMost };
            int row = 0;
            panel.Controls.Add(new Label { Text = "外观", AutoSize = true }, 0, row);
            panel.Controls.Add(_hudStyle, 1, row++);
            Label paperPageLabel = null;
            if (paper)
            {
                _hudPaperPage = new ComboBox { Name = "hudPaperPage", DropDownStyle = ComboBoxStyle.DropDownList, Width = choiceWidth };
                _hudPaperPage.Items.AddRange(new object[] { "固定便签", "跟随设备" });
                _hudPaperPage.SelectedIndex = _config.PaperHudFollowBoard ? 1 : 0;
                paperPageLabel = new Label { Text = "墨水屏内容", AutoSize = true };
                panel.Controls.Add(paperPageLabel, 0, row);
                panel.Controls.Add(_hudPaperPage, 1, row++);
            }
            var sizeLabel = new Label { Text = "大小 %", AutoSize = true };
            var sizes = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
            sizes.Controls.Add(_hudScale);
            panel.Controls.Add(sizeLabel, 0, row);
            panel.Controls.Add(sizes, 1, row++);
            if (paper)
            {
                _hudPaperSize = new NumericUpDown { Name = "hudPaperSize", Width = 150, Increment = 10,
                    Minimum = AppConfig.MinPaperHudSize, Maximum = AppConfig.MaxPaperHudSize,
                    Value = AppConfig.NormalizePaperHudSize(_config.PaperHudSizePixels) };
                sizes.Controls.Add(_hudPaperSize);
                Action showMirrorMode = delegate
                {
                    bool visible = HudStyles[_hudStyle.SelectedIndex] == "paper";
                    paperPageLabel.Visible = _hudPaperPage.Visible = _hudPaperSize.Visible = visible;
                    _hudScale.Visible = !visible;
                    sizeLabel.Text = visible ? "画面尺寸 px" : "大小 %";
                };
                showMirrorMode();
                _hudStyle.SelectedIndexChanged += delegate { showMirrorMode(); };
                _hudPaperPage.SelectedIndexChanged += delegate { MarkHudDirty(32); };
                _hudPaperSize.ValueChanged += delegate { MarkHudDirty(64); };
            }
            panel.Controls.Add(new Label { Text = "不透明度 %", AutoSize = true }, 0, row);
            panel.Controls.Add(_hudOpacity, 1, row++);
            panel.Controls.Add(_hudVisible, 1, row++);
            panel.Controls.Add(_hudTopMost, 1, row++);
            var apply = new Button { Text = "应用浮窗外观", Name = "applyHudAppearance", AutoSize = true, Padding = new Padding(12, 4, 12, 4) };
            if (paper) PaperUiStyle.FitAction(apply);
            apply.Click += delegate
            {
                var previous = new HudPreferences(_config);
                try
                {
                    StoreHudSettings(); _config.Save();
                }
                catch (Exception)
                {
                    previous.Restore(_config);
                    _hudSavedStatus.ForeColor = Color.Firebrick; _hudSavedStatus.Text = "保存失败，当前外观保持原样；可检查目录权限后重试。";
                    return;
                }
                SyncHudSettingsFromConfig(true);
                _hudSavedStatus.ForeColor = Color.FromArgb(35, 105, 74); _hudSavedStatus.Text = "外观已应用。";
                try { NotifyHudSettingsChanged(); }
                catch (Exception) { _hudSavedStatus.ForeColor = Color.Firebrick; _hudSavedStatus.Text = "配置已保存；浮窗刷新未完成，可重新打开浮窗。"; }
            };
            panel.Controls.Add(apply, 1, row++);
            _hudSavedStatus = new Label { AutoSize = true, Text = paper ? "" :
                "像素 OLED：与设备相同的刻度和底栏；用量来源可在“用量清单”页或托盘菜单切换。",
                MaximumSize = new Size(520, 0), ForeColor = Color.FromArgb(75, 88, 106) };
            panel.Controls.Add(_hudSavedStatus, 0, row++); panel.SetColumnSpan(_hudSavedStatus, 2);
            var preview = new HudStylePreview(paper) { Dock = DockStyle.Fill, Style = style, ChartExpanded = _config.QuotaHudChartExpanded };
            _hudPreview = preview;
            _hudStyle.SelectedIndexChanged += delegate
            { preview.Style = HudStyles[_hudStyle.SelectedIndex]; };
            _hudStyle.SelectedIndexChanged += delegate { MarkHudDirty(1); };
            _hudScale.ValueChanged += delegate { MarkHudDirty(2); };
            _hudOpacity.ValueChanged += delegate { MarkHudDirty(4); };
            _hudVisible.CheckedChanged += delegate { MarkHudDirty(8); };
            _hudTopMost.CheckedChanged += delegate { MarkHudDirty(16); };
            if (!paper)
            {
                panel.Controls.Add(preview, 0, row); panel.SetColumnSpan(preview, 2);
                return panel;
            }

            panel.AutoScroll = false;
            panel.AutoSize = true;
            panel.Margin = new Padding(0, 0, 12, 0);
            foreach (Control control in panel.Controls)
            {
                var label = control as Label;
                if (label != null && label != _hudSavedStatus) label.Anchor = AnchorStyles.Left;
                if (control != sizes) control.Margin = new Padding(0, 4, 5, 6);
            }
            sizes.Dock = DockStyle.None;
            sizes.AutoSize = true;
            sizes.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            sizes.Anchor = AnchorStyles.Left;
            PaperUiStyle.WrapLabel(_hudSavedStatus, panel);
            var content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
            Label heading = PaperUiStyle.Heading("桌面浮窗");
            content.Controls.Add(heading, 0, 0);
            content.SetColumnSpan(heading, 2);
            content.Controls.Add(panel, 0, 1);
            var previewPane = new Panel { Dock = DockStyle.Fill, MinimumSize = new Size(0, 291), Margin = Padding.Empty,
                Padding = new Padding(6), BackColor = _usePaperPalette ? PaperUiStyle.Surface : SystemColors.Window };
            preview.MinimumSize = new Size(0, 279);
            previewPane.Controls.Add(preview);
            content.Controls.Add(previewPane, 1, 1);
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(24, 18, 24, 16) };
            scroll.Controls.Add(content);
            return scroll;
        }

        private void MarkHudDirty(int field)
        {
            if (_loadingHudSettings) return;
            _hudDirtyFields |= field;
            _hudSavedStatus.ForeColor = Color.FromArgb(75, 88, 106);
            _hudSavedStatus.Text = "正在预览，点击应用后生效。";
        }

        public void SyncHudSettingsFromConfig()
        { SyncHudSettingsFromConfig(false); }

        private void SyncHudSettingsFromConfig(bool committed)
        {
            if (_hudStyle == null || IsDisposed) return;
            _loadingHudSettings = true;
            try
            {
                string style = AppConfig.NormalizeQuotaHudStyle(_config.QuotaHudStyle);
                if (committed || (_hudDirtyFields & 1) == 0) _hudStyle.SelectedIndex = Array.IndexOf(HudStyles, style);
                if (committed || (_hudDirtyFields & 2) == 0)
                    _hudScale.Value = QuotaHudPresentation.NormalizeScalePercent(_config.QuotaHudScalePercent);
                if (committed || (_hudDirtyFields & 4) == 0) _hudOpacity.Value = (decimal)Math.Max(35, Math.Min(100, Math.Round(_config.QuotaHudOpacity * 100)));
                if (committed || (_hudDirtyFields & 8) == 0) _hudVisible.Checked = _config.QuotaHudVisible;
                if (committed || (_hudDirtyFields & 16) == 0) _hudTopMost.Checked = _config.QuotaHudTopMost;
                if (_hudPaperPage != null && (committed || (_hudDirtyFields & 32) == 0))
                    _hudPaperPage.SelectedIndex = _config.PaperHudFollowBoard ? 1 : 0;
                if (_hudPaperSize != null && (committed || (_hudDirtyFields & 64) == 0))
                    _hudPaperSize.Value = AppConfig.NormalizePaperHudSize(_config.PaperHudSizePixels);
                if (_hudPreview != null) _hudPreview.ChartExpanded = _config.QuotaHudChartExpanded;
                if (committed) _hudDirtyFields = 0;
            }
            finally { _loadingHudSettings = false; }
        }

        private sealed class HudPreferences
        {
            private readonly string style;
            private readonly int scale, paperSize;
            private readonly double opacity;
            private readonly bool visible, topMost, followBoard;
            internal HudPreferences(AppConfig config)
            {
                style = config.QuotaHudStyle;
                scale = config.QuotaHudScalePercent;
                opacity = config.QuotaHudOpacity;
                visible = config.QuotaHudVisible;
                topMost = config.QuotaHudTopMost;
                followBoard = config.PaperHudFollowBoard;
                paperSize = config.PaperHudSizePixels;
            }
            internal void Restore(AppConfig config)
            {
                config.QuotaHudStyle = style;
                config.QuotaHudScalePercent = scale;
                config.QuotaHudOpacity = opacity;
                config.QuotaHudVisible = visible;
                config.QuotaHudTopMost = topMost;
                config.PaperHudFollowBoard = followBoard;
                config.PaperHudSizePixels = paperSize;
            }
        }

        private void StoreHudSettings()
        {
            if ((_hudDirtyFields & 1) != 0)
                _config.QuotaHudStyle = HudStyles[_hudStyle.SelectedIndex];
            if ((_hudDirtyFields & 2) != 0) _config.QuotaHudScalePercent = (int)_hudScale.Value;
            if ((_hudDirtyFields & 4) != 0) _config.QuotaHudOpacity = (double)_hudOpacity.Value / 100;
            if ((_hudDirtyFields & 8) != 0) _config.QuotaHudVisible = _hudVisible.Checked;
            if ((_hudDirtyFields & 16) != 0) _config.QuotaHudTopMost = _hudTopMost.Checked;
            if ((_hudDirtyFields & 32) != 0) _config.PaperHudFollowBoard = _hudPaperPage.SelectedIndex == 1;
            if ((_hudDirtyFields & 64) != 0) _config.PaperHudSizePixels = (int)_hudPaperSize.Value;
        }

        private void NotifyHudSettingsChanged()
        {
            Action changed = HudDisplaySettingsChanged;
            if (changed != null) changed();
        }

        private TabPage BuildMonitorTab()
        {
            TabPage page = new TabPage("PC 监控");
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(16),
                ColumnCount = 2,
                RowCount = 12,
                AutoScroll = true
            };
            for (int row = 0; row < 12; row++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, _bridge.UsesPaper ? (row >= 10 ? 48 : 29) : (row == 10 ? 64 : 38)));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            layout.Controls.Add(new Label { Text = "CPU 使用率：", TextAlign = ContentAlignment.MiddleRight }, 0, 0);
            _pcCpuValue = CreateMonitorValueLabel();
            layout.Controls.Add(_pcCpuValue, 1, 0);

            layout.Controls.Add(new Label { Text = "CPU 温度：", TextAlign = ContentAlignment.MiddleRight }, 0, 1);
            _pcTemperatureValue = CreateMonitorValueLabel();
            layout.Controls.Add(_pcTemperatureValue, 1, 1);

            layout.Controls.Add(new Label { Text = "CPU 温度来源：", TextAlign = ContentAlignment.MiddleRight }, 0, 2);
            _pcTemperatureSourceValue = CreateMonitorValueLabel();
            layout.Controls.Add(_pcTemperatureSourceValue, 1, 2);

            layout.Controls.Add(new Label { Text = "GPU 使用率：", TextAlign = ContentAlignment.MiddleRight }, 0, 3);
            _pcGpuValue = CreateMonitorValueLabel();
            layout.Controls.Add(_pcGpuValue, 1, 3);

            layout.Controls.Add(new Label { Text = "GPU 温度：", TextAlign = ContentAlignment.MiddleRight }, 0, 4);
            _pcGpuTemperatureValue = CreateMonitorValueLabel();
            layout.Controls.Add(_pcGpuTemperatureValue, 1, 4);

            layout.Controls.Add(new Label { Text = "内存：", TextAlign = ContentAlignment.MiddleRight }, 0, 5);
            _pcMemoryValue = CreateMonitorValueLabel();
            layout.Controls.Add(_pcMemoryValue, 1, 5);

            layout.Controls.Add(new Label { Text = "主板温度：", TextAlign = ContentAlignment.MiddleRight }, 0, 6);
            _pcMotherboardTemperatureValue = CreateMonitorValueLabel();
            layout.Controls.Add(_pcMotherboardTemperatureValue, 1, 6);

            layout.Controls.Add(new Label { Text = "网速：", TextAlign = ContentAlignment.MiddleRight }, 0, 7);
            _pcNetworkValue = CreateMonitorValueLabel();
            layout.Controls.Add(_pcNetworkValue, 1, 7);

            layout.Controls.Add(new Label { Text = "最近采样：", TextAlign = ContentAlignment.MiddleRight }, 0, 8);
            _pcUpdatedValue = CreateMonitorValueLabel();
            layout.Controls.Add(_pcUpdatedValue, 1, 8);

            layout.Controls.Add(new Label { Text = "状态：", TextAlign = ContentAlignment.MiddleRight }, 0, 9);
            _pcStateValue = CreateMonitorValueLabel();
            layout.Controls.Add(_pcStateValue, 1, 9);

            Label note = new Label
            {
                AutoSize = true,
                ForeColor = Color.Gray,
                Text = "CPU/内存使用 Windows 原生接口；硬件传感器自动加载 LibreHardwareMonitor 0.9.6。\r\n" +
                       "不自动安装驱动；硬件或权限不支持的真实温度显示为 --，不会用温区数据冒充。"
            };
            layout.Controls.Add(note, 1, 10);

            Label protocol = new Label
            {
                AutoSize = true,
                ForeColor = Color.Gray,
                Text = "当前主机与固件使用 PC_METRICS v3（28 字节单包），包含 GPU、主板温度及双向网速。"
            };
            layout.Controls.Add(protocol, 1, 11);
            FillFormColumns(layout);
            if (_bridge.UsesPaper)
            {
                foreach (Control child in layout.Controls)
                {
                    var label = (Label)child;
                    int row = layout.GetRow(label);
                    if (row < 10)
                    {
                        label.Dock = DockStyle.Fill;
                        label.AutoSize = false;
                        label.TextAlign = ContentAlignment.MiddleLeft;
                        label.AutoEllipsis = true;
                        if (_usePaperPalette && row % 2 == 0) label.BackColor = PaperUiStyle.Surface;
                        label.Padding = new Padding(8, 0, 4, 0);
                        label.Margin = Padding.Empty;
                    }
                }
                note.Text = "温度来自可用的硬件传感器。设备缺少相应传感器时显示为 —。";
                protocol.Text = "设备监控协议 · PC_METRICS v3（28 字节）";
                foreach (Label label in new[] { note, protocol })
                {
                    layout.SetColumn(label, 0);
                    layout.SetColumnSpan(label, 2);
                    PaperUiStyle.WrapLabel(label, layout);
                }
            }
            page.Controls.Add(layout);
            return page;
        }

        private static void FillFormColumns(TableLayoutPanel layout)
        {
            foreach (Control child in layout.Controls)
            {
                int column = layout.GetColumn(child);
                if (column == 0 && child is Label)
                    child.Dock = DockStyle.Fill;
                else if (column == 2 && child is Label)
                    child.Dock = DockStyle.Fill;
                else if (column == 1 && (child is TextBox || child is ComboBox
                    || child is NumericUpDown))
                    child.Dock = DockStyle.Fill;
            }
        }

        private static Label CreateMonitorValueLabel()
        {
            return new Label { AutoSize = true, Text = "--", TextAlign = ContentAlignment.MiddleLeft };
        }

        private TabPage BuildAboutTab()
        {
            TabPage page = new TabPage("关于");
            if (_bridge.UsesPaper)
            {
                var content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(18, 14, 18, 8),
                    ColumnCount = 1 };
                content.Controls.Add(PaperUiStyle.Heading("CodeX Tools R0.2"));
                foreach (string line in new[] {
                    "Host " + typeof(SettingsForm).Assembly.GetName().Version.ToString(3) + " · .NET Framework 4.8",
                    "通过 USB 同步墨水屏的额度、用量曲线和便签。设置保存在 %LOCALAPPDATA%\\CodexToolsHost-R02。",
                    "硬件监控使用 LibreHardwareMonitor 0.9.6（MPL-2.0）。"
                })
                {
                    var paragraph = new Label { Text = line, Margin = new Padding(0, 0, 0, 12) };
                    PaperUiStyle.WrapLabel(paragraph, content);
                    content.Controls.Add(paragraph);
                }
                page.Controls.Add(content);
                page.AutoScroll = true;
                return page;
            }
            var label = new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(16),
                Text = "CodeX Tools Host " + typeof(SettingsForm).Assembly.GetName().Version.ToString(3)
                    + "（单文件便携版，.NET Framework 4.8）\r\n\r\n" +
                       "功能：\r\n" +
                       "• 读取 Codex 运行状态与额度（codex app-server）\r\n" +
                       "• 查询各家 API 账户余额（DeepSeek/硅基流动/OpenRouter/自定义地址）\r\n" +
                       "• 通过 USB CDC 驱动 STM32 控制台的 OLED/RGB\r\n" +
                       "• 自动探测 CPU/GPU/主板硬件传感器\r\n" +
                       "• 按键/编码器事件按配置执行白名单动作\r\n\r\n" +
                       "硬件监控组件首次运行释放到 %LOCALAPPDATA%\\CodexToolsHost\\dependencies，\r\n" +
                       "发布文件仍只有一个 EXE。LibreHardwareMonitor 0.9.6：MPL-2.0。\r\n" +
                       "项目：https://github.com/LibreHardwareMonitor/LibreHardwareMonitor\r\n" +
                       "发布目录只放 EXE；配置优先读取程序目录已有文件，\r\n" +
                       "新发布版本或程序目录不可写时使用 %LOCALAPPDATA%\\CodexToolsHost。"
            };
            page.Controls.Add(label);
            return page;
        }

        private void BuildBottom()
        {
            var bottom = new Panel { Name = "settingsFooter", Dock = DockStyle.Bottom, Height = 56,
                Padding = _usePaperPalette ? new Padding(0, 1, 0, 0) : Padding.Empty };

            Label portCaption = new Label
            {
                Text = _bridge.UsesPaper ? "串口" : "串口：",
                AutoSize = true,
                Left = 12,
                Top = 19
            };
            _serialPortCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 128,
                Height = 25,
                Left = 52,
                Top = 14
            };
            Button refreshPorts = new Button
            {
                Text = "刷新",
                Width = 55,
                Height = 30,
                Left = 185,
                Top = 12
            };
            refreshPorts.Click += delegate
            {
                RefreshSerialPortList(GetSelectedSerialPort());
            };

            Button reconnect = new Button { Text = "重新连接", Width = 80, Height = 30, Left = 245, Top = 12 };
            reconnect.Click += delegate
            {
                if (FirmwareUpgradeInProgress) return;
                string selectedPort = GetSelectedSerialPort();
                _config.SerialPort = SerialPortSelection.Normalize(selectedPort);
                try { _config.Save(); }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "串口选择暂时无法保存，但仍会尝试本次连接：\r\n" + ex.Message,
                        "CodeX Tools", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                _bridge.ReconnectDevice(selectedPort);
                UpdatePortStatus();
            };

            _portStatusLabel = new Label
            {
                AutoSize = false,
                AutoEllipsis = true,
                Width = 165,
                Height = 30,
                Left = 332,
                Top = 12,
                TextAlign = ContentAlignment.MiddleLeft
            };

            Button save = new Button { Text = "保存并应用", Width = 110, Height = 30, Margin = new Padding(0, 0, 8, 0) };
            save.Click += delegate { SaveAndApply(); };

            Button close = new Button { Text = "关闭", Width = 76, Height = 30, Margin = Padding.Empty };
            close.Click += delegate { Close(); };

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Right, Width = 224, WrapContents = false,
                FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 12, 16, 0)
            };
            actions.Controls.Add(close);
            actions.Controls.Add(save);

            if (_usePaperPalette)
            {
                bottom.BackColor = PaperUiStyle.Surface;
                _portStatusLabel.ForeColor = PaperUiStyle.Muted;
                PaperUiStyle.StyleContent(_serialPortCombo);
                PaperUiStyle.StyleButton(refreshPorts);
                PaperUiStyle.StyleButton(reconnect);
                PaperUiStyle.StyleButton(close);
                PaperUiStyle.StyleButton(save, true);
                bottom.Paint += delegate(object sender, PaintEventArgs e)
                {
                    using (var pen = new Pen(PaperUiStyle.Rule))
                        e.Graphics.DrawLine(pen, 0, 0, bottom.Width, 0);
                };
            }
            _bridge.StatusChanged += OnBridgeStatusChanged;

            if (_bridge.UsesPaper)
            {
                _serialPortCombo.Width = 148;
                _serialPortCombo.Margin = new Padding(0, 3, 8, 0);
                portCaption.Margin = new Padding(0, 6, 8, 0);
                PaperUiStyle.FitAction(refreshPorts);
                PaperUiStyle.FitAction(reconnect);
                foreach (Control control in new Control[] { refreshPorts, reconnect, _portStatusLabel })
                    control.Margin = new Padding(0, 0, 8, 0);
                var connection = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false,
                    Padding = new Padding(16, 11, 0, 0) };
                connection.Controls.AddRange(new Control[] { portCaption, _serialPortCombo, refreshPorts, reconnect, _portStatusLabel });
                bottom.Controls.Add(connection);
            }
            else
            {
                bottom.Controls.AddRange(new Control[] { portCaption, _serialPortCombo, refreshPorts, _portStatusLabel, reconnect });
            }
            bottom.Controls.Add(actions);
            Controls.Add(bottom);
        }

        private void UpdatePortStatus()
        {
            if (_portStatusLabel == null) return;
            string prefix = _bridge.UsesPaper ? "" : "串口: ";
            _portStatusLabel.Text = _bridge.IsDeviceConnected
                ? prefix + _bridge.DevicePort + " 已连接"
                : prefix + "未连接（自动重连中）";
        }

        private void SafeUpdatePortStatus()
        {
            try
            {
                if (IsDisposed || _portStatusLabel == null) return;
                if (InvokeRequired) BeginInvoke(new Action(SafeUpdatePortStatus));
                else UpdatePortStatus();
            }
            catch (Exception) { }
        }

        private void OnBridgeStatusChanged(string text)
        {
            SafeUpdatePortStatus();
        }

        private void LoadConfig()
        {
            UpdatePortStatus();

            RefreshSerialPortList(_config.SerialPort);

            if (!_bridge.UsesPaper)
            {
                LoadBindingsToGrid(_config);
                _encRotateAction.SelectedItem = _config.EncoderRotate == null
                    ? EncActionsZh[0]
                    : EnToZh(_config.EncoderRotate.Action, EncActionsZh, EncActions);
                _encRotateParam.Text = _config.EncoderRotate == null ? "1" : _config.EncoderRotate.Param;
            }
            _dsKey.Text = _config.DeepSeekApiKey;
            _dsUrl.Text = _config.DeepSeekBaseUrl;
            _dsRefresh.Value = _config.DeepSeekRefreshSeconds;
            int providerIdx = Array.IndexOf(ApiProvidersEn,
                CodexToolsHost.Quota.ApiBalanceProvider.NormalizeProvider(_config.ApiBalanceProvider));
            _dsProvider.SelectedIndex = providerIdx >= 0 ? providerIdx : 0;
            _dsTestResult.Text = string.IsNullOrEmpty(_bridge.DeepSeek.LastError)
                ? "最近查询无错误"
                : "最近错误: " + _bridge.DeepSeek.LastError;
            _quotaDisplaySource.SelectedIndex = string.Equals(
                AppConfig.NormalizeQuotaDisplaySource(_config.QuotaDisplaySource),
                "opencodego", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _goKey.Text = _config.OpenCodeGoApiKey;
            _goRefresh.Value = Math.Max(30, Math.Min(86400, _config.OpenCodeGoRefreshSeconds));
            _goTestResult.Text = string.IsNullOrEmpty(_bridge.OpenCodeGo.LastError)
                ? "最近查询无错误"
                : "最近错误: " + _bridge.OpenCodeGo.LastError;

            if (!_bridge.UsesPaper)
            {
                _pageCombo.SelectedIndex = _config.DefaultOledPage == 4 ? 3 : Math.Max(0, Math.Min(2, _config.DefaultOledPage));
                _rgbMode.SelectedItem = EnToZh(_config.Rgb.Mode, RgbModesZh, RgbModes);
                _rgbBrightness.Value = Math.Max(0, Math.Min(255, _config.Rgb.Brightness));
                _rgbPeriod.Value = Math.Max(100, _config.Rgb.PeriodMs);
                _rgbCount.Value = Math.Max(1, Math.Min(16, _config.Rgb.Count));
                _rgbColor1.Text = _config.Rgb.Color1;
                _rgbStatusIdle.Text = _config.Rgb.StatusIdle;
                _rgbStatusRunning.Text = _config.Rgb.StatusRunning;
                _rgbStatusWaiting.Text = _config.Rgb.StatusWaiting;
                _rgbStatusError.Text = _config.Rgb.StatusError;
                _rgbStatusComplete.Text = _config.Rgb.StatusComplete;
                _rgbStatusOffline.Text = _config.Rgb.StatusOffline;
                if (_config.RemovedSwitchBindingMigrated)
                    _migrationNotice.Text = "旧版 DeepSeek/官方账号切换绑定已停用并改为“无”；请检查按键与旋钮设置。";
            }
            _latestPcMetrics = _bridge.PcMetrics;
            UpdateOverview();
        }

        private void OnCodexChanged()
        {
            RunOnUiThread(delegate { if (_tabs.SelectedIndex == 0) UpdateOverview(); });
        }

        private static string QuotaWindowCaption(string label, int? minutes)
        {
            if (minutes.HasValue && minutes.Value > 0)
                label = minutes.Value < 60 ? minutes.Value + " 分钟窗口"
                    : minutes.Value % 1440 == 0 ? minutes.Value / 1440 + " 天窗口"
                    : minutes.Value % 60 == 0 ? minutes.Value / 60 + " 小时窗口"
                    : minutes.Value + " 分钟窗口";
            return label;
        }

        private static string FormatQuotaWindow(string label, int? minutes, int? remaining, DateTimeOffset? resetsAt)
        {
            string amount = remaining.HasValue ? remaining.Value + "% 剩余" : "暂无数据";
            string reset = resetsAt.HasValue
                ? " · 重置 " + resetsAt.Value.ToLocalTime().ToString("M月d日 HH:mm") : "";
            return QuotaWindowCaption(label, minutes) + "：" + amount + reset;
        }

        private static void SetQuotaWindow(Label caption, Label value, Label reset, string fallback,
            int? minutes, int? remaining, DateTimeOffset? resetsAt)
        {
            caption.Text = QuotaWindowCaption(fallback, minutes) + "剩余";
            value.Text = remaining.HasValue ? remaining.Value + "%" : "—";
            reset.Text = resetsAt.HasValue ? "重置 " + resetsAt.Value.ToLocalTime().ToString("M月d日 HH:mm") : "";
        }

        private void UpdateOverview()
        {
            if (_codexQuotaStatus == null) return;
            QuotaSnapshot quota = _bridge.Codex.Quota ?? QuotaSnapshot.EmptyStale();
            string observed = quota.ObservedAt == DateTimeOffset.MinValue
                ? "尚无采样" : "采样于 " + quota.ObservedAt.ToLocalTime().ToString("M月d日 HH:mm:ss");
            _codexQuotaStatus.Text = (quota.IsStale ? "数据已过期 · " : "数据有效 · ") + observed
                + (string.IsNullOrEmpty(quota.LastError) ? "" : " · " + quota.LastError);
            if (_bridge.UsesPaper)
            {
                SetQuotaWindow(_codexPrimaryCaption, _codexPrimaryValue, _codexPrimaryReset, "主窗口",
                    quota.PrimaryWindowMinutes, quota.PrimaryRemainingPercent, quota.PrimaryResetsAt);
                SetQuotaWindow(_codexSecondaryCaption, _codexSecondaryValue, _codexSecondaryReset, "次窗口",
                    quota.SecondaryWindowMinutes, quota.SecondaryRemainingPercent, quota.SecondaryResetsAt);
            }
            else
            {
                _codexPrimaryValue.Text = FormatQuotaWindow("主窗口", quota.PrimaryWindowMinutes,
                    quota.PrimaryRemainingPercent, quota.PrimaryResetsAt);
                _codexSecondaryValue.Text = FormatQuotaWindow("次窗口", quota.SecondaryWindowMinutes,
                    quota.SecondaryRemainingPercent, quota.SecondaryResetsAt);
            }
            _overviewDeviceHealth.Text = _bridge.IsDeviceConnected
                ? _bridge.DevicePort + " 已连接" : "未连接，等待自动重连";
            _overviewProviderHealth.Text = "API 余额：" + ApiBalanceHealth()
                + "\r\nOpenCode Go：" + OpenCodeGoHealth();
            _overviewPcSummary.Text = FormatOverviewPcSummary(
                _latestPcMetrics ?? _bridge.PcMetrics);
        }

        private string ApiBalanceHealth()
        {
            if (string.IsNullOrWhiteSpace(_config.DeepSeekApiKey)) return "未启用";
            return _bridge.DeepSeek.IsStale ? "数据已过期" : "正常";
        }

        private string OpenCodeGoHealth()
        {
            if (string.IsNullOrWhiteSpace(_config.OpenCodeGoApiKey)) return "未启用";
            return (_bridge.OpenCodeGo.Quota ?? OpenCodeGoQuotaSnapshot.EmptyStale()).IsStale
                ? "数据已过期" : "正常";
        }

        private static string FormatOverviewPcSummary(PcMetricsSnapshot snapshot)
        {
            if (snapshot == null) return "尚无 PC 采样";
            string cpu = snapshot.CpuLoadPercent >= 0 ? snapshot.CpuLoadPercent + "%" : "--";
            string gpu = snapshot.GpuLoadPercent >= 0 ? snapshot.GpuLoadPercent + "%" : "--";
            string memory = snapshot.MemoryUsedPercent >= 0 ? snapshot.MemoryUsedPercent + "%" : "--";
            string cpuTemperature = snapshot.CpuTemperatureC.HasValue
                ? snapshot.CpuTemperatureC.Value.ToString("0.0") + "°C" : "--";
            string gpuTemperature = snapshot.GpuTemperatureC.HasValue
                ? snapshot.GpuTemperatureC.Value.ToString("0.0") + "°C" : "--";
            string network = QuotaHudPresentation.FormatNetworkSpeed(
                snapshot.NetworkSpeedAvailable, snapshot.NetworkDownloadKiBPerSecond,
                snapshot.NetworkUploadKiBPerSecond);
            string sampled = snapshot.SampledAtUtc == default(DateTimeOffset)
                ? "尚无采样" : snapshot.SampledAtUtc.ToLocalTime().ToString("HH:mm:ss");
            return "CPU " + cpu + "    GPU " + gpu + "    内存 " + memory
                + "\r\nCPU 温度 " + cpuTemperature + "    GPU 温度 " + gpuTemperature
                + "\r\n网络 " + network + "    采样 " + sampled
                + (snapshot.IsStale ? "（已过期）" : "");
        }

        private void UpdateDiagnostics()
        {
            if (_diagnosticDeviceHealth == null || _tabs.SelectedIndex != 4) return;
            _diagnosticDeviceHealth.Text = _bridge.IsDeviceConnected
                ? "设备链路：" + _bridge.DevicePort + " 已连接" : "设备链路：未连接（自动重连中）";
            QuotaSnapshot quota = _bridge.Codex.Quota ?? QuotaSnapshot.EmptyStale();
            string quotaHealth = quota.IsStale ? "Codex 配额：数据已过期" : "Codex 配额：数据有效";
            _diagnosticProviderHealth.Text = quotaHealth
                + (string.IsNullOrEmpty(quota.LastError) ? "" : "（" + quota.LastError + "）")
                + "；API 余额：" + ApiBalanceHealth()
                + "；OpenCode Go：" + OpenCodeGoHealth();
        }

        private void OnDeepSeekChanged()
        {
            RunOnUiThread(UpdateApiBalanceDetails);
        }

        private void OnOpenCodeGoChanged()
        {
            RunOnUiThread(UpdateOpenCodeGoDetails);
        }

        private void UpdateApiBalanceDetails()
        {
            if (_dsTestResult == null || IsDisposed || _tabs.SelectedIndex != 3
                || _servicesSections.SelectedIndex != 0) return;
            _dsTestResult.Text = string.IsNullOrEmpty(_bridge.DeepSeek.LastError)
                ? "最近查询无错误" : "最近错误: " + _bridge.DeepSeek.LastError;
            UpdateOpenCodeGoDetails();
        }

        private void UpdateOpenCodeGoDetails()
        {
            if (_goRollingValue == null || IsDisposed || _tabs.SelectedIndex != 3
                || _servicesSections.SelectedIndex != 0) return;
            OpenCodeGoQuotaSnapshot snapshot = _bridge.OpenCodeGo.Quota
                ?? OpenCodeGoQuotaSnapshot.EmptyStale();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            _goRollingValue.Text = FormatOpenCodeGoWindowDetail(
                snapshot.Rolling, "5h", now);
            _goWeeklyValue.Text = FormatOpenCodeGoWindowDetail(
                snapshot.Weekly, "7d", now);
            _goMonthlyValue.Text = FormatOpenCodeGoWindowDetail(
                snapshot.Monthly, "月", now);
            if (!string.IsNullOrEmpty(_bridge.OpenCodeGo.LastError))
                _goTestResult.Text = "最近错误: " + _bridge.OpenCodeGo.LastError;
        }

        private static string FormatOpenCodeGoWindowDetail(
            OpenCodeGoQuotaWindow window, string label, DateTimeOffset now)
        {
            if (window == null) window = OpenCodeGoQuotaWindow.Empty();
            string used = window.UsedPercent.HasValue
                ? window.UsedPercent.Value.ToString() + "%" : "--%";
            string remaining = window.RemainingPercent.HasValue
                ? window.RemainingPercent.Value.ToString() + "%" : "--%";
            string reset = window.IsRateLimited ? "已达上限"
                : QuotaHudPresentation.FormatResetCountdown(window.ResetsAt, now);
            return "已用 " + used + " / 剩余 " + remaining + " / 重置 " + reset;
        }

        private void RunOnUiThread(Action action)
        {
            if (action == null || IsDisposed) return;
            try
            {
                if (InvokeRequired)
                {
                    if (IsHandleCreated) BeginInvoke(action);
                    return;
                }
                action();
            }
            catch (InvalidOperationException) { }
        }

        private void SafeUpdatePcMetrics(PcMetricsSnapshot snapshot)
        {
            try
            {
                if (IsDisposed || _pcCpuValue == null) return;
                if (InvokeRequired)
                    BeginInvoke(new Action(delegate { SafeUpdatePcMetrics(snapshot); }));
                else
                {
                    _latestPcMetrics = snapshot;
                    if (_tabs.SelectedIndex == 0 && _overviewPcSummary != null)
                        _overviewPcSummary.Text = FormatOverviewPcSummary(snapshot);
                    if (_tabs.SelectedIndex == 4 && _diagnosticsSections.SelectedIndex == 0)
                        UpdatePcMetrics(snapshot);
                }
            }
            catch (Exception) { }
        }

        private void UpdatePcMetrics(PcMetricsSnapshot snapshot)
        {
            if (snapshot == null) return;
            _pcCpuValue.Text = snapshot.CpuLoadPercent >= 0
                ? snapshot.CpuLoadPercent + "%" : "--";
            _pcGpuValue.Text = snapshot.GpuLoadPercent >= 0
                ? snapshot.GpuLoadPercent + "%" : "--";
            int memoryPercent = snapshot.MemoryUsedPercent;
            if (memoryPercent >= 0)
            {
                double usedGiB = snapshot.MemoryUsedBytes / 1073741824.0;
                double totalGiB = snapshot.MemoryTotalBytes / 1073741824.0;
                _pcMemoryValue.Text = memoryPercent + "% (" + usedGiB.ToString("0.0") + "/" +
                    totalGiB.ToString("0.0") + " GB)";
            }
            else _pcMemoryValue.Text = "--";
            _pcTemperatureValue.Text = snapshot.CpuTemperatureC.HasValue
                ? snapshot.CpuTemperatureC.Value.ToString("0.0") + " °C" : "--";
            _pcTemperatureSourceValue.Text = string.IsNullOrEmpty(snapshot.TemperatureSource)
                ? "--" : snapshot.TemperatureSource;
            _pcGpuTemperatureValue.Text = snapshot.GpuTemperatureC.HasValue
                ? snapshot.GpuTemperatureC.Value.ToString("0.0") + " °C (" +
                    (string.IsNullOrEmpty(snapshot.GpuSource) ? "--" : snapshot.GpuSource) + ")"
                : "--";
            _pcMotherboardTemperatureValue.Text = snapshot.MotherboardTemperatureC.HasValue
                ? snapshot.MotherboardTemperatureC.Value.ToString("0.0") + " °C (" +
                    (string.IsNullOrEmpty(snapshot.MotherboardTemperatureSource)
                        ? "--" : snapshot.MotherboardTemperatureSource) + ")"
                : "--";
            string network = QuotaHudPresentation.FormatNetworkSpeed(
                snapshot.NetworkSpeedAvailable, snapshot.NetworkDownloadKiBPerSecond,
                snapshot.NetworkUploadKiBPerSecond);
            int separator = network.IndexOf(' ');
            _pcNetworkValue.Text = separator > 0
                ? network.Substring(separator + 1) + " / " + network.Substring(0, separator)
                : network;
            _pcUpdatedValue.Text = snapshot.SampledAtUtc == default(DateTimeOffset)
                ? "--" : snapshot.SampledAtUtc.ToLocalTime().ToString("HH:mm:ss");
            if (!string.IsNullOrEmpty(snapshot.ErrorText))
                _pcStateValue.Text = "采集异常：" + snapshot.ErrorText;
            else if (snapshot.IsStale)
                _pcStateValue.Text = "数据已过期";
            else if (!snapshot.CpuTemperatureC.HasValue
                     || !snapshot.GpuTemperatureC.HasValue
                     || !snapshot.MotherboardTemperatureC.HasValue)
                _pcStateValue.Text = "正常（部分硬件传感器不可用）";
            else
                _pcStateValue.Text = "正常";
        }

        private void LoadBindingsToGrid(AppConfig source)
        {
            _grid.Rows.Clear();
            foreach (string key in AppConfig.BindingKeys)
            {
                ActionSpec spec;
                if (!source.Bindings.TryGetValue(key, out spec)) spec = new ActionSpec("none", "");
                string evtName = key.EndsWith("_click") ? "单击"
                    : key.EndsWith("_double") ? "双击"
                    : key.EndsWith("_long") ? "长按" : "";
                string keyName = key.StartsWith("enc_") ? "编码器按键" : key.Substring(0, 4).ToUpperInvariant();
                _grid.Rows.Add(keyName + " " + evtName, evtName,
                    EnToZh(spec.Action, ActionNamesZh, ActionNames), spec.Param);
                _grid.Rows[_grid.Rows.Count - 1].Tag = key;
            }
        }

        private void SaveAndApply()
        {
            if (FirmwareUpgradeInProgress) return;
            var previousHud = new HudPreferences(_config);
            StoreHudSettings();
            if (_mijiaPanel != null) _mijiaPanel.ApplySettings();
            if (!_bridge.UsesPaper)
            {
                foreach (DataGridViewRow row in _grid.Rows)
                {
                    string key = row.Tag as string;
                    if (key == null) continue;
                    string action = ZhToEn(
                        Convert.ToString(row.Cells["action"].Value ?? ActionNamesZh[0]),
                        ActionNamesZh, ActionNames, "none");
                    string param = Convert.ToString(row.Cells["param"].Value ?? "");
                    if (_config.Bindings.ContainsKey(key))
                        _config.Bindings[key] = new ActionSpec(action, param);
                }
                _config.EncoderRotate = new ActionSpec(
                    ZhToEn(Convert.ToString(_encRotateAction.SelectedItem ?? EncActionsZh[0]),
                           EncActionsZh, EncActions, "volume"),
                    _encRotateParam.Text.Trim());
            }
            _config.SerialPort = SerialPortSelection.Normalize(GetSelectedSerialPort());
            _config.DeepSeekApiKey = _dsKey.Text.Trim();
            _config.DeepSeekBaseUrl = _dsUrl.Text.Trim();
            _config.DeepSeekRefreshSeconds = (int)_dsRefresh.Value;
            _config.ApiBalanceProvider = CurrentApiProvider();
            _config.OpenCodeGoApiKey = _goKey.Text.Trim();
            _config.OpenCodeGoRefreshSeconds = (int)_goRefresh.Value;
            _config.QuotaDisplaySource = CurrentQuotaDisplaySource();
            if (!_bridge.UsesPaper)
            {
                _config.DefaultOledPage = _pageCombo.SelectedIndex == 3 ? 4 : Math.Max(0, Math.Min(2, _pageCombo.SelectedIndex));
                _config.Rgb.Mode = ZhToEn(
                    Convert.ToString(_rgbMode.SelectedItem ?? RgbModesZh[0]),
                    RgbModesZh, RgbModes, "status");
                _config.Rgb.Brightness = (int)_rgbBrightness.Value;
                _config.Rgb.PeriodMs = (int)_rgbPeriod.Value;
                _config.Rgb.Count = (int)_rgbCount.Value;
                _config.Rgb.Color1 = _rgbColor1.Text.Trim();
                _config.Rgb.StatusIdle = _rgbStatusIdle.Text.Trim();
                _config.Rgb.StatusRunning = _rgbStatusRunning.Text.Trim();
                _config.Rgb.StatusWaiting = _rgbStatusWaiting.Text.Trim();
                _config.Rgb.StatusError = _rgbStatusError.Text.Trim();
                _config.Rgb.StatusComplete = _rgbStatusComplete.Text.Trim();
                _config.Rgb.StatusOffline = _rgbStatusOffline.Text.Trim();
            }

            try { _config.Save(); }
            catch (Exception)
            {
                previousHud.Restore(_config);
                _portStatusLabel.Text = "保存失败，未下发设备配置；请检查配置目录权限后重试。";
                return;
            }
            SyncHudSettingsFromConfig(true);
            NotifyHudSettingsChanged();
            _bridge.ApplyDeviceConfig();
            _portStatusLabel.Text = "配置已保存；设备配置将在连接可用时下发。";
        }

        internal bool FirmwareUpgradeInProgress { get { return _firmwarePanel != null && _firmwarePanel.IsBusy; } }

        private void PickColor(TextBox target)
        {
            using (ColorDialog dialog = new ColorDialog())
            {
                try { dialog.Color = ColorTranslator.FromHtml(target.Text); } catch (Exception) { }
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    target.Text = "#" + dialog.Color.R.ToString("X2") + dialog.Color.G.ToString("X2") + dialog.Color.B.ToString("X2");
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _bridge.StatusChanged -= OnBridgeStatusChanged;
            _bridge.PcMetricsChanged -= SafeUpdatePcMetrics;
            _bridge.Codex.Changed -= OnCodexChanged;
            _bridge.DeepSeek.Changed -= OnDeepSeekChanged;
            _bridge.OpenCodeGo.Changed -= OnOpenCodeGoChanged;
            _goDisplayTimer.Stop();
            _goDisplayTimer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
