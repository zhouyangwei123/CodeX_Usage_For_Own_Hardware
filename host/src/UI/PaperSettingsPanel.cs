using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using CodexToolsHost.Paper;

namespace CodexToolsHost.UI
{
    internal sealed class PaperSettingsPanel : UserControl
    {
        private static readonly string[] PageNames = { "额度", "用量曲线", "便签", "启动页" };
        private readonly PaperSync _sync;
        private readonly ComboBox _page = new ComboBox { Name = "paperPage", DropDownStyle = ComboBoxStyle.DropDownList, Width = 135 };
        private readonly PictureBox _preview = new PictureBox { Width = 202, Height = 202, BorderStyle = BorderStyle.FixedSingle,
            SizeMode = PictureBoxSizeMode.CenterImage, BackColor = Color.White, Margin = Padding.Empty };
        private readonly TextBox _note = new TextBox { AcceptsReturn = true, Multiline = true, MaxLength = 512,
            Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
        private readonly TextBox _startup = new TextBox { Name = "startupText", AcceptsReturn = true, Multiline = true,
            MaxLength = 240, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
        private readonly Label _editorTitle = new Label { Dock = DockStyle.Fill, Font = PaperUiStyle.SectionFont, AutoSize = true };
        private readonly Label _editorHint = new Label { Dock = DockStyle.Fill, AutoSize = true };
        private readonly Label _status = new Label { AutoSize = true, Dock = DockStyle.Fill };
        private readonly Label _result = new Label { AutoSize = true, Dock = DockStyle.Fill };
        private readonly Button _refresh = new Button { AutoSize = true, Text = "更新额度与曲线" };
        private readonly Button _send = new Button { AutoSize = true, Text = "同步便签" };
        private readonly Button _preset = new Button { AutoSize = true, Text = "恢复预设文字" };
        private readonly Timer _timer = new Timer { Interval = 1000 };
        private bool _working, _loadingStartup, _startupDirty;
        private PaperStartupState _lastStartupRead;
        private DateTimeOffset? _previewStatisticsSync;

        public PaperSettingsPanel(PaperSync sync)
        {
            _sync = sync;
            Dock = DockStyle.Fill;
            Padding = new Padding(24, 18, 24, 16);
            AutoScroll = true;
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 232));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (Button button in new[] { _send, _preset, _refresh }) PaperUiStyle.FitAction(button);
            var heading = PaperUiStyle.Heading("墨水屏");
            layout.Controls.Add(heading, 0, 0);
            var refreshBar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
                FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
            refreshBar.Controls.Add(_refresh);
            layout.Controls.Add(refreshBar, 1, 0);

            var previewPane = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
            previewPane.Controls.Add(new Label { Text = "屏幕预览", Font = PaperUiStyle.SectionFont, AutoSize = true,
                Margin = new Padding(0, 0, 0, 6) });
            _page.AccessibleName = "选择墨水屏预览页";
            _page.Margin = new Padding(0, 0, 0, 10);
            previewPane.Controls.Add(_page);
            previewPane.Controls.Add(_preview);
            layout.Controls.Add(previewPane, 0, 1);

            var editor = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, RowCount = 4, ColumnCount = 1 };
            editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            editor.RowStyles.Add(new RowStyle(SizeType.Absolute, 169));
            editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _editorTitle.Margin = new Padding(0, 0, 0, 6);
            _editorHint.Margin = new Padding(0, 0, 0, 8);
            editor.Controls.Add(_editorTitle, 0, 0);
            editor.Controls.Add(_editorHint, 0, 1);
            var input = new Panel { Dock = DockStyle.Fill };
            input.Controls.Add(_note);
            input.Controls.Add(_startup);
            editor.Controls.Add(input, 0, 2);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 7, 0, 0) };
            actions.Controls.Add(_send);
            actions.Controls.Add(_preset);
            editor.Controls.Add(actions, 0, 3);
            layout.Controls.Add(editor, 1, 1);
            _status.Margin = new Padding(0, 16, 0, 3);
            layout.Controls.Add(_status, 0, 2);
            layout.SetColumnSpan(_status, 2);
            layout.Controls.Add(_result, 0, 3);
            layout.SetColumnSpan(_result, 2);
            Controls.Add(layout);
            PaperUiStyle.WrapLabel(_editorHint, editor);
            PaperUiStyle.WrapLabel(_status, layout);
            PaperUiStyle.WrapLabel(_result, layout);

            var savedNote = sync == null ? null : sync.Note;
            _note.Text = savedNote == null ? "" : savedNote.Text;
            _startup.Text = EditorText(PaperRender.DefaultStartupText);
            _page.Items.AddRange(PageNames);
            _page.SelectedIndexChanged += delegate
            {
                bool startup = EditingStartup;
                _note.Visible = !startup;
                _startup.Visible = _preset.Visible = startup;
                _send.Text = startup ? "同步启动页" : "同步便签";
                _editorTitle.Text = startup ? "启动页" : "便签";
                _editorHint.Text = startup ? "双击侧键调出，单击返回。" : "16 像素圆体 · 一页最多 5 行";
                if (startup && _sync != null)
                {
                    _sync.QueryStartup();
                    ReadStartup();
                }
                UpdatePreview(true);
                UpdateStatus();
            };
            _note.TextChanged += delegate
            {
                if (_page.SelectedIndex != 2) _page.SelectedIndex = 2;
                else UpdatePreview(true);
            };
            _startup.TextChanged += delegate
            {
                if (!_loadingStartup) _startupDirty = true;
                if (EditingStartup) UpdatePreview(true);
            };
            _preset.Click += delegate { _startup.Text = EditorText(PaperRender.DefaultStartupText); };
            _refresh.Click += async delegate { await RefreshStatisticsAsync(); };
            _send.Click += async delegate { await SavePageAsync(); };
            _timer.Tick += delegate
            {
                if (!Visible || _sync == null) return;
                _sync.QueryStatus();
                if (EditingStartup)
                {
                    if (_sync.Startup == null) _sync.QueryStartup();
                    ReadStartup();
                }
                UpdateStatus();
                if (_page.SelectedIndex < 2 && _previewStatisticsSync != _sync.LastStatisticsSync)
                    UpdatePreview(false);
            };
            _timer.Start();
            _page.SelectedIndex = 0;
            UpdateStatus();
        }

        internal Button SyncAction { get { return _send; } }
        private bool EditingStartup { get { return _page.SelectedIndex == PaperClient.StartupPage; } }

        internal void FocusNoteEditor()
        {
            _page.SelectedIndex = 2;
            _note.Focus();
        }

        private static string EditorText(string text) { return text.Replace("\n", "\r\n"); }

        private void ReadStartup()
        {
            var saved = _sync.Startup;
            if (saved == null || _working || _startupDirty || saved == _lastStartupRead) return;
            _lastStartupRead = saved;
            _loadingStartup = true;
            try { _startup.Text = EditorText(saved.Text); }
            finally { _loadingStartup = false; }
        }

        private async System.Threading.Tasks.Task RefreshStatisticsAsync()
        {
            if (_working || _sync == null || !_sync.IsReady) return;
            _working = true;
            UpdateStatus();
            _result.Text = "正在更新额度和用量曲线…";
            try
            {
                await _sync.RefreshAsync();
                if (!IsDisposed)
                {
                    _result.Text = _sync.IsReady ? "额度与曲线已发送。" : "设备已断开。";
                    UpdatePreview(false);
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                    _result.Text = ex is ArgumentException || ex is IOException ? ex.Message : "同步失败，请重试。";
            }
            finally
            {
                _working = false;
                if (!IsDisposed) UpdateStatus();
            }
        }

        private async System.Threading.Tasks.Task SavePageAsync()
        {
            bool startup = EditingStartup;
            if (_working || _sync == null || !(startup ? _sync.IsStartupReady : _sync.IsReady)) return;
            _working = true;
            _startup.ReadOnly = startup;
            UpdateStatus();
            _result.Text = startup ? "正在同步启动页…" : "正在同步便签…";
            try
            {
                if (startup)
                {
                    await _sync.SyncStartupAsync(_startup.Text);
                    _startupDirty = false;
                    _lastStartupRead = _sync.Startup;
                    if (!IsDisposed) _result.Text = "启动页已保存到设备。";
                }
                else
                {
                    _page.SelectedIndex = 2;
                    bool cached = await _sync.SyncNoteAsync(_note.Text);
                    if (!IsDisposed)
                        _result.Text = cached ? "便签已保存到设备和桌面。"
                            : "便签已保存到设备。写入桌面缓存失败。";
                }
                if (!IsDisposed) UpdatePreview(false);
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                    _result.Text = ex is ArgumentException || ex is IOException ? ex.Message : "同步失败，请重试。";
            }
            finally
            {
                _working = false;
                if (!IsDisposed)
                {
                    _startup.ReadOnly = false;
                    UpdateStatus();
                }
            }
        }

        private void UpdatePreview(bool message)
        {
            if (_page.SelectedIndex < 0) return;
            var now = DateTimeOffset.Now;
            try
            {
                byte[] bitmap;
                if (EditingStartup) bitmap = PaperRender.Startup(_startup.Text);
                else if (_page.SelectedIndex == 2)
                {
                    var saved = _sync == null ? null : _sync.Note;
                    bitmap = saved != null && saved.Text == _note.Text
                        ? saved.Frame.Pixels : PaperRender.Note(_note.Text, now);
                }
                else if (_sync != null)
                {
                    bitmap = _sync.Render((byte)_page.SelectedIndex, null, now);
                    _previewStatisticsSync = _sync.LastStatisticsSync;
                }
                else if (_page.SelectedIndex == 0)
                    bitmap = PaperRender.Quota(null, now);
                else
                    bitmap = PaperRender.Curve(null, now);
                var old = _preview.Image;
                _preview.Image = PaperRender.Preview(bitmap);
                if (old != null) old.Dispose();
                if (message && !_working) _result.Text = "";
            }
            catch (ArgumentException ex) { _result.Text = ex.Message; }
        }

        private void UpdateStatus()
        {
            bool ready = _sync != null && _sync.IsReady;
            _refresh.Enabled = ready && !_working;
            _send.Enabled = !_working && (EditingStartup ? _sync != null && _sync.IsStartupReady : ready);
            _preset.Enabled = !_working;
            var state = ready ? _sync.Status : null;
            _status.Text = !ready ? "等待连接 R0.2" :
                state == null ? "R0.2 已连接 · 额度和曲线每 3 分钟更新" :
                state.DisplayFault ? "屏幕刷新失败。请用侧键切页重试。" :
                state.Selected < PageNames.Length
                    ? "设备当前页 · " + PageNames[state.Selected] + (state.Rendered != state.Selected ? " · 刷新中" : "")
                    : "R0.2 已连接";
            if (ready && _sync.LastStatisticsSync.HasValue)
                _status.Text += "    额度与曲线最近发送 " + _sync.LastStatisticsSync.Value.ToString("HH:mm");
            if (EditingStartup && ready && !_sync.IsStartupReady)
                _status.Text = "升级到 R0.2 固件 0.5 后可同步启动页。";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                if (_preview.Image != null) _preview.Image.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
