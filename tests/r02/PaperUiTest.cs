using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using CodexToolsHost.Core;
using CodexToolsHost.Model;
using CodexToolsHost.Paper;
using CodexToolsHost.Quota;
using CodexToolsHost.UI;
using CodexToolsHost.Updates;
using CodexToolsHost.Usage;

internal static class PaperUiTest
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string AgyAutoUpdateVariable = "AGY_CLI_DISABLE_AUTO_UPDATE";

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(IntPtr desktop);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);

    private static object CreateInternal(Type type, params object[] args)
    {
        return Activator.CreateInstance(type, Instance, null, args, null);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--probe-agy-update-env")
        {
            Console.WriteLine(Environment.GetEnvironmentVariable(AgyAutoUpdateVariable));
            return 0;
        }
        try { return RunOnPrivateDesktop(args); }
        catch (Exception error)
        {
            var cause = error.GetBaseException();
            Console.Error.WriteLine(cause.GetType().Name + ": " + cause.Message);
            Console.Error.WriteLine(cause.StackTrace);
            return 1;
        }
    }

    private static int RunOnPrivateDesktop(string[] args)
    {
        IntPtr desktop = CreateDesktop("CodeXPaperTests-" + Guid.NewGuid().ToString("N"),
            IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception();
        try
        {
            int result = 1;
            Exception failure = null;
            var worker = new System.Threading.Thread(delegate()
            {
                try
                {
                    if (!SetThreadDesktop(desktop)) throw new Win32Exception();
                    result = Run(args);
                }
                catch (Exception error) { failure = error; }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(System.Threading.ApartmentState.STA);
            worker.Start();
            var deadline = Stopwatch.StartNew();
            while (worker.IsAlive && deadline.ElapsedMilliseconds < 25000)
            {
                Application.DoEvents();
                worker.Join(10);
            }
            if (worker.IsAlive) throw new TimeoutException("Private desktop UI tests did not finish");
            if (failure != null) throw failure;
            return result;
        }
        finally { CloseDesktop(desktop); }
    }

    private static int Run(string[] args)
    {
        CheckGeminiProcessEnvironment();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        byte[] pixels = PaperRender.Note("固定便签", new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.FromHours(8)));
        CheckPaperQuotaFooter(pixels, args[0]);
        string profile = Path.Combine(args[0], "fixture-config-" + Guid.NewGuid().ToString("N"));
        var config = AppConfig.LoadR02(profile);
        if (config.SerialPort != "auto") throw new Exception("New R0.2 configuration must auto-discover the board");
        if (config.QuotaHudStyle != "pixel" || !config.PaperShowQuotaReset)
            throw new Exception("New R0.2 profiles must default to pixel style and visible quota resets");
        File.WriteAllText(config.ConfigPath, "{\"configVersion\":11,\"quotaHudStyle\":\"glass\",\"quotaHudX\":37}");
        config = AppConfig.LoadR02(profile);
        if (config.QuotaHudStyle != "pixel" || config.QuotaHudX != 37 || !config.NeedsSave)
        {
            Console.Error.WriteLine("Existing R0.2 glass profile was not migrated to the pixel baseline");
            return 1;
        }
        config.Save();
        config.QuotaHudStyle = "glass";
        config.Save();
        if (AppConfig.LoadR02(profile).QuotaHudStyle != "glass")
            throw new Exception("An explicit glass choice after migration must be preserved");
        config.QuotaHudStyle = "pixel";
        config.UsageDisplayScope = "account";
        using (var bridge = new BridgeService(config, true))
        using (var usage = LayoutUsage(profile))
        using (var updates = new ReleaseUpdateService(new Version(0, 6, 9), Path.Combine(profile, "updates"), true))
        using (var sync = new PaperSync(bridge, usage, profile, config, null))
        using (var form = new SettingsForm(config, bridge, usage, updates, sync))
        {
            SetQuotaExample(bridge);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-24000, -24000);
            form.Show();
            var tabs = (TabControl)typeof(SettingsForm).GetField("_tabs",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
            if (!tabs.TabPages.Cast<TabPage>().Any(page => page.Text == "墨水屏") ||
                tabs.TabPages.Cast<TabPage>().Any(page => page.Text == "按键与旋钮" || page.Text == "显示与灯效"))
                throw new Exception("Unexpected R0.2 navigation");
            tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(page => page.Text == "桌面浮窗");
            var style = form.Controls.Find("hudStyle", true).OfType<ComboBox>().Single();
            if ((string)style.SelectedItem != "像素风" || !style.Items.Contains("同步墨水屏"))
                throw new Exception("The R0.2 desktop style selector lost pixel or paper");
            var scale = form.Controls.Find("hudScale", true).OfType<NumericUpDown>().Single();
            if (scale.Minimum != 40 || scale.Maximum != 125 || scale.Increment != 5)
                throw new Exception("Ordinary desktop size range or step differs");
            scale.Value = 55;
            style.SelectedItem = "同步墨水屏";
            var paperPage = form.Controls.Find("hudPaperPage", true).OfType<ComboBox>().Single();
            if ((string)paperPage.SelectedItem != "固定便签") throw new Exception("The mirror must default to a fixed note");
            var paperSize = form.Controls.Find("hudPaperSize", true).OfType<NumericUpDown>().Single();
            if (paperSize.Minimum != 200 || paperSize.Maximum != 400 || paperSize.Increment != 10 || paperSize.Value != 200)
                throw new Exception("The paper desktop size must start at the native resolution");
            paperSize.Value = 270;
            paperPage.SelectedItem = "跟随设备";
            form.Controls.Find("applyHudAppearance", true).OfType<Button>().Single().PerformClick();
            config = AppConfig.LoadR02(profile);
            if (config.QuotaHudStyle != "paper" || !config.PaperHudFollowBoard ||
                config.PaperHudSizePixels != 270 || config.QuotaHudScalePercent != 55)
                throw new Exception("The mirror preferences or independent sizes were not saved");
            tabs.SelectedIndex = 1;
            Application.DoEvents();
            var paperSelector = form.Controls.Find("paperPage", true).OfType<ComboBox>().Single();
            CheckStatisticsPreview(form, paperSelector, bridge, usage, profile);
            CheckStage2Controls(form, paperSelector, usage, profile, args[0]);
            CheckEmbeddedSlotControls(form, paperSelector, usage, bridge, profile);
            using (var preview = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(preview, new Rectangle(Point.Empty, form.Size));
                preview.Save(Path.Combine(args[0], "winforms-paper.png"), ImageFormat.Png);
            }
            paperSelector.SelectedIndex = PaperClient.StartupPage;
            var startupText = form.Controls.Find("startupText", true).OfType<TextBox>().Single();
            if (!startupText.Visible || !startupText.Text.StartsWith("Let us go then, you and I,"))
                throw new Exception("The startup page editor did not show its default");
            Application.DoEvents();
            using (var preview = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(preview, new Rectangle(Point.Empty, form.Size));
                preview.Save(Path.Combine(args[0], "winforms-startup.png"), ImageFormat.Png);
            }
            startupText.Text = "午后继续向前";
            paperSelector.SelectedIndex = 2;
            if (startupText.Visible) throw new Exception("The startup editor was visible on the note page");
            paperSelector.SelectedIndex = PaperClient.StartupPage;
            if (!startupText.Visible || startupText.Text != "午后继续向前")
                throw new Exception("Switching between paper pages lost the startup draft");
            Console.WriteLine("PASS startup settings preview, default text and draft persistence across tabs");
            tabs.SelectedIndex = 4;
            var details = (TabControl)typeof(SettingsForm).GetField("_diagnosticsSections",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
            details.SelectedTab = details.TabPages.Cast<TabPage>().Single(page => page.Text == "设备固件升级");
            var firmware = details.SelectedTab.Controls.Cast<Control>().OfType<FirmwareUpdatePanel>().Single();
            var busy = typeof(FirmwareUpdatePanel).GetField("_busy", BindingFlags.Instance | BindingFlags.NonPublic);
            Application.DoEvents();
            using (var preview = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(preview, new Rectangle(Point.Empty, form.Size));
                preview.Save(Path.Combine(args[0], "winforms-firmware.png"), ImageFormat.Png);
            }
            busy.SetValue(firmware, true);
            var upgradeGuard = typeof(SettingsForm).GetProperty("FirmwareUpgradeInProgress",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (!(bool)upgradeGuard.GetValue(form, null)) throw new Exception("Tray cannot see active upgrade");
            form.Close();
            if (form.IsDisposed) throw new Exception("Upgrade did not protect the settings window from closing");
            busy.SetValue(firmware, false);
            CheckSettingsPages(form, tabs, args[0]);
            form.Close();
        }
        CheckDesktop(config, pixels, args[0]);
        Console.WriteLine("PASS R0.2 configuration migration, independent sizes, two native panels, and upgrade close guard");
        return 0;
    }

    private static void CheckStatisticsPreview(SettingsForm form, ComboBox pages, BridgeService bridge,
        LocalUsageService usage, string profile)
    {
        var toggle = form.Controls.Find("paperShowQuotaReset", true).OfType<CheckBox>().Single();
        var preview = Descendants(pages.Parent).OfType<PictureBox>().Single();
        if (!toggle.Visible || !toggle.Checked) throw new Exception("The quota preview must expose the saved reset option");
        toggle.Checked = false;
        using (Bitmap expected = PaperRender.Preview(PaperRender.QuotaDual(bridge.Codex.Quota, null, DateTimeOffset.Now, false, usage.Report)))
            CheckPreviewPixels((Bitmap)preview.Image, expected);
        if (AppConfig.LoadR02(profile).PaperShowQuotaReset) throw new Exception("The quota reset option did not persist");
        pages.SelectedIndex = 1;
        if (toggle.Visible) throw new Exception("The reset option belongs only to the quota preview");
        using (Bitmap expected = PaperRender.Preview(PaperRender.Heatmap(usage.Report, DateTimeOffset.Now)))
            CheckPreviewPixels((Bitmap)preview.Image, expected);
        pages.SelectedIndex = 0;
        toggle.Checked = true;
        Console.WriteLine("PASS reset visibility updates the live 200 px preview and saved profile, and Page 1 previews the heatmap");
    }

    private static void CheckEmbeddedSlotControls(SettingsForm form, ComboBox pages, LocalUsageService usage,
        BridgeService bridge, string profile)
    {
        string[] removed = { "paperHttpEnabled", "paperHttpPort", "paperHttpCopyToken", "paperHttpCopyExample",
            "paperImageMode", "paperChooseImage" };
        if (removed.Any(name => form.Controls.Find(name, true).Length != 0))
            throw new Exception("Retired push or import controls are still in the paper settings");
        var slot = form.Controls.Find("paperSlot2", true).OfType<ComboBox>().Single();
        var preview = form.Controls.Find("paperPreview", true).OfType<PictureBox>().Single();
        var phone = form.Controls.Find("paperQrPhone", true).OfType<TextBox>().Single();
        if (phone.Visible || phone.MaxLength != 20 || phone.AccessibleName != "二维码手机号")
            throw new Exception("The phone input belongs only to a WeChat QR slot and limits its length");
        slot.SelectedItem = "微信二维码";
        if (pages.SelectedIndex != 2 || !phone.Visible || AppConfig.LoadR02(profile).PaperSlot2 != "wechat_qr")
            throw new Exception("The QR assignment must persist and show its preview and phone input");
        phone.Text = "138-0000a-0000";
        const string sanitized = "138-0000-0000";
        if (phone.Text != sanitized || AppConfig.LoadR02(profile).PaperQrPhone != sanitized)
            throw new Exception("The edited phone is filtered and saved immediately");
        using (var expected = PaperRender.Preview(PaperRender.WeChatQr(sanitized, DateTimeOffset.Now)))
            CheckPreviewPixels((Bitmap)preview.Image, expected);
        phone.Clear();
        using (var expected = PaperRender.Preview(PaperRender.WeChatQr()))
            CheckPreviewPixels((Bitmap)preview.Image, expected);

        slot.SelectedItem = "今日统计小票";
        var saved = AppConfig.LoadR02(profile);
        if (pages.SelectedIndex != 2 || phone.Visible || saved.PaperSlot2 != "eod_receipt" || saved.PaperEodStyle != "daily")
            throw new Exception("The receipt slot must persist independently of the startup style");
        var now = DateTimeOffset.Now;
        var summarize = typeof(PaperRender).GetMethod("SummarizeDay", BindingFlags.Static | BindingFlags.NonPublic);
        var summary = (EndOfDaySummary)summarize.Invoke(null,
            new object[] { usage.Report, bridge.Codex.Quota, null, now, saved.PaperEodSignoff });
        using (var expected = PaperRender.Preview(PaperRender.EndOfDayStartup(summary, "receipt")))
            CheckPreviewPixels((Bitmap)preview.Image, expected);
        slot.SelectedItem = "手动便签";
        pages.SelectedIndex = 0;
        Console.WriteLine("PASS QR editor filters and persists input, redraws the 200 px preview, and appears only on QR slots");
    }

    private static void CheckPreviewPixels(Bitmap actual, Bitmap expected)
    {
        if (actual.Size != expected.Size) throw new Exception("Preview must use native dimensions");
        for (int y = 0; y < actual.Height; y++)
            for (int x = 0; x < actual.Width; x++)
                if (actual.GetPixel(x, y) != expected.GetPixel(x, y))
                    throw new Exception("Settings preview differs from the paper renderer");
    }

    private static void CheckStage2Controls(SettingsForm form, ComboBox pages, LocalUsageService usage, string profile, string output)
    {
        var slots = Enumerable.Range(0, 3).Select(slot => form.Controls.Find("paperSlot" + slot, true).OfType<ComboBox>().Single()).ToArray();
        string[] choices = { "双平台额度", "70 天热力图", "24 小时热力图", "微信二维码", "今日统计小票", "手动便签", "Codex 用量明细" };
        if (slots.Any(slot => !slot.Visible || !slot.Items.Cast<string>().SequenceEqual(choices)) ||
            !slots.Select(slot => (string)slot.SelectedItem).SequenceEqual(new[] { choices[0], choices[1], choices[5] }))
            throw new Exception("Configured slot controls must offer the seven components and display their defaults");
        var preview = form.Controls.Find("paperPreview", true).OfType<PictureBox>().Single();
        slots[2].SelectedItem = "Codex 用量明细";
        if (pages.SelectedIndex != 2 || AppConfig.LoadR02(profile).PaperSlot2 != "token_detail")
            throw new Exception("Missing token detail assignment");
        using (Bitmap expected = PaperRender.Preview(PaperRender.TokenDetail(usage.Report, DateTimeOffset.Now)))
            CheckPreviewPixels((Bitmap)preview.Image, expected);
        slots[2].SelectedItem = "24 小时热力图";
        if (pages.SelectedIndex != 2 || AppConfig.LoadR02(profile).PaperSlot2 != "heatmap_24h")
            throw new Exception("Changing Page 2 must select its preview and persist the assignment");
        using (Bitmap expected = PaperRender.Preview(PaperRender.Heatmap(usage.Report, DateTimeOffset.Now, "24h")))
            CheckPreviewPixels((Bitmap)preview.Image, expected);
        var note = form.Controls.Find("paperNoteText", true).OfType<TextBox>().Single();
        var autoNumber = form.Controls.Find("paperNoteAutoNumber", true).OfType<CheckBox>().Single();
        if (note.Visible || autoNumber.Visible || pages.Items.Count != 6)
            throw new Exception("The note draft must have its own preview when no slot is assigned to notes");
        slots[1].SelectedItem = "手动便签";
        if (pages.SelectedIndex != 1 || !note.Visible || !autoNumber.Visible || !autoNumber.Checked || pages.Items.Count != 5)
            throw new Exception("The note editor must move to the assigned slot and default auto-numbering on");
        autoNumber.Checked = false;
        if (AppConfig.LoadR02(profile).PaperNoteAutoNumber)
            throw new Exception("Toggling note auto-numbering did not persist");
        autoNumber.Checked = true;
        slots[2].SelectedItem = "手动便签";
        slots[1].SelectedItem = "70 天热力图";

        pages.SelectedIndex = 4;
        var enabled = form.Controls.Find("paperEodEnabled", true).OfType<CheckBox>().Single();
        var onLock = form.Controls.Find("paperEodOnLockOrShutdown", true).OfType<CheckBox>().Single();
        var style = form.Controls.Find("paperEodStyle", true).OfType<ComboBox>().Single();
        var signoff = form.Controls.Find("paperEodSignoff", true).OfType<TextBox>().Single();
        var settle = form.Controls.Find("paperEodSettle", true).OfType<Button>().Single();
        if (!enabled.Visible || !enabled.Checked || !onLock.Checked || style.SelectedIndex != 0 ||
            signoff.Text != EndOfDaySummary.DefaultSignoff || !settle.Visible || settle.Enabled ||
            (string)pages.SelectedItem != "启动页 · 统计页" || enabled.Text != "每小时自动更新" || onLock.Text != "锁屏或关机时同步" ||
            settle.Text != "立即同步统计启动页" || form.Controls.Find("paperEodTriggerTime", true).Length != 0)
            throw new Exception("Statistics options must show the hourly schedule, current labels and the offline action");
        var receipt = preview.Image;
        style.SelectedIndex = 1;
        if (ReferenceEquals(preview.Image, receipt) || preview.Image.Size != new Size(200, 200))
            throw new Exception("Style changes must update the native-resolution startup preview");
        enabled.Checked = onLock.Checked = false;
        signoff.Text = "明日继续";
        var validPreview = preview.Image;
        signoff.Text = "\U0001f642";
        var saved = AppConfig.LoadR02(profile);
        if (saved.PaperEodEnabled || saved.PaperEodOnLockOrShutdown || saved.PaperEodStyle != "daily" ||
            saved.PaperEodSignoff != "明日继续" || !ReferenceEquals(preview.Image, validPreview) ||
            !form.Controls.Find("paperResult", true).OfType<Label>().Single().Text.Contains("不支持"))
            throw new Exception("Statistics editors must persist valid values and retain the last valid preview on a bad signoff");
        signoff.Text = "明日继续";
        form.Size = form.MinimumSize;
        CheckVisibleActions(form, output, "paper-end-of-day");
        using (var image = new Bitmap(form.Width, form.Height))
        {
            Application.DoEvents();
            form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
            image.Save(Path.Combine(output, "winforms-end-of-day.png"), ImageFormat.Png);
        }
        pages.SelectedIndex = 0;
        Console.WriteLine("PASS slot reassignment, startup styles, hourly preferences, and interactive footer validation");
    }

    private static void CheckPaperQuotaFooter(byte[] pixels, string output)
    {
        var renderer = typeof(SettingsForm).Assembly.GetType("CodexToolsHost.UI.PaperHudRenderer");
        var size = renderer.GetMethod("WindowSize", BindingFlags.Static | BindingFlags.NonPublic);
        Size bounds = (Size)size.Invoke(null, new object[] { 200 });
        if (bounds != new Size(204, 246)) throw new Exception("Both desktop quota rows must fit below the 200 px square");
        var render = renderer.GetMethod("Render", BindingFlags.Static | BindingFlags.NonPublic);
        var format = renderer.GetMethod("FormatCodexQuota", BindingFlags.Static | BindingFlags.NonPublic);
        var gemini = CheckGeminiUsage();
        var formatGemini = gemini.GetType().GetMethod("FormatHudWindows", BindingFlags.Static | BindingFlags.NonPublic);
        if (formatGemini == null) throw new Exception("Desktop styles need shared Gemini quota formatting");
        var now = DateTimeOffset.Now;
        var quota = new QuotaSnapshot(42, 68, null, null, now, false, 10080, 300, "");
        var onlyWeek = new QuotaSnapshot(0, 90, null, null, now, false, 10080, 60, "");
        var onlyShort = new QuotaSnapshot(81, null, null, null, now, false, 300, null, "");
        if ((string)format.Invoke(null, new object[] { quota }) != "7d 42%" ||
            (string)format.Invoke(null, new object[] { onlyWeek }) != "7d 0%" ||
            (string)format.Invoke(null, new object[] { onlyShort }) != "7d —" ||
            (string)format.Invoke(null, new object[] { quota.AsStale() }) != "7d —")
            throw new Exception("Codex footer must only show the seven-day window and distinguish zero from unavailable");
        if ((string)formatGemini.Invoke(null, new[] { gemini, (object)false }) != "5h 75.6%  ·  7d 63.5%" ||
            (string)formatGemini.Invoke(null, new object[] { null, false }) != "5h —  ·  7d —" ||
            (string)formatGemini.Invoke(null, new[] { gemini, (object)true }) != "GEM 5H76% 7D64%" ||
            (string)formatGemini.Invoke(null, new object[] { null, true }) != "GEM 5H-- 7D--")
            throw new Exception("Gemini quota row must show both percentage windows");
        using (var image = (Bitmap)render.Invoke(null, new[] { (object)bounds, pixels, null, quota, gemini }))
        using (var stale = (Bitmap)render.Invoke(null, new object[] { bounds, pixels, null, quota.AsStale(), null }))
        using (var raw = PaperRender.Preview(pixels))
        {
            if (image.PixelFormat != PixelFormat.Format32bppPArgb ||
                image.GetPixel(0, 0).A != 0 || image.GetPixel(203, 203).A != 0 ||
                image.GetPixel(102, 205).A != 0 || image.GetPixel(203, 245).A != 0)
                throw new Exception("The paper and its footer must keep transparent corners and separation");
            for (int y = 0; y < raw.Height; y++)
                for (int x = 0; x < raw.Width; x++)
                    if (image.GetPixel(x + 2, y + 2).ToArgb() != raw.GetPixel(x, y).ToArgb())
                        throw new Exception("The desktop footer changed a display pixel");
            if (!FooterChanged(image, stale)) throw new Exception("The desktop footer does not render quota status");
            image.Save(Path.Combine(output, "desktop-note-quota-preview.png"), ImageFormat.Png);
        }
        Console.WriteLine("PASS Codex seven-day quota strip, unavailable/zero values, transparency and native screen pixels");
    }

    private static void CheckGeminiProcessEnvironment()
    {
        var type = typeof(SettingsForm).Assembly.GetType("CodexToolsHost.Quota.AntigravityQuota");
        var run = type.GetMethod("Run", BindingFlags.Static | BindingFlags.NonPublic);
        string previous = Environment.GetEnvironmentVariable(AgyAutoUpdateVariable);
        Environment.SetEnvironmentVariable(AgyAutoUpdateVariable, "false");
        try
        {
            string result = (string)run.Invoke(null, new object[] {
                typeof(PaperUiTest).Assembly.Location, "--probe-agy-update-env", 5000
            });
            if ((result ?? "").Trim() != "true")
                throw new Exception("The Gemini CLI child must disable automatic updates");
            if (Environment.GetEnvironmentVariable(AgyAutoUpdateVariable) != "false")
                throw new Exception("The Gemini CLI update setting must be scoped to its child process");
            Console.WriteLine("PASS Gemini CLI automatic updates are disabled only in the child");
        }
        finally { Environment.SetEnvironmentVariable(AgyAutoUpdateVariable, previous); }
    }

    private static object CheckGeminiUsage()
    {
        var type = typeof(SettingsForm).Assembly.GetType("CodexToolsHost.Quota.AntigravityQuota");
        var parse = type.GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic);
        const string weekly = "{\"id\":\"gemini-weekly\",\"window\":\"weekly\",\"remaining_fraction\":0.635}";
        const string shortWindow = "{\"id\":\"gemini-5h\",\"window\":\"5h\",\"remaining_fraction\":0.756}";
        const string sample = "{\"status\":\"SUCCESS\",\"command\":{\"name\":\"usage\",\"data\":{\"groups\":[" +
            "{\"name\":\"Claude and GPT models\",\"buckets\":[{\"id\":\"claude-5h\",\"window\":\"5h\",\"remaining_fraction\":0.25}]}," +
            "{\"name\":\"Gemini Models\",\"buckets\":[" + weekly + "," + shortWindow + "]}]}}}";
        var parsed = parse.Invoke(null, new object[] { sample });
        if (parsed == null || parse.Invoke(null, new object[] { sample.Replace("0.756", "0") }) == null ||
            parse.Invoke(null, new object[] { sample.Replace("," + shortWindow, "") }) != null ||
            parse.Invoke(null, new object[] { sample.Replace(weekly, shortWindow) }) != null ||
            parse.Invoke(null, new object[] { sample.Replace("0.756", "1.5") }) != null ||
            parse.Invoke(null, new object[] { sample.Replace("0.756", "\"0.756\"") }) != null ||
            parse.Invoke(null, new object[] { sample.Replace("0.756}", "0.756,\"disabled\":true}") }) != null ||
            parse.Invoke(null, new object[] { sample.Replace("SUCCESS", "ERROR") }) != null ||
            parse.Invoke(null, new object[] { "{invalid" }) != null)
            throw new Exception("Antigravity quota must accept both Gemini buckets and reject partial, ambiguous, and invalid responses");
        Console.WriteLine("PASS Antigravity CLI usage parser uses both Gemini buckets and retains valid zero");
        return parsed;
    }

    private static bool FooterChanged(Bitmap first, Bitmap second)
    {
        for (int y = first.Height - 38; y < first.Height; y++)
            for (int x = 12; x < first.Height - 42 - 12; x++)
                if (first.GetPixel(x, y).ToArgb() != second.GetPixel(x, y).ToArgb()) return true;
        return false;
    }

    private static LocalUsageService LayoutUsage(string profile)
    {
        string home = Path.Combine(profile, "ui-fixture");
        string sessions = Path.Combine(home, "sessions");
        Directory.CreateDirectory(sessions);
        string[] names = { "synthetic-model-a", "synthetic-model-b", null };
        int[] tokens = { 150000000, 80000000, 20000000 };
        for (int i = 0; i < names.Length; i++)
        {
            var lines = new List<string> {
                "{\"timestamp\":\"" + DateTime.UtcNow.ToString("o") + "\",\"type\":\"session_meta\",\"payload\":{\"id\":\"ui-fixture-" + i + "\"}}"
            };
            if (names[i] != null) lines.Add("{\"type\":\"turn_context\",\"payload\":{\"model\":\"" + names[i] + "\"}}");
            lines.Add("{\"timestamp\":\"" + DateTime.UtcNow.ToString("o") + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\"," +
                "\"info\":{\"total_token_usage\":{\"input_tokens\":" + tokens[i] + ",\"output_tokens\":0,\"total_tokens\":" + tokens[i] + "}}}}");
            File.WriteAllLines(Path.Combine(sessions, "ui-" + i + ".jsonl"), lines);
        }
        var usage = new LocalUsageService(home);
        usage.RefreshAsync().Wait();
        return usage;
    }

    private static void SetQuotaExample(BridgeService bridge)
    {
        var now = DateTimeOffset.Now;
        var quota = new QuotaSnapshot(68, 42, now.AddHours(2), now.AddDays(3), now, false, 300, 10080, "");
        var data = new Dictionary<string, object> {
            { "summary", new Dictionary<string, object> { { "lifetimeTokens", 2380000000L } } },
            { "dailyUsageBuckets", Enumerable.Range(0, 10).Select(index => new Dictionary<string, object> {
                { "startDate", DateTime.Today.AddDays(-index).ToString("yyyy-MM-dd") },
                { "tokens", 150000000L - index * 3000000L }
            }).ToArray() }
        };
        var provider = (CodexStatusProvider)bridge.Codex;
        typeof(CodexStatusProvider).GetField("_quota", Instance).SetValue(provider, quota);
        typeof(CodexStatusProvider).GetField("_accountUsage", Instance).SetValue(provider, AccountUsageSnapshot.Parse(data, now));
    }

    private static void CheckSettingsPages(Form form, TabControl tabs, string output)
    {
        form.Size = form.MinimumSize;
        string[] names = { "overview", "paper", "desktop", "services", "diagnostics", "usage", "reader" };
        for (int index = 0; index < tabs.TabPages.Count; index++)
        {
            tabs.SelectedIndex = index;
            TabPage page = tabs.SelectedTab;
            TabControl sections = null;
            if (index == 3 && (page.Controls.Find("servicesSections", true).Length != 0 ||
                page.Text != "服务与集成" || page.Controls.Count == 0))
                throw new Exception("Services should directly show the remaining quota controls");
            if (index == 4 || index == 5)
            {
                string key = index == 4 ? "diagnosticsSections" : "usageDetails";
                sections = page.Controls.Find(key, true).OfType<TabControl>().Single();
            }
            if (names[index] == "reader")
            {
                var weight = page.Controls.Find("readerWeight", true).OfType<ComboBox>().Single();
                if (!weight.Items.Cast<string>().SequenceEqual(new[]{"常规","中粗","加粗"}) ||
                    weight.SelectedIndex != 1) throw new Exception("Reader stroke weight options");
                var textSize = page.Controls.Find("readerTextSize", true).OfType<ComboBox>().Single();
                if (textSize.Items.Count != 3 || textSize.SelectedIndex != 0 ||
                    !textSize.Items[0].ToString().Contains("18") || !textSize.Items[1].ToString().Contains("20") || !textSize.Items[2].ToString().Contains("22"))
                    throw new Exception("Reader text sizes");
            }
            if (sections == null) CheckVisibleActions(form, output, names[index]);
            else
            {
                for (int section = 0; section < sections.TabPages.Count; section++)
                {
                    sections.SelectedIndex = section;
                    CheckVisibleActions(form, output, names[index] + "-" + section);
                }
            }
        }

        var scope = form.Controls.Find("usageSource", true).OfType<ComboBox>().Single();
        var summary = form.Controls.Find("usageInputSummary", true).OfType<Label>().Single();
        var accounts = form.Controls.Find("usageGrid", true).OfType<DataGridView>().Single();
        var models = form.Controls.Find("usageModelsGrid", true).OfType<DataGridView>().Single();
        var modelScope = form.Controls.Find("usageModelCoverage", true).OfType<Label>().Single();
        if (summary.Text != "23.8 亿" || accounts.Rows.Count != 7 || models.Rows.Count != 3 ||
            (decimal)models.Rows[0].Cells[2].Value != .6m || !modelScope.Text.Contains("本机日志"))
            throw new Exception("Account cards, account window, or separate local model share are wrong");
        foreach (string card in new[] { "usageSummary", "usageInputSummary", "usageCacheSummary", "usageOutputSummary" })
        {
            var value = form.Controls.Find(card, true).OfType<Label>().Single();
            if (TextRenderer.MeasureText(value.Text, value.Font).Width > value.Width)
                throw new Exception("The account card " + card + " truncates its value");
        }
        scope.SelectedIndex = 1;
        CheckVisibleActions(form, output, "usage-local");
        Console.WriteLine("PASS all seven settings pages and nested settings at minimum size; exact account period and local model separation");
    }

    private static void CheckVisibleActions(Form form, string output, string name)
    {
        Application.DoEvents();
        foreach (Button button in Descendants(form).OfType<Button>().Where(button => button.Visible && button.Text.Length > 0))
        {
            Size text = TextRenderer.MeasureText(button.Text, button.Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            if (button.ClientSize.Width - button.Padding.Horizontal < text.Width + 2 ||
                button.ClientSize.Height - button.Padding.Vertical < text.Height + 2)
                throw new Exception(name + " clips the action " + button.Text + " (" + button.ClientSize + " / " + text + ")");
            if (button.AutoSize && button.ClientSize.Height < button.GetPreferredSize(Size.Empty).Height)
                throw new Exception(name + " gives an undersized row to " + button.Text);
            if (button.Left < 0 || button.Right > button.Parent.ClientSize.Width)
                throw new Exception(name + " lays out an action outside its row: " + button.Text);
        }
        using (var preview = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(preview, new Rectangle(Point.Empty, form.Size));
            preview.Save(Path.Combine(output, "layout-min-" + name + ".png"), ImageFormat.Png);
        }
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control nested in Descendants(child)) yield return nested;
        }
    }

    private static void CheckDesktop(AppConfig config, byte[] pixels, string output)
    {
        var assembly = typeof(PaperSync).Assembly;
        uint crc = PaperClient.Crc32(pixels);
        var frame = CreateInternal(assembly.GetType("CodexToolsHost.Paper.PaperFrame"), pixels, crc);
        var cacheType = assembly.GetType("CodexToolsHost.Paper.PaperNoteCache");
        var note = CreateInternal(cacheType, "固定便签", frame);
        string profileDirectory = Path.GetDirectoryName(config.ConfigPath);
        string path = Path.Combine(profileDirectory, "paper-note.bin");
        var save = cacheType.GetMethod("Save", Instance);
        save.Invoke(note, new object[] { path });
        save.Invoke(note, new object[] { path });
        config.PaperHudFollowBoard = false;
        config.PaperHudSizePixels = 200;
        config.QuotaHudOpacity = .5d;
        config.QuotaHudScalePercent = 60;
        config.QuotaHudStyle = "paper";
        int geminiReads = 0;
        Func<AntigravityQuota> sampleReader = delegate
        {
            System.Threading.Interlocked.Increment(ref geminiReads);
            return new AntigravityQuota(.6m, .8m);
        };
        using (var antigravity = new AntigravityQuotaService(sampleReader))
        using (var bridge = new BridgeService(config, true))
        using (var usage = new LocalUsageService(Path.Combine(output, "no-live-usage")))
        using (var sync = new PaperSync(bridge, usage, profileDirectory, config, antigravity))
        using (var hud = (QuotaHudForm)CreateInternal(typeof(QuotaHudForm), config, bridge.Codex,
            bridge.DeepSeek, new Action(delegate { }), bridge, usage, sync, antigravity))
        {
            var follow = typeof(PaperSync).GetMethod("GetFollowFrame", Instance);
            byte[] status = { 1, 2, 0, 4, 0, 0, 0, 0 };
            Array.Copy(BitConverter.GetBytes(crc), 0, status, 4, 4);
            var args = new object[] { CreateInternal(typeof(PaperStatus), status), null };
            if (follow.Invoke(sync, args) == null) throw new Exception("Paper frame did not match the displayed CRC after reload");
            status[4] ^= 1;
            args[0] = CreateInternal(typeof(PaperStatus), status);
            if (follow.Invoke(sync, args) != null) throw new Exception("Following a page must reject a different physical frame");

            SetQuotaExample(bridge);
            RenderNativeHud(hud, "desktop-note.png", output, new Size(204, 246), false);
            CheckInkHud(hud, output);
            var paperField = typeof(QuotaHudForm).GetField("_paperFrame", Instance).GetValue(hud);
            if (paperField == null || !(paperField.GetType().GetField("Pixels", Instance).GetValue(paperField) as byte[]).SequenceEqual(pixels))
                throw new Exception("The fixed note did not keep its original pixels offline");
            CheckGeminiFooterUpdates(hud, antigravity);
            CheckFooterUpdates(hud, bridge);
            int receiptCount = 0;
            int noteCount = 0;
            var edit = typeof(QuotaHudForm).GetEvent("PaperStartupOrReceiptRequested", Instance);
            var editNote = typeof(QuotaHudForm).GetEvent("PaperNoteEditRequested", Instance);
            if (edit == null || editNote == null) throw new Exception("Paper HUD double-click cannot request editors");
            using (var settings = new SettingsForm(config, bridge, null, null, sync))
            {
                settings.StartPosition = FormStartPosition.Manual;
                settings.Location = new Point(-24000, -24000);
                var openEditor = typeof(SettingsForm).GetMethod("ShowPaperStartupOrReceiptEditor", Instance);
                var openNoteEditor = typeof(SettingsForm).GetMethod("ShowPaperNoteEditor", Instance);
                if (openEditor == null || openNoteEditor == null)
                    throw new Exception("Settings cannot open directly into statistics or note view");
                Action onEdit = delegate
                {
                    ++receiptCount;
                    settings.Show();
                    settings.Activate();
                    openEditor.Invoke(settings, null);
                };
                Action onEditNote = delegate
                {
                    ++noteCount;
                    settings.Show();
                    settings.Activate();
                    openNoteEditor.Invoke(settings, null);
                };
                edit.GetAddMethod(true).Invoke(hud, new object[] { onEdit });
                editNote.GetAddMethod(true).Invoke(hud, new object[] { onEditNote });
                try
                {
                    DoubleClickCaption(hud);
                    var tabs = (TabControl)typeof(SettingsForm).GetField("_tabs", Instance).GetValue(settings);
                    var page = settings.Controls.Find("paperPage", true).OfType<ComboBox>().Single();
                    var noteBox = settings.Controls.Find("paperNoteText", true).OfType<TextBox>().Single();
                    var paperPanel = typeof(SettingsForm).GetField("_paperPanel", Instance).GetValue(settings);
                    var syncAction = (Button)paperPanel.GetType().GetProperty("SyncAction", Instance).GetValue(paperPanel, null);
                    var settle = settings.Controls.Find("paperEodSettle", true).OfType<Button>().Single();
                    var preview = settings.Controls.Find("paperPreview", true).OfType<PictureBox>().Single();
                    if (noteCount != 1 || receiptCount != 0 || tabs.SelectedTab.Text != "墨水屏" ||
                        page.SelectedIndex != 2 || !noteBox.Visible || !syncAction.Enabled || syncAction.Text != "保存便签")
                        throw new Exception("Double-clicking the desktop note must open the note editor directly and allow offline save");

                    noteBox.Text = "离线也能保存";
                    syncAction.PerformClick();
                    Application.DoEvents();
                    var noteProp = typeof(PaperSync).GetProperty("Note", Instance);
                    var waitDeadline = Stopwatch.StartNew();
                    object currentNote = null;
                    string currentText = null;
                    while (true)
                    {
                        currentNote = noteProp.GetValue(sync, null);
                        currentText = currentNote == null ? null : (string)cacheType.GetField("Text", Instance).GetValue(currentNote);
                        if (currentText == "离线也能保存" && syncAction.Enabled) break;
                        if (waitDeadline.ElapsedMilliseconds > 2500)
                            throw new Exception("Offline note save timed out without hardware");
                        Application.DoEvents();
                        System.Threading.Thread.Sleep(20);
                    }
                    var currentFrame = cacheType.GetField("Frame", Instance).GetValue(currentNote);
                    var currentPixels = (byte[])currentFrame.GetType().GetField("Pixels", Instance).GetValue(currentFrame);
                    var updatedHudNote = typeof(QuotaHudForm).GetField("_paperFrame", Instance).GetValue(hud);
                    if (updatedHudNote == null || !((byte[])updatedHudNote.GetType().GetField("Pixels", Instance).GetValue(updatedHudNote))
                        .SequenceEqual(currentPixels))
                        throw new Exception("Offline note save did not refresh the desktop paper HUD");
                    save.Invoke(note, new object[] { path });
                    DoubleClickCaption(hud, hud.ClientSize.Width + 10);
                    if (noteCount != 1 || receiptCount != 0) throw new Exception("Double-clicking the quota strip opened an editor");

                    config.QuotaHudStyle = "pixel";
                    RenderNativeHud(hud, null, output, new Size(252, 152), true);
                    DoubleClickCaption(hud);
                    if (noteCount != 1 || receiptCount != 0) throw new Exception("Double-clicking the pixel HUD opened paper editors");

                    tabs.SelectedIndex = 0;
                    page.SelectedIndex = 0;
                    config.QuotaHudStyle = "paper";
                    config.PaperHudFollowBoard = true;
                    RenderNativeHud(hud, null, output, new Size(204, 246), true);
                    DoubleClickCaption(hud);
                    if (receiptCount != 1 || noteCount != 1 || tabs.SelectedTab.Text != "墨水屏" ||
                        (string)page.SelectedItem != "启动页 · 统计页" || !settle.Visible ||
                        preview.Image == null || preview.Image.Size != new Size(200, 200))
                        throw new Exception("Double-click must open statistics when following a non-note or offline board");
                }
                finally
                {
                    edit.GetRemoveMethod(true).Invoke(hud, new object[] { onEdit });
                    editNote.GetRemoveMethod(true).Invoke(hud, new object[] { onEditNote });
                }
            }
            Console.WriteLine("PASS double-clicking the Paper HUD note opens the note editor directly and saves offline without hardware");
            config.PaperHudFollowBoard = false;
            CheckGeminiDesktopModes(hud, config, antigravity, output);
            if (geminiReads != 1)
                throw new Exception("Switching or expanding a desktop style made another Gemini query");
            config.QuotaHudStyle = "paper";
            config.PaperHudSizePixels = 270;
            RenderNativeHud(hud, "desktop-note-270.png", output, new Size(274, 316), false);
            config.PaperHudFollowBoard = true;
            RenderNativeHud(hud, null, output, new Size(274, 316), true);
            if (typeof(QuotaHudForm).GetField("_paperFrame", Instance).GetValue(hud) != null)
                throw new Exception("Follow mode shows a stale note while disconnected");
            hud.BeginShutdown();
        }
        byte[] damaged = File.ReadAllBytes(path);
        damaged[damaged.Length - 1] ^= 1;
        File.WriteAllBytes(path, damaged);
        if (cacheType.GetMethod("Read", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { path }) != null)
            throw new Exception("The note cache accepted a corrupt bitmap");
        Console.WriteLine("PASS offline note reload and CRC matching; layered WinForms opacity stayed at 50% for paper, pixel and glass");
    }

    private static void CheckGeminiDesktopModes(QuotaHudForm hud, AppConfig config, AntigravityQuotaService antigravity, string output)
    {
        var type = typeof(QuotaHudForm);
        var quotaField = typeof(AntigravityQuotaService).GetField("_current", Instance);
        var render = type.GetMethod("RenderFrame", Instance);
        AntigravityQuota sharedQuota = antigravity.Current;
        config.QuotaHudTopMost = true;
        foreach (string style in new[] { "pixel", "glass", "minimal", "classic" })
        {
            bool pixel = style == "pixel";
            config.QuotaHudStyle = style;
            config.QuotaHudChartExpanded = false;
            RenderNativeHud(hud, "desktop-" + style + "-collapsed.png", output, new Size(252, pixel ? 85 : 134), false);
            using (var available = (Bitmap)render.Invoke(hud, null))
            {
                quotaField.SetValue(antigravity, null);
                using (var unavailable = (Bitmap)render.Invoke(hud, null))
                {
                    int rowStart = pixel ? 59 : 46;
                    int rowEnd = pixel ? 80 : 63;
                    bool changed = Enumerable.Range(rowStart, rowEnd - rowStart).Any(y =>
                        Enumerable.Range(12, 228).Any(x => available.GetPixel(x, y) != unavailable.GetPixel(x, y)));
                    if (!changed) throw new Exception(style + " omitted Gemini in the collapsed view");
                }
                quotaField.SetValue(antigravity, sharedQuota);
            }

            var toggle = (Rectangle)type.GetMethod("ToggleHitClient", Instance).Invoke(hud, null);
            int xClick = pixel ? 120 : 234;
            int yClick = pixel ? 51 : 71;
            if (!toggle.Contains(xClick, yClick)) throw new Exception(style + " has a displaced chart toggle");
            type.GetMethod("OnMouseUp", Instance).Invoke(hud, new object[] {
                new MouseEventArgs(MouseButtons.Left, 1, xClick, yClick, 0)
            });
            if (!config.QuotaHudChartExpanded) throw new Exception(style + " could not expand the chart from its displayed control");
            RenderNativeHud(hud, "desktop-" + style + ".png", output, new Size(252, pixel ? 152 : 194), false);
        }
        Console.WriteLine("PASS pixel, glass, minimal and classic Gemini rows in expanded and collapsed views share one query");
    }

    private static void CheckFooterUpdates(QuotaHudForm hud, BridgeService bridge)
    {
        var displayed = typeof(QuotaHudForm).GetField("_frame", Instance);
        using (var before = new Bitmap((Bitmap)displayed.GetValue(hud)))
        {
            var adjusted = new QuotaSnapshot(56, 25, null, null, DateTimeOffset.Now, false, 300, 10080, "");
            var provider = (CodexStatusProvider)bridge.Codex;
            typeof(CodexStatusProvider).GetField("_quota", Instance).SetValue(provider, adjusted);
            typeof(CodexStatusProvider).GetMethod("RaiseChanged", Instance).Invoke(provider, null);
            var after = (Bitmap)displayed.GetValue(hud);
            if (after.Size != before.Size || !FooterChanged(before, after))
                throw new Exception("Codex changes must repaint the visible quota strip");
        }
        Console.WriteLine("PASS Codex change event repaints the visible desktop quota strip");
    }

    private static void CheckGeminiFooterUpdates(QuotaHudForm hud, AntigravityQuotaService antigravity)
    {
        var displayed = typeof(QuotaHudForm).GetField("_frame", Instance);
        using (var before = new Bitmap((Bitmap)displayed.GetValue(hud)))
        {
            if (!antigravity.RefreshNowAsync().Wait(4000)) throw new Exception("Shared Gemini refresh timed out");
            Application.DoEvents();
            var after = (Bitmap)displayed.GetValue(hud);
            if (after.Size != before.Size || !FooterChanged(before, after))
                throw new Exception("Gemini refresh must repaint the visible desktop quota strip");
        }
        Console.WriteLine("PASS asynchronous Gemini query repaints the visible desktop quota strip");
    }

    private static void CheckInkHud(QuotaHudForm hud, string output)
    {
        Type t=typeof(QuotaHudForm);
        if(!hud.AllowDrop) throw new Exception("FileDrop not registered");
        Rectangle[] rail=new Rectangle[3];
        for(int n=0;n<3;n++)
        {
            Rectangle r=(Rectangle)t.GetMethod("InkBounds",Instance).Invoke(hud,new object[]{n});
            rail[n]=r;
            if((int)t.GetMethod("InkButton",Instance).Invoke(hud,new object[]{new Point(r.Left+r.Width/2,r.Top+r.Height/2)})!=n)
                throw new Exception("rail button dispatch");
            Point p=hud.PointToScreen(new Point(r.Left+4,r.Top+7));
            if(SendMessage(hud.Handle,0x84,IntPtr.Zero,(IntPtr)((p.X&65535)|((p.Y&65535)<<16))).ToInt32()!=1)
                throw new Exception("A/B hit test intercepted as window dragging");
        }
        if(rail[2].Bottom>=rail[1].Top || rail[1].Bottom>=rail[0].Top)
            throw new Exception("book, B, A must be ordered top to bottom");
        using(var snapshot=(Bitmap)t.GetMethod("RenderFrame",Instance).Invoke(hud,null))
            snapshot.Save(Path.Combine(output,"reader-buttons.png"),ImageFormat.Png);
        var fake=new DataObject();
        string path=Path.Combine(output,"模拟文件.txt");
        File.WriteAllText(path,"virtual test");
        fake.SetData(DataFormats.FileDrop,false,new[]{path});
        var point=hud.PointToScreen(new Point(102,102));
        var evt=new DragEventArgs(fake,8,point.X,point.Y,DragDropEffects.Copy|DragDropEffects.Move,DragDropEffects.None);
        t.GetMethod("OnDragEnter",Instance).Invoke(hud,new object[]{evt});
        if(evt.Effect!=DragDropEffects.Copy)throw new Exception("Bad drop target");
        using(var bitmap=(Bitmap)t.GetMethod("RenderFrame",Instance).Invoke(hud,null))
            bitmap.Save(Path.Combine(output,"ink-vortex.png"),ImageFormat.Png);
        t.GetMethod("OnDragDrop",Instance).Invoke(hud,new object[]{evt});
        Application.DoEvents();
        if(!File.Exists(path) || File.ReadAllText(path)!="virtual test") throw new Exception("Virtual feed modified file");
        // Real recycle is opt-in. Only exercise it on this disposable fixture.
        if(Environment.GetEnvironmentVariable("R02_TEST_RECYCLE_FIXTURE")=="1")
        {
            string fixture=Path.Combine(output,"r02-disposable-"+Guid.NewGuid().ToString("N")+".txt");
            using(var f=File.Open(fixture,FileMode.CreateNew,FileAccess.Write))f.WriteByte(65);
            fake.SetData(DataFormats.FileDrop,false,new[]{fixture});
            var drop=new DragEventArgs(fake,0,point.X,point.Y,DragDropEffects.Copy|DragDropEffects.Move,DragDropEffects.None);
            t.GetMethod("OnDragEnter",Instance).Invoke(hud,new object[]{drop});
            t.GetMethod("OnDragDrop",Instance).Invoke(hud,new object[]{drop});
            Application.DoEvents();
            if(File.Exists(fixture)||!Convert.ToString(t.GetField("_notice",Instance).GetValue(hud)).StartsWith("已回收"))
                throw new Exception("recycle did not complete");
            Console.WriteLine("PASS single drop recycled generated fixture "+Path.GetFileName(fixture));
        }
        t.GetField("_anim",Instance).SetValue(hud,0);
        t.GetField("_notice",Instance).SetValue(hud,null);
        t.GetMethod("RequestRender",Instance).Invoke(hud,null);
        int requests=0;
        var ev=t.GetEvent("OpenBooksRequested",Instance);
        ev.GetAddMethod(true).Invoke(hud,new object[]{new Action(()=>requests++)});
        var button=(Rectangle)t.GetMethod("InkBounds",Instance).Invoke(hud,new object[]{2});
        var me=new MouseEventArgs(MouseButtons.Left,1,button.Left+5,button.Top+7,0);
        t.GetMethod("OnMouseDown",Instance).Invoke(hud,new object[]{me});
        t.GetMethod("OnMouseUp",Instance).Invoke(hud,new object[]{me});
        if(requests!=1)throw new Exception("reader button");
        Console.WriteLine("PASS top book icon opens the reader tab exactly once");
        Console.WriteLine("PASS A/B hit-test, FileDrop overlay, copy-only feedback and virtual feed preserves file");
    }

    private static void DoubleClickCaption(QuotaHudForm hud, int y = 16)
    {
        const int NonClientLeftDoubleClick = 0x00a3;
        const int Caption = 2;
        Point screen = hud.PointToScreen(new Point(16, y));
        var coordinates = (IntPtr)((screen.X & 0xffff) | ((screen.Y & 0xffff) << 16));
        SendMessage(hud.Handle, NonClientLeftDoubleClick, (IntPtr)Caption, coordinates);
        Application.DoEvents();
    }

    private static void RenderNativeHud(QuotaHudForm hud, string file, string output, Size expected, bool noSave)
    {
        hud.Hide();
        hud.ApplyDisplaySettings();
        hud.Location = new Point(-24000, -24000);
        hud.Show();
        Application.DoEvents();
        byte opacity = (byte)typeof(QuotaHudForm).GetProperty("EffectiveOpacityAlpha", Instance).GetValue(hud, null);
        expected.Width += 28; // permanent A/B rail beyond unchanged content
        if (hud.ClientSize != expected || opacity != 128 || (GetWindowLong(hud.Handle, -20) & 0x80000) == 0)
        {
            throw new Exception("Native HUD differs: " + hud.Text + ", client " + hud.ClientSize +
                ", expected " + expected + ", alpha " + opacity);
        }
        if (noSave) return;
        using (var bitmap = (Bitmap)typeof(QuotaHudForm).GetMethod("RenderFrame", Instance).Invoke(hud, null))
            bitmap.Save(Path.Combine(output, file), ImageFormat.Png);
    }
}
