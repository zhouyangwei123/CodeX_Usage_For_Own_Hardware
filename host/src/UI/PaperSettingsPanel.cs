using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using CodexToolsHost.Model;
using CodexToolsHost.Paper;

namespace CodexToolsHost.UI
{
    internal sealed class PaperSettingsPanel : UserControl
    {
        private const int EndOfDayPreview = 4, UnassignedNotePreview = 5;
        private readonly PaperSync _sync;
        private readonly AppConfig _config;
        private readonly ComboBox _page = Choice("paperPage", 200);
        private readonly ComboBox[] _slots = new ComboBox[PaperSlots.Count];
        private readonly PictureBox _preview = new PictureBox { Name = "paperPreview", Width = 202, Height = 202,
            BorderStyle = BorderStyle.FixedSingle, SizeMode = PictureBoxSizeMode.CenterImage, BackColor = Color.White,
            Margin = Padding.Empty };
        private readonly TextBox _note = Editor("paperNoteText", 512);
        private readonly TextBox _startup = Editor("startupText", 240);
        private readonly Label _status = new Label { AutoSize = true, Dock = DockStyle.Fill };
        private readonly Label _result = new Label { Name = "paperResult", AutoSize = true, Dock = DockStyle.Fill };
        private readonly Button _refresh = new Button { Text = "更新页面" };
        private readonly CheckBox _showQuotaReset = new CheckBox { Name = "paperShowQuotaReset", AutoSize = true,
            Text = "显示额度重置时刻", Margin = new Padding(0, 8, 0, 0) };
        private readonly Button _send = new Button();
        private readonly Button _preset = new Button { Text = "恢复预设文字" };
        private readonly CheckBox _eodEnabled = new CheckBox { Name = "paperEodEnabled", Text = "每小时自动更新", AutoSize = true };
        private readonly ComboBox _eodStyle = Choice("paperEodStyle", 132);
        private readonly CheckBox _eodOnLock = new CheckBox { Name = "paperEodOnLockOrShutdown", AutoSize = true,
            Text = "锁屏或关机时同步" };
        private readonly TextBox _eodSignoff = new TextBox { Name = "paperEodSignoff", Dock = DockStyle.Fill, MaxLength = 240 };
        private readonly Button _settle = new Button { Name = "paperEodSettle", Text = "立即同步统计启动页" };
        private readonly TextBox _qrPhone = new TextBox { Name = "paperQrPhone", Width = 172, MaxLength = AppConfig.PaperQrPhoneMaxLength };
        private readonly TableLayoutPanel _arrangement = Section();
        private readonly TableLayoutPanel _qrEditor = Fields();
        private readonly TableLayoutPanel _textEditor = Section();
        private readonly TableLayoutPanel _eodEditor = Section();
        private readonly Label _editorTitle = new Label { Font = PaperUiStyle.SectionFont, AutoSize = true };
        private readonly Label _editorHint = new Label { AutoSize = true, Dock = DockStyle.Fill };
        private readonly Timer _timer = new Timer { Interval = 1000 };
        private readonly Timer _qrSyncTimer = new Timer { Interval = 350 };
        private bool _working, _loadingStartup, _startupDirty;
        private PaperStartupState _lastStartupRead;
        private byte[] _previewPixels;

        public PaperSettingsPanel(PaperSync sync, AppConfig config)
        {
            _sync = sync;
            _config = config;
            Dock = DockStyle.Fill;
            Padding = new Padding(24, 18, 24, 16);
            AutoScroll = true;
            foreach (Button button in new[] { _send, _preset, _refresh, _settle }) PaperUiStyle.FitAction(button);

            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 222));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.Controls.Add(PaperUiStyle.Heading("墨水屏"), 0, 0);
            var refreshBar = Actions(_refresh);
            refreshBar.FlowDirection = FlowDirection.RightToLeft;
            layout.Controls.Add(refreshBar, 1, 0);

            var previewPane = Section();
            previewPane.Controls.Add(SectionTitle("屏幕预览"));
            _page.AccessibleName = "选择墨水屏预览页";
            _page.Margin = new Padding(0, 0, 0, 10);
            previewPane.Controls.Add(_page);
            previewPane.Controls.Add(_preview);
            _showQuotaReset.Checked = config.PaperShowQuotaReset;
            previewPane.Controls.Add(_showQuotaReset);
            layout.Controls.Add(previewPane, 0, 1);

