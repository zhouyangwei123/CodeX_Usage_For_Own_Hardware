using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using CodexToolsHost.Usage;
using CodexToolsHost.Core;
using CodexToolsHost.Model;
using CodexToolsHost.Quota;

namespace CodexToolsHost.UI
{
    public sealed class UsagePanel : UserControl
    {
        private readonly LocalUsageService service;
        private readonly BridgeService bridge;
        private readonly AppConfig config;
        private readonly bool usePaperPalette;
        private readonly Label heading = new Label();
        private readonly Label description = new Label();
        private readonly Button importButton;
        private readonly Button helpButton;
        private List<AccountUsageDay> visibleAccountDays = new List<AccountUsageDay>();
        private readonly ComboBox source = new ComboBox();
        private readonly ComboBox period = new ComboBox();
        private readonly Label summary = new Label();
        private readonly Label inputSummary = new Label();
        private readonly Label cacheSummary = new Label();
        private readonly Label outputSummary = new Label();
        private readonly Label status = new Label();
        private readonly Label coverage = new Label();
        private readonly DataGridView grid = new DataGridView();
        private readonly DataGridView modelsGrid = new DataGridView();
        private readonly TabPage modelsPage = new TabPage("模型占比");
        private readonly Label modelCoverage = new Label();
        private readonly ToolTip hints = new ToolTip();
        private readonly Button refresh;
        private readonly ComboBox inputMode = new ComboBox();
        private bool exportingNet;
        internal event Action InputModeChanged;
        private UsageReport imported;
        private List<UsageRow> visibleRows = new List<UsageRow>();
        private UsageReport modelReport;
        private DateTime modelDay;
        private int modelPeriod;
        private bool modelAccountView;
        private readonly Font titleFont = new Font("Microsoft YaHei UI", 19f, FontStyle.Bold);
        private readonly Font summaryFont = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
        private readonly Font compactSummaryFont = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
        private readonly Font bodyFont = new Font("Microsoft YaHei UI", 10f);
        private static readonly CultureInfo NumberCulture = CultureInfo.GetCultureInfo("zh-CN");
        private static readonly string[] CountUnits = { "", "万", "亿", "万亿" };

        public UsagePanel(LocalUsageService service) : this(service, null, AppConfig.CreateDefault()) { }
        public UsagePanel(LocalUsageService service, BridgeService bridge, AppConfig config)
        {
            if (service == null) throw new ArgumentNullException("service");
            if (config == null) throw new ArgumentNullException("config");
            this.service = service;
            this.bridge = bridge; this.config = config;
            usePaperPalette = bridge != null && bridge.UsesPaper && !SystemInformation.HighContrast;
            Name = "usagePanel";
            Dock = DockStyle.Fill;
            BackColor = usePaperPalette ? PaperUiStyle.Page : Color.FromArgb(246, 248, 251);
            ForeColor = usePaperPalette ? PaperUiStyle.Ink : Color.FromArgb(33, 55, 83);
            Font = bodyFont;
            Padding = new Padding(24, 18, 24, 16);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 81));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            heading.Font = titleFont; heading.AutoSize = true; heading.Dock = DockStyle.Fill; heading.Margin = Padding.Empty;
            description.Dock = DockStyle.Fill; description.TextAlign = ContentAlignment.MiddleLeft;
            description.Margin = new Padding(0, 0, 0, 5);
            description.ForeColor = usePaperPalette ? PaperUiStyle.Muted : Color.FromArgb(98, 113, 132);
            layout.Controls.Add(heading, 0, 0);
            var modeBar = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            inputMode.Name = "usageInputMode";
            inputMode.DropDownStyle = ComboBoxStyle.DropDownList;
            inputMode.Dock = DockStyle.Right; inputMode.Width = 180;
            inputMode.AccessibleName = "本机输入统计口径";
            inputMode.Items.AddRange(new object[] { "未缓存输入＋输出", "完整输入＋输出" });
            inputMode.SelectedIndex = config.ExcludeCachedInput ? 0 : 1;
            service.ExcludeCachedInput = config.ExcludeCachedInput;
            hints.SetToolTip(inputMode, "同步影响本机统计、浮窗和墨水屏。浮窗按最近 60 秒，额度卡 1H 为过去一小时的分钟均值。");
            inputMode.SelectedIndexChanged += delegate {
                config.ExcludeCachedInput = service.ExcludeCachedInput = inputMode.SelectedIndex == 0;
                if (InputModeChanged != null) InputModeChanged();
                RenderReport();
                if (bridge == null) return;
                try { config.Save(); }
                catch (IOException) { status.Text = "统计口径保存失败"; }
                catch (UnauthorizedAccessException) { status.Text = "统计口径保存失败"; }
            };
            modeBar.Controls.Add(description); modeBar.Controls.Add(inputMode);
            layout.Controls.Add(modeBar, 0, 1);
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 4) };
            source.Name = "usageSource"; source.DropDownStyle = ComboBoxStyle.DropDownList; source.Width = 146;
            source.Margin = new Padding(0, 4, 8, 3);
            source.AccessibleName = "统计来源";
            source.Items.AddRange(new object[] { "整个账号 · 服务端", "本机 Codex 日志" });
            source.SelectedIndex = AppConfig.NormalizeUsageScope(config.UsageDisplayScope) == "local" ? 1 : 0;
            period.Name = "usagePeriod"; period.DropDownStyle = ComboBoxStyle.DropDownList; period.Width = 96;
            period.Margin = new Padding(0, 4, 8, 3);
            period.AccessibleName = "统计时段";
            period.Items.AddRange(new object[] { "今天", "近 7 天", "本月", "全部会话" }); period.SelectedIndex = 1;
            refresh = UsageAction("刷新", "usageRefresh");
            Button import = UsageAction("导入 JSON", "usageImport");
            importButton = import;
            Button export = UsageAction("导出 CSV", "usageExport");
            hints.SetToolTip(export, "导出当前来源的明细表，保留精确 Token 数。");
            helpButton = UsageAction("导入帮助", "usageHelp");
            toolbar.Controls.AddRange(new Control[] { source, period, refresh, export, import, helpButton });
            layout.Controls.Add(toolbar, 0, 2);
            var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 0, 0, 10) };
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            summary.Name = "usageSummary"; inputSummary.Name = "usageInputSummary"; cacheSummary.Name = "usageCacheSummary"; outputSummary.Name = "usageOutputSummary";
            cards.Controls.Add(Card("总计 Tokens", summary), 0, 0);
            cards.Controls.Add(Card("输入 · 含缓存", inputSummary), 1, 0);
            cards.Controls.Add(Card("缓存 · 输入子集", cacheSummary), 2, 0);
            Control lastCard = Card("输出 · 含推理", outputSummary);
            lastCard.Margin = Padding.Empty;
            cards.Controls.Add(lastCard, 3, 0);
            layout.Controls.Add(cards, 0, 3);
            BuildGrid();
            var details = new TabControl { Name = "usageDetails", Dock = DockStyle.Fill, Margin = Padding.Empty };
            var dailyPage = new TabPage("用量明细") { Padding = new Padding(5) };
            dailyPage.Controls.Add(grid);
            BuildModelsPage();
            details.TabPages.Add(dailyPage);
            details.TabPages.Add(modelsPage);
            layout.Controls.Add(details, 0, 4);
            status.Name = "usageStatus"; status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.MiddleLeft;
            status.ForeColor = usePaperPalette ? PaperUiStyle.Muted : Color.FromArgb(98, 113, 132);
            layout.Controls.Add(status, 0, 5);
            coverage.Name = "usageCoverage"; coverage.Dock = DockStyle.Fill; coverage.Padding = new Padding(10, 6, 10, 5);
            coverage.BackColor = usePaperPalette ? PaperUiStyle.Rail : Color.FromArgb(237, 243, 250);
            coverage.ForeColor = usePaperPalette ? PaperUiStyle.Muted : Color.FromArgb(75, 93, 117);
            coverage.AutoEllipsis = true; layout.Controls.Add(coverage, 0, 6);
            Controls.Add(layout);
            source.SelectedIndexChanged += delegate {
                if (source.SelectedIndex < 2 && bridge != null)
                {
                    string scope = source.SelectedIndex == 0 ? "account" : "local";
                    if (scope != AppConfig.NormalizeUsageScope(config.UsageDisplayScope))
                    { bridge.SetUsageScope(scope); try { config.Save(); } catch (IOException) { status.Text = "来源保存失败"; } catch (UnauthorizedAccessException) { status.Text = "来源保存失败"; } }
                }
                RenderReport();
            };
            period.SelectedIndexChanged += delegate { RenderReport(); };
            refresh.Click += async delegate
            {
                refresh.Enabled = false; status.Text = source.SelectedIndex == 0 ? "正在刷新账号统计…" : "正在读取新增日志…";
                bool failed = false;
                try {
                    if (source.SelectedIndex == 0)
                    {
                        if (bridge == null) throw new InvalidOperationException("账号统计未连接");
                        var provider = bridge.Codex as CodexStatusProvider; if (provider != null) provider.RequestUsageRefresh();
                        await Task.WhenAll(bridge.Codex.RefreshQuotaAsync(), service.RefreshAsync());
                    }
                    else await service.RefreshAsync();
                }
                catch (Exception) { failed = true; }
                finally
                {
                    if (!IsDisposed)
                    {
                        refresh.Enabled = true;
                        RenderReport();
                        if (failed) status.Text = "读取未完成，请稍后重试。";
                    }
                }
            };
            import.Click += delegate { Import(); };
            export.Click += delegate { Export(); };
            helpButton.Click += delegate
            {
                MessageBox.Show(this, "可选：在终端手动运行固定版本，保存 JSON 后导入。应用不会安装或执行 npm。\r\n\r\n" +
                    CcusageImport.CommandHelp + "\r\n\r\nPowerShell 保存 UTF-8：\r\n" + CcusageImport.CommandHelp + " | Out-File -Encoding utf8 usage.json\r\n\r\n" +
                    "也支持 codex monthly / session 的专用 JSON。统一多来源 JSON 不支持。导入结果独立显示，不与本机合计相加。", "ccusage 导入帮助", MessageBoxButtons.OK, MessageBoxIcon.None);
            };
            service.Changed += ServiceChanged;
            if (bridge != null) { bridge.Codex.Changed += ServiceChanged; bridge.UsageScopeChanged += ScopeChanged; }
            HandleCreated += delegate { ScopeChanged(); RenderReport(); };
            RenderReport();
        }
        private static Button UsageAction(string text, string name)
        {
            var button = new Button { Text = text, Name = name, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(6, 3, 6, 3), Margin = new Padding(0, 0, 5, 3), FlatStyle = FlatStyle.Flat, BackColor = Color.White };
            button.FlatAppearance.BorderColor = Color.FromArgb(205, 216, 229);
            return button;
        }
        private Control Card(string caption, Label value)
        {
            Panel card = new Panel { Dock = DockStyle.Fill, BackColor = usePaperPalette ? PaperUiStyle.Surface : Color.White,
                Margin = new Padding(0, 0, 8, 0), Padding = new Padding(10, 8, 6, 6) };
            Label label = new Label { Text = caption, Dock = DockStyle.Top, Height = 21,
                ForeColor = usePaperPalette ? PaperUiStyle.Muted : Color.FromArgb(98, 113, 132) };
            value.Tag = label;
            value.Dock = DockStyle.Fill; value.Font = summaryFont; value.AutoEllipsis = true; value.TextAlign = ContentAlignment.MiddleLeft;
            card.Controls.Add(value); card.Controls.Add(label); return card;
        }
        private void BuildGrid()
        {
            grid.Name = "usageGrid";
            StyleGrid(grid);
            string[] labels = { "日期 / 会话", "模型", "输入", "缓存", "输出", "总计" };
            for (int i = 0; i < labels.Length; i++)
            {
                var column = AddColumn(grid, "usageColumn" + i, labels[i], i == 1 ? 155 : 100, i == 1 ? 112 : 78);
                if (i >= 2) NumericColumn(column, typeof(long));
            }
        }

        private void BuildModelsPage()
        {
            modelsPage.Padding = new Padding(5);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            modelCoverage.Name = "usageModelCoverage";
            modelCoverage.Dock = DockStyle.Fill;
            modelCoverage.Padding = new Padding(7, 5, 7, 5);
            modelCoverage.TextAlign = ContentAlignment.MiddleLeft;
            modelCoverage.AutoEllipsis = true;
            modelCoverage.ForeColor = usePaperPalette ? PaperUiStyle.Muted : Color.FromArgb(75, 93, 117);
            layout.Controls.Add(modelCoverage, 0, 0);
            PaperUiStyle.WrapLabel(modelCoverage, layout);
            modelsGrid.Name = "usageModelsGrid";
            StyleGrid(modelsGrid);
            AddColumn(modelsGrid, "usageModelName", "模型", 170, 120);
            NumericColumn(AddColumn(modelsGrid, "usageModelTokens", "总 Token", 95, 92), typeof(decimal));
            var share = AddColumn(modelsGrid, "usageModelShare", "占比", 160, 120);
            NumericColumn(share, typeof(decimal));
            share.DefaultCellStyle.Format = "0.0%";
            modelsGrid.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs e)
            {
                if (e.ColumnIndex != share.Index || !(e.Value is decimal)) return;
                decimal ratio = (decimal)e.Value;
                if (ratio == 0m) e.Value = "0%";
                else if (ratio < 0.001m) e.Value = "<0.1%";
                else return;
                e.FormattingApplied = true;
            };
            modelsGrid.CellPainting += PaintModelShare;
            layout.Controls.Add(modelsGrid, 0, 1);
            modelsPage.Controls.Add(layout);
        }

        private void StyleGrid(DataGridView table)
        {
            table.Dock = DockStyle.Fill;
            table.BorderStyle = BorderStyle.FixedSingle;
            table.BackgroundColor = usePaperPalette ? PaperUiStyle.Surface : Color.White;
            table.ReadOnly = true;
            table.AllowUserToAddRows = table.AllowUserToDeleteRows = table.AllowUserToResizeRows = false;
            table.RowHeadersVisible = table.MultiSelect = table.EnableHeadersVisualStyles = false;
            table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            table.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            table.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            table.ColumnHeadersDefaultCellStyle.BackColor = usePaperPalette ? PaperUiStyle.Rail : Color.FromArgb(232, 239, 248);
            table.ColumnHeadersDefaultCellStyle.ForeColor = ForeColor;
            table.ColumnHeadersDefaultCellStyle.Padding = new Padding(5, 6, 5, 6);
            table.DefaultCellStyle.Padding = new Padding(5, 2, 5, 2);
            table.DefaultCellStyle.SelectionBackColor = usePaperPalette ? PaperUiStyle.Hover : Color.FromArgb(219, 234, 251);
            table.DefaultCellStyle.SelectionForeColor = ForeColor;
            table.AlternatingRowsDefaultCellStyle.BackColor = usePaperPalette ? PaperUiStyle.Page : Color.FromArgb(247, 250, 253);
            table.RowTemplate.Height = Math.Max(32, Font.Height + 13);
            table.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            table.GridColor = usePaperPalette ? PaperUiStyle.Rule : Color.FromArgb(233, 239, 246);
            table.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs e)
            {
                if (e.Value == null || table.Columns[e.ColumnIndex].Name == "usageModelShare") return;
                if (!(e.Value is long || e.Value is decimal)) return;
                e.Value = CompactTokens(Convert.ToDecimal(e.Value));
                e.FormattingApplied = true;
            };
        }

        private static DataGridViewColumn AddColumn(DataGridView table, string name, string label, int weight, int minWidth)
        {
            var column = new DataGridViewTextBoxColumn { Name = name, HeaderText = label, FillWeight = weight, MinimumWidth = minWidth };
            table.Columns.Add(column);
            return column;
        }

        private static void NumericColumn(DataGridViewColumn column, Type type)
        {
            column.ValueType = type;
            column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        }

        private void PaintModelShare(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 2 || !(e.Value is decimal) || SystemInformation.HighContrast) return;
            int percentWidth = TextRenderer.MeasureText("100.0%", e.CellStyle.Font).Width + 14;
            int width = e.CellBounds.Width - percentWidth - 8;
            if (width < 14) return;
            int height = Math.Max(4, e.CellBounds.Height / 6);
            var track = new Rectangle(e.CellBounds.Left + 8, e.CellBounds.Top + (e.CellBounds.Height - height) / 2, width, height);
            e.PaintBackground(e.ClipBounds, true);
            using (var rail = new SolidBrush(usePaperPalette ? PaperUiStyle.Rule : Color.FromArgb(216, 227, 239)))
            using (var ink = new SolidBrush(usePaperPalette ? PaperUiStyle.Ink : Color.FromArgb(55, 95, 150)))
            {
                e.Graphics.FillRectangle(rail, track);
                decimal ratio = (decimal)e.Value;
                if (ratio > 0m)
                    e.Graphics.FillRectangle(ink, track.X, track.Y, Math.Max(1, (int)Math.Round(width * ratio)), track.Height);
            }
            e.Paint(e.ClipBounds, DataGridViewPaintParts.ContentForeground | DataGridViewPaintParts.Border | DataGridViewPaintParts.Focus);
            e.Handled = true;
        }
        private void ServiceChanged()
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            if (InvokeRequired) { try { BeginInvoke((Action)RenderReport); } catch (InvalidOperationException) { } }
            else RenderReport();
        }
        private void RenderReport()
        {
            if (IsDisposed || Disposing) return;
            bool accountView = source.SelectedIndex == 0;
            inputMode.Visible = source.SelectedIndex == 1;
            heading.Text = accountView ? "账号用量" : source.SelectedIndex == 2 ? "导入用量" : "本机用量";
            description.Text = accountView ? "Codex 服务端统计 · Token"
                : source.SelectedIndex == 2 ? "独立导入 · Token" : "本机 Codex 日志 · Token";
            string allLabel = accountView ? "全部日期" : "全部会话";
            if (!Equals(period.Items[3], allLabel)) period.Items[3] = allLabel;
            importButton.Visible = helpButton.Visible = !accountView;
            modelsPage.Text = accountView ? "本机模型占比" : "模型占比";
            for (int i = 1; i <= 4; i++) grid.Columns[i].Visible = !accountView;
            grid.Columns[5].HeaderText = accountView ? "总 Token" : "总计";
            if (accountView) { RenderAccount(); return; }
            ((Label)summary.Tag).Text = "所选周期总计"; ((Label)inputSummary.Tag).Text = "输入 · 含缓存";
            ((Label)cacheSummary.Tag).Text = "缓存 · 输入子集"; ((Label)outputSummary.Tag).Text = "输出 · 含推理";
            UsageReport report = source.SelectedIndex == 2 && imported != null ? imported : service.Report;
            exportingNet = report.ExcludesCache;
            grid.Columns[2].HeaderText = exportingNet ? "未缓存输入" : "输入含缓存";
            ((Label)inputSummary.Tag).Text = exportingNet ? "未缓存输入" : "输入 · 含缓存";
            ((Label)cacheSummary.Tag).Text = exportingNet ? "缓存 · 单独列示" : "缓存 · 输入子集";
            bool aggregateImport = report.IsImported && report.PeriodKind != "daily";
            period.Enabled = !aggregateImport;
            IEnumerable<UsageRow> selected = aggregateImport ? report.Rows : SelectedPeriod(report);
            bool sessionView = !aggregateImport && period.SelectedIndex == 3;
            grid.Columns[0].HeaderText = sessionView || report.PeriodKind == "sessions" ? "会话" : "日期";
            if (sessionView) visibleRows = selected.GroupBy(x => new { x.SessionId, x.Model }).Select(x => UsageReport.Sum(x, x.Key.SessionId, x.Key.Model)).OrderByDescending(x => x.LastActivity).ToList();
            else if (aggregateImport) visibleRows = selected.OrderByDescending(x => x.Day).ToList();
            else visibleRows = selected.GroupBy(x => new { x.Day, x.Model }).Select(x => UsageReport.Sum(x, "日汇总", x.Key.Model)).OrderByDescending(x => x.Day).ThenBy(x => x.Model).ToList();
            UsageRow total = UsageReport.Sum(visibleRows, "", "");
            bool ready = report.UpdatedAt != default(DateTimeOffset) && (report.ActivitySourceAvailable || report.IsImported);
            if (!report.IsImported && ready)
            {
                decimal raw = (decimal)total.InputTokens + (exportingNet ? total.CachedInputTokens : 0);
                description.Text = "本机 · 缓存命中 " + (raw == 0 ? "—" : (total.CachedInputTokens / raw).ToString("P1")) +
                    " · 推理 " + CompactTokens(total.ReasoningOutputTokens) + " · 含缓存总量 " + CompactTokens(raw + total.OutputTokens);
            }
            SetCount(summary, ready ? (decimal?)total.TotalTokens : null);
            SetCount(inputSummary, ready ? (decimal?)total.InputTokens : null);
            SetCount(cacheSummary, ready ? (decimal?)total.CachedInputTokens : null);
            SetCount(outputSummary, ready ? (decimal?)total.OutputTokens : null);
            summary.ForeColor = report.FilesPending > 0 ? Color.FromArgb(156, 103, 36) : ForeColor;
            grid.Rows.Clear();
            foreach (UsageRow row in visibleRows)
            {
                string key = sessionView || report.PeriodKind == "sessions" ? ShortId(row.SessionId) : row.Day.ToString(report.PeriodKind == "monthly" ? "yyyy-MM" : "MM-dd");
                int index = grid.Rows.Add(key, row.Model, row.InputTokens, row.CachedInputTokens, row.OutputTokens, row.TotalTokens);
                var cells = grid.Rows[index].Cells;
                cells[0].ToolTipText = row.SessionId + (row.LastActivity == default(DateTimeOffset) ? "" : "\r\n最近活动 " + row.LastActivity.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
                cells[1].ToolTipText = row.Model;
                for (int i = 2; i <= 5; i++) cells[i].ToolTipText = ExactTokens((long)cells[i].Value);
            }
            status.Text = report.UpdatedAt == default(DateTimeOffset) ? "尚未读取 · 可点击刷新" : (report.FilesPending > 0 ? "正在读取 · 当前数字仅为已扫描部分 · " : "") + report.Source + " · 更新 " + report.UpdatedAt.ToLocalTime().ToString("HH:mm:ss") +
                " · " + visibleRows.Count + " 行" + (report.IsImported ? "" : " · 日志 " + report.FilesDiscovered + " 个" + (report.FilesPending > 0 ? " · 待扫描 " + report.FilesPending + " 个" : ""));
            SetCoverage(string.Join("  ", report.Warnings.ToArray()));
            RenderModels(report, visibleRows, false);
        }
        private void ScopeChanged()
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            if (InvokeRequired) { try { BeginInvoke((Action)ScopeChanged); } catch (InvalidOperationException) { } return; }
            source.SelectedIndex = AppConfig.NormalizeUsageScope(config.UsageDisplayScope) == "local" ? 1 : 0;
            RenderReport();
        }
        private void RenderAccount()
        {
            period.Enabled = true;
            var provider = bridge == null ? null : bridge.Codex as IAccountUsageSource;
            var snapshot = provider == null ? AccountUsageSnapshot.Empty() : provider.AccountUsage;
            IEnumerable<AccountUsageDay> days = snapshot.Days;
            DateTime today = DateTime.Today;
            DateTime? first = StartOfPeriod(today);
            if (first.HasValue) days = days.Where(d => d.Date >= first.Value && d.Date <= today);
            visibleAccountDays = days.OrderByDescending(d => d.Date).ToList();
            visibleRows.Clear();
            ((Label)summary.Tag).Text = "所选时段"; ((Label)inputSummary.Tag).Text = "账号累计";
            ((Label)cacheSummary.Tag).Text = "最近统计日"; ((Label)outputSummary.Tag).Text = "最近一日";
            SetCount(summary, visibleAccountDays.Count == 0 ? (decimal?)null : visibleAccountDays.Sum(d => (decimal)d.Tokens));
            SetCount(inputSummary, snapshot.LifetimeTokens);
            AccountUsageDay last = snapshot.Days.LastOrDefault();
            cacheSummary.Text = last == null ? "—" : last.Date.ToString("yyyy-MM-dd");
            cacheSummary.Font = compactSummaryFont;
            hints.SetToolTip(cacheSummary, last == null ? null : cacheSummary.Text);
            SetCount(outputSummary, last == null ? (decimal?)null : last.Tokens);
            summary.ForeColor = snapshot.IsStale ? Color.FromArgb(156, 103, 36) : ForeColor;
            grid.Columns[0].HeaderText = "服务端日期";
            grid.Rows.Clear();
            foreach (AccountUsageDay day in visibleAccountDays)
            {
                int row = grid.Rows.Add(day.Date.ToString("yyyy-MM-dd"), "", null, null, null, day.Tokens);
                grid.Rows[row].Cells[5].ToolTipText = ExactTokens(day.Tokens);
            }
            status.Text = snapshot.Status + (snapshot.ObservedAt == DateTimeOffset.MinValue ? "" : " · 查询 " + snapshot.ObservedAt.ToLocalTime().ToString("HH:mm:ss")) + (snapshot.IsStale ? " · 数据不可用/已过期" : "");
            SetCoverage("所选时段仅合计服务端已返回的日期，汇总可能延迟。账号累计由服务端单独提供。");
            UsageReport local = service.Report;
            RenderModels(local, SelectedPeriod(local), true);
        }

        private DateTime? StartOfPeriod(DateTime today)
        {
            switch (period.SelectedIndex)
            {
                case 0: return today;
                case 1: return today.AddDays(-6);
                case 2: return new DateTime(today.Year, today.Month, 1);
                default: return null;
            }
        }

        private IEnumerable<UsageRow> SelectedPeriod(UsageReport report)
        {
            DateTime today = DateTime.Today;
            DateTime? first = StartOfPeriod(today);
            return first.HasValue ? report.Rows.Where(row => row.Day >= first.Value && row.Day <= today) : report.Rows;
        }

        private void RenderModels(UsageReport report, IEnumerable<UsageRow> rows, bool accountView)
        {
            DateTime today = DateTime.Today;
            if (ReferenceEquals(modelReport, report) && modelDay == today &&
                modelPeriod == period.SelectedIndex && modelAccountView == accountView) return;
            var models = rows.GroupBy(row => string.IsNullOrWhiteSpace(row.Model) ? "未知模型" : row.Model,
                    StringComparer.OrdinalIgnoreCase)
                .Select(group => new { Model = group.Key, Count = group.Sum(row => (decimal)row.TotalTokens) })
                .OrderByDescending(model => model.Count).ThenBy(model => model.Model).ToList();
            decimal total = models.Sum(model => model.Count);
            modelsGrid.Rows.Clear();
            foreach (var model in models)
            {
                int row = modelsGrid.Rows.Add(model.Model, model.Count, total > 0 ? (object)(model.Count / total) : "—");
                modelsGrid.Rows[row].Cells[0].ToolTipText = model.Model;
                modelsGrid.Rows[row].Cells[1].ToolTipText = ExactTokens(model.Count);
            }
            string origin = report.IsImported ? "导入记录" : report.ExcludesCache ? "本机日志 · 扣除缓存" : "本机日志 · 含缓存";
            string lead = accountView ? "服务端提供账号汇总。模型占比来自本机可读日志。\r\n" : "";
            string range = !period.Enabled || period.SelectedIndex == 3 ? "全部" : period.Text;
            string detail = models.Count == 0 ? "暂无模型用量" : "合计 " + CompactTokens(total) + " Token";
            modelCoverage.Text = lead + origin + " · " + range + " · " + detail
                + (report.FilesPending > 0 ? " · 扫描中，按已读取日志计算" : report.ScanFailed ? " · 扫描失败，覆盖可能不全" : "");
            hints.SetToolTip(modelCoverage, models.Count == 0 ? modelCoverage.Text : modelCoverage.Text + "\r\n" + ExactTokens(total));
            modelReport = report;
            modelDay = today;
            modelPeriod = period.SelectedIndex;
            modelAccountView = accountView;
        }

        private void SetCount(Label label, decimal? tokens)
        {
            label.Text = tokens.HasValue ? CompactTokens(tokens.Value) : "—";
            label.Font = label.Text.Length > 10 ? compactSummaryFont : summaryFont;
            hints.SetToolTip(label, tokens.HasValue ? ExactTokens(tokens.Value) : null);
        }

        private void SetCoverage(string text)
        {
            coverage.Text = text;
            hints.SetToolTip(coverage, text);
        }

        private static string CompactTokens(decimal tokens)
        {
            int unit = 0;
            while (unit < CountUnits.Length - 1 && (tokens >= 10000m || (unit > 0 && tokens >= 9999.995m)))
            {
                tokens /= 10000m;
                unit++;
            }
            return unit == 0 ? tokens.ToString("N0", NumberCulture)
                : decimal.Round(tokens, 2, MidpointRounding.AwayFromZero).ToString("0.##", NumberCulture) + " " + CountUnits[unit];
        }

        private static string ExactTokens(decimal tokens)
        {
            return tokens.ToString("N0", NumberCulture) + " Token";
        }
        private static string ShortId(string value) { return value != null && value.Length > 18 ? value.Substring(0, 8) + "…" + value.Substring(value.Length - 6) : value; }
        private void Import()
        {
            using (OpenFileDialog dialog = new OpenFileDialog { Filter = "ccusage JSON (*.json)|*.json", Title = "导入独立 ccusage 统计" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    imported = CcusageImport.ReadFile(dialog.FileName);
                    if (source.Items.Count == 2) source.Items.Add("ccusage JSON 导入");
                    source.SelectedIndex = 2; RenderReport();
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException || ex is FormatException)) throw;
                    MessageBox.Show(this, ex is FormatException ? ex.Message : "无法读取所选文件，请检查权限或稍后重试。", "导入未完成", MessageBoxButtons.OK, MessageBoxIcon.None);
                }
            }
        }
        private void Export()
        {
            using (SaveFileDialog dialog = new SaveFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", FileName = "codex-usage-" + DateTime.Today.ToString("yyyyMMdd") + ".csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try {
                    string csv = source.SelectedIndex == 0 ? "来源,服务端日期,账号Token总数\r\n" + string.Join("\r\n", visibleAccountDays.Select(d => "整个账号," + d.Date.ToString("yyyy-MM-dd") + "," + d.Tokens.ToString(CultureInfo.InvariantCulture)).ToArray()) + "\r\n"
                        : UsageReport.ToCsv(visibleRows, source.SelectedIndex == 2 ? "ccusage JSON 独立导入" : "本机 Codex", exportingNet);
                    File.WriteAllText(dialog.FileName, csv, new UTF8Encoding(true)); status.Text = "已导出当前清单。";
                }
                catch (IOException) { status.Text = "导出失败，文件可能正在使用。"; }
                catch (UnauthorizedAccessException) { status.Text = "导出失败，没有写入权限。"; }
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) {
                service.Changed -= ServiceChanged;
                if (bridge != null) { bridge.Codex.Changed -= ServiceChanged; bridge.UsageScopeChanged -= ScopeChanged; }
                hints.Dispose(); titleFont.Dispose(); summaryFont.Dispose(); compactSummaryFont.Dispose(); bodyFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