            var editors = Section();
            BuildArrangement();
            BuildTextEditor();
            BuildEndOfDayEditor();
            editors.Controls.Add(_arrangement);
            _qrEditor.Margin = new Padding(0, 8, 0, 0);
            AddField(_qrEditor, "二维码手机号", _qrPhone, 0);
            editors.Controls.Add(_qrEditor);
            editors.Controls.Add(_textEditor);
            editors.Controls.Add(_eodEditor);
            layout.Controls.Add(editors, 1, 1);
            _status.Margin = new Padding(0, 16, 0, 3);
            layout.Controls.Add(_status, 0, 2);
            layout.SetColumnSpan(_status, 2);
            layout.Controls.Add(_result, 0, 3);
            layout.SetColumnSpan(_result, 2);
            Controls.Add(layout);
            PaperUiStyle.WrapLabel(_editorHint, _textEditor);
            PaperUiStyle.WrapLabel(_status, layout);
            PaperUiStyle.WrapLabel(_result, layout);

            var savedNote = sync == null ? null : sync.Note;
            _note.Text = savedNote == null ? "" : savedNote.Text;
            _startup.Text = EditorText(PaperRender.DefaultStartupText);
            _qrPhone.Text = config.PaperQrPhone;
            _qrPhone.TextChanged += delegate { UpdateQrPhone(); };
            _qrSyncTimer.Tick += delegate
            {
                _qrSyncTimer.Stop();
                if (_sync != null) _sync.QueueQrUpdate();
            };
            for (byte slot = 0; slot < PaperSlots.Count; slot++) _page.Items.Add(SlotLabel(slot));
            _page.Items.Add("启动页 · 自定义文字");
            _page.Items.Add("启动页 · 统计页");
            UpdateNotePreviewChoice();
            _page.SelectedIndexChanged += delegate { ShowSelectedPage(); };
            _showQuotaReset.CheckedChanged += delegate
            {
                _config.PaperShowQuotaReset = _showQuotaReset.Checked;
                UpdatePreview(true);
                SaveConfig();
                if (_sync != null) _sync.QueueQuotaUpdate();
            };
            _note.TextChanged += delegate { if (EditingNote) UpdatePreview(true); };
            _startup.TextChanged += delegate
            {
                if (!_loadingStartup) _startupDirty = true;
                if (EditingStartup) UpdatePreview(true);
            };
            _preset.Click += delegate { _startup.Text = EditorText(PaperRender.DefaultStartupText); };
            _refresh.Click += async delegate { await RefreshPagesAsync(); };
            _send.Click += async delegate { await SavePageAsync(); };
            _settle.Click += async delegate { await SettleAsync(); };
            _timer.Tick += delegate
            {
                if (!Visible) return;
                if (_sync == null) return;
                _sync.QueryStatus();
                if (EditingStartup)
                {
                    if (_sync.Startup == null) _sync.QueryStartup();
                    ReadStartup();
                }
                UpdateStatus();
                if (!EditingStartup && !EditingNote) UpdatePreview(false);
            };
            _page.SelectedIndex = 0;
            _timer.Start();
        }

        internal Button SyncAction { get { return _send; } }
        private bool EditingStartup { get { return _page.SelectedIndex == PaperClient.StartupPage; } }
        private bool EditingEndOfDay { get { return _page.SelectedIndex == EndOfDayPreview; } }
        private bool PreviewingSlot { get { return _page.SelectedIndex >= 0 && _page.SelectedIndex < PaperSlots.Count; } }
        private bool EditingNote { get { return _page.SelectedIndex == UnassignedNotePreview || PreviewingSlot &&
            PaperSlots.Resolve(_config, (byte)_page.SelectedIndex) == PaperSlotContent.Note; } }
        private bool EditingQr { get { return PreviewingSlot &&
            PaperSlots.Resolve(_config, (byte)_page.SelectedIndex) == PaperSlotContent.WeChatQr; } }

        internal void FocusStartupOrReceiptEditor()
        {
            _page.SelectedIndex = EndOfDayPreview;
            _page.Focus();
        }

        internal void FocusNoteEditor()
        {
            for (int slot = PaperSlots.Count - 1; slot >= 0; slot--)
                if (PaperSlots.Resolve(_config, (byte)slot) == PaperSlotContent.Note)
                {
                    _page.SelectedIndex = slot;
                    _note.Focus();
                    return;
                }
            _page.SelectedIndex = UnassignedNotePreview;
            _note.Focus();
        }

        private void BuildArrangement()
        {
            _arrangement.Controls.Add(SectionTitle("页面槽编排"));
            var fields = Fields();
            for (byte slot = 0; slot < PaperSlots.Count; slot++)
            {
                byte target = slot;
                var choice = _slots[slot] = Choice("paperSlot" + slot, 172);
                choice.Items.AddRange(PaperSlots.Choices());
                choice.SelectedIndex = (int)PaperSlots.Resolve(_config, slot);
                AddField(fields, "槽位 " + slot, choice, slot);
                choice.SelectedIndexChanged += delegate
                {
                    if (choice.SelectedIndex < 0) return;
                    _config.SetPaperSlot(target, PaperSlots.Id((PaperSlotContent)choice.SelectedIndex));
                    _page.Items[target] = SlotLabel(target);
                    UpdateNotePreviewChoice();
                    _page.SelectedIndex = target;
                    ShowSelectedPage();
                    SaveConfig();
                    if (_sync != null) _sync.QueueSlotUpdate(target);
                };
            }
            _arrangement.Controls.Add(fields);
        }

        private void BuildTextEditor()
        {
            _textEditor.Margin = new Padding(0, 8, 0, 0);
            _textEditor.Controls.Add(_editorTitle);
            _textEditor.Controls.Add(_editorHint);
            var input = new Panel { Dock = DockStyle.Fill, Height = 114 };
            input.Controls.Add(_note);
            input.Controls.Add(_startup);
            _textEditor.Controls.Add(input);
            _textEditor.Controls.Add(Actions(_send, _preset));
        }

        private void BuildEndOfDayEditor()
        {
            _eodEditor.Controls.Add(SectionTitle("统计启动页"));
            _eodEnabled.Checked = _config.PaperEodEnabled;
            _eodOnLock.Checked = _config.PaperEodOnLockOrShutdown;
            _eodStyle.Items.AddRange(new object[] { "工位小票", "极简日报" });
            _eodStyle.SelectedIndex = _config.PaperEodStyle == "daily" ? 1 : 0;
            _eodSignoff.Text = _config.PaperEodSignoff;
            _eodEditor.Controls.Add(_eodEnabled);
            var fields = Fields();
            AddField(fields, "风格", _eodStyle, 0);
            AddField(fields, "页脚文字", _eodSignoff, 1);
            _eodEditor.Controls.Add(fields);
            _eodEditor.Controls.Add(_eodOnLock);
            _eodEditor.Controls.Add(Actions(_settle));
            _eodEnabled.CheckedChanged += delegate { _config.PaperEodEnabled = _eodEnabled.Checked; SaveConfig(); };
            _eodOnLock.CheckedChanged += delegate { _config.PaperEodOnLockOrShutdown = _eodOnLock.Checked; SaveConfig(); };
            _eodStyle.SelectedIndexChanged += delegate
            {
                _config.PaperEodStyle = _eodStyle.SelectedIndex == 1 ? "daily" : "receipt";
                UpdatePreview(true);
                SaveConfig();
            };
            _eodSignoff.TextChanged += delegate
            {
                if (UpdatePreview(true, strictSignoff: true))
                {
                    _config.PaperEodSignoff = PaperRender.ValidateEndOfDaySignoff(_eodSignoff.Text);
                    SaveConfig();
                }
            };
        }

        private void UpdateNotePreviewChoice()
        {
            bool noNote = !_slots.Any(slot => slot.SelectedIndex == (int)PaperSlotContent.Note);
            if (noNote && _page.Items.Count == UnassignedNotePreview) _page.Items.Add("手动便签 · 桌面缓存");
            if (!noNote && _page.Items.Count > UnassignedNotePreview) _page.Items.RemoveAt(UnassignedNotePreview);
        }

        private string SlotLabel(byte slot) { return "槽位 " + slot + " · " + PaperSlots.Label(PaperSlots.Resolve(_config, slot)); }

        private void UpdateQrPhone()
        {
            string text = _qrPhone.Text;
            string filtered = AppConfig.FilterPaperQrPhone(text);
            if (text != filtered)
            {
                int caret = AppConfig.FilterPaperQrPhone(text.Substring(0, _qrPhone.SelectionStart)).Length;
                _qrPhone.Text = filtered;
                _qrPhone.SelectionStart = caret;
                return;
            }

            string phone = filtered.Trim();
            if (_config.PaperQrPhone == phone) return;
            _config.PaperQrPhone = phone;
            UpdatePreview(true);
            SaveConfig();
            _qrSyncTimer.Stop();
            _qrSyncTimer.Start();
        }

        private void ShowSelectedPage()
        {
            if (_page.SelectedIndex < 0) return;
            _arrangement.Visible = PreviewingSlot;
            _showQuotaReset.Visible = PreviewingSlot && PaperSlots.Resolve(_config, (byte)_page.SelectedIndex) == PaperSlotContent.QuotaDual;
            _textEditor.Visible = EditingNote || EditingStartup;
            _qrEditor.Visible = EditingQr;
            _note.Visible = EditingNote;
            _startup.Visible = _preset.Visible = EditingStartup;
            _eodEditor.Visible = EditingEndOfDay;
            _send.Text = EditingStartup ? "同步启动页" : _page.SelectedIndex == UnassignedNotePreview ? "保存便签" : "同步便签";
            _editorTitle.Text = EditingStartup ? "自定义启动页" : "便签";
            _editorHint.Text = EditingStartup ? "双击侧键调出，单击返回。" : "16 像素圆体 · 一页最多 5 行";
            if (EditingStartup && _sync != null)
            {
                _sync.QueryStartup();
                ReadStartup();
            }
            UpdatePreview(true, strictSignoff: EditingEndOfDay);
            UpdateStatus();
        }

        private void ReadStartup()
        {
            var saved = _sync.Startup;
            if (saved == null || _working || _startupDirty || saved == _lastStartupRead || _sync.IsRenderedStartup(saved)) return;
            _lastStartupRead = saved;
            _loadingStartup = true;
            try { _startup.Text = EditorText(saved.Text); }
            finally { _loadingStartup = false; }
        }

        private async Task RefreshPagesAsync()
        {
            if (_working || _sync == null || !_sync.IsReady) return;
            await RunActionAsync("正在更新页面…", async delegate
            {
                await _sync.RefreshAsync();
                return _sync.IsReady ? "页面已更新。" : "设备已断开。";
            });
        }

        private async Task SavePageAsync()
        {
            if (_working || _sync == null) return;
            bool startup = EditingStartup;
            bool localOnly = _page.SelectedIndex == UnassignedNotePreview;
            if (!(startup ? _sync.IsStartupReady : localOnly || _sync.IsReady)) return;
            await RunActionAsync(startup ? "正在同步启动页…" : "正在保存便签…", async delegate
            {
                if (startup)
                {
                    await _sync.SyncStartupAsync(_startup.Text);
                    _startupDirty = false;
                    _lastStartupRead = _sync.Startup;
                    return "启动页已保存到设备。";
                }
                bool cached = await _sync.SyncNoteAsync(_note.Text);
                if (localOnly) return cached ? "便签已保存到桌面。" : "无法写入桌面缓存。";
                return cached ? "便签已同步到设备并保存到桌面。" : "便签已同步到设备。写入桌面缓存失败。";
            });
        }

        private async Task SettleAsync()
        {
            if (_working || _sync == null || !_sync.IsStartupReady || !UpdatePreview(true, strictSignoff: true)) return;
            await RunActionAsync("正在同步统计启动页…", async delegate
            {
                return await _sync.SyncEndOfDayAsync(_eodSignoff.Text) ? "统计启动页已同步。" : "今日暂无可同步的 Token 统计数据。";
            });
        }

        private async Task RunActionAsync(string progress, Func<Task<string>> action)
        {
            _working = true;
            _result.Text = progress;
            UpdateStatus();
            try
            {
                string result = await action();
                if (IsDisposed) return;
                UpdatePreview(false);
                _result.Text = result;
            }
            catch (Exception ex)
            {
                if (!IsDisposed) _result.Text = ex is ArgumentException || ex is IOException ? ex.Message : "同步失败，请重试。";
            }
            finally
            {
                _working = false;
                if (!IsDisposed) UpdateStatus();
            }
        }

        private bool UpdatePreview(bool clearResult, bool strictSignoff = false)
        {
            if (_page.SelectedIndex < 0) return false;
            var now = DateTimeOffset.Now;
            try
            {
                byte[] pixels;
                if (EditingStartup) pixels = PaperRender.Startup(_startup.Text);
                else if (EditingEndOfDay)
                {
                    string signoff = strictSignoff ? PaperRender.ValidateEndOfDaySignoff(_eodSignoff.Text) : _config.PaperEodSignoff;
                    var summary = PaperRender.SummarizeDay(_sync == null ? null : _sync.Usage,
                        _sync == null ? null : _sync.CodexQuota, _sync == null ? null : _sync.AntigravityQuota, now, signoff);
                    pixels = PaperRender.EndOfDayStartup(summary, AppConfig.NormalizePaperEodStyle(_config.PaperEodStyle));
                }
                else if (EditingNote)
                {
                    var saved = _sync == null ? null : _sync.Note;
                    pixels = saved != null && saved.Text == _note.Text ? saved.Frame.Pixels : PaperRender.Note(_note.Text, now, false);
                }
                else if (_sync != null) pixels = _sync.Render((byte)_page.SelectedIndex, null, now);
                else pixels = PaperSlots.Render(PaperSlots.Resolve(_config, (byte)_page.SelectedIndex),
                    null, null, null, null, now, _config.PaperShowQuotaReset, _config.PaperEodSignoff, _config.PaperQrPhone);

                if (_previewPixels == null || !_previewPixels.SequenceEqual(pixels))
                {
                    var old = _preview.Image;
                    _preview.Image = PaperRender.Preview(pixels);
                    _previewPixels = pixels;
                    if (old != null) old.Dispose();
                }
                if (clearResult && !_working) _result.Text = "";
                return true;
            }
            catch (ArgumentException ex) { _result.Text = ex.Message; return false; }
        }

        private void UpdateStatus()
        {
            bool ready = _sync != null && _sync.IsReady;
            bool startupReady = ready && _sync.IsStartupReady;
            _refresh.Enabled = ready && !_working;
            _send.Enabled = !_working && (EditingStartup ? startupReady : ready || _sync != null && _page.SelectedIndex == UnassignedNotePreview);
            _settle.Enabled = startupReady && !_working;
            _preset.Enabled = !_working;
            _arrangement.Enabled = !_working;
            _startup.ReadOnly = _note.ReadOnly = _working;
            _eodSignoff.ReadOnly = _working;
            _eodStyle.Enabled = !_working;
            var state = ready ? _sync.Status : null;
            _status.Text = !ready ? "等待连接 R0.2" :
                state == null ? "R0.2 已连接 · 每 3 分钟更新动态页面" :
                state.DisplayFault ? "屏幕刷新失败。请用侧键切页重试。" :
                "设备当前页 · " + (state.Selected < PaperSlots.Count ? SlotLabel(state.Selected) : "启动页") +
                    (state.Rendered != state.Selected ? " · 刷新中" : "");
            if (ready && _sync.LastStatisticsSync.HasValue)
                _status.Text += "    最近同步 " + _sync.LastStatisticsSync.Value.ToString("HH:mm");
            if ((EditingStartup || EditingEndOfDay) && ready && !startupReady)
                _status.Text = "升级到 R0.2 固件 0.5 后可同步启动页。";
        }

        private void SaveConfig()
        {
            try { _config.Save(); }
            catch (IOException) { _result.Text = "无法保存墨水屏设置。"; }
            catch (UnauthorizedAccessException) { _result.Text = "无法保存墨水屏设置。"; }
        }

        private static string EditorText(string text) { return text.Replace("\n", "\r\n"); }

        private static ComboBox Choice(string name, int width)
        {
            return new ComboBox { Name = name, Width = width, DropDownStyle = ComboBoxStyle.DropDownList };
        }

        private static TextBox Editor(string name, int maxLength)
        {
            return new TextBox { Name = name, AcceptsReturn = true, Multiline = true, MaxLength = maxLength,
                Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
        }

        private static TableLayoutPanel Section()
        {
            return new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
        }

        private static Label SectionTitle(string title)
        {
            return new Label { Text = title, Font = PaperUiStyle.SectionFont, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        }

        private static TableLayoutPanel Fields()
        {
            var fields = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return fields;
        }

        private static void AddField(TableLayoutPanel fields, string label, Control control, int row)
        {
            control.AccessibleName = label;
            fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            fields.Controls.Add(control, 1, row);
        }

        private static FlowLayoutPanel Actions(params Control[] buttons)
        {
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
            actions.Controls.AddRange(buttons);
            return actions;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _qrSyncTimer.Dispose();
                if (_preview.Image != null) _preview.Image.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
