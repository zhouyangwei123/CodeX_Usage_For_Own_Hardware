using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using CodexToolsHost.Core;
using CodexToolsHost.Model;
using CodexToolsHost.UI;

namespace CodexToolsHost
{
    internal static partial class Program
    {
        public static Form MainFormHandle;

        [STAThread]
        private static int Main(string[] args)
        {
#if HOST_DEVELOPMENT_CHECKS
            int? result = RunDevelopmentCheck(args);
            if (result.HasValue) return result.Value;
#endif

            bool owned;
            using (Mutex mutex = new Mutex(true, "CodexToolsHost_R02_SingleInstance", out owned))
            {
                if (!owned) return 0;

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                AppConfig config = AppConfig.LoadR02(localAppData);
                if (Array.IndexOf(args, "--enable-boox") >= 0) { config.BooxEnabled=true; config.Save(); }
                else if (!File.Exists(config.ConfigPath) || config.NeedsSave) config.Save();

                MainFormHandle = new Form
                {
                    ShowInTaskbar = false,
                    Opacity = 0,
                    WindowState = FormWindowState.Minimized
                };
                MainFormHandle.CreateControl();
                /* 强制立即创建句柄：否则串口线程触发 UI 事件时 InvokeRequired 不可靠 */
                IntPtr forceHandle = MainFormHandle.Handle;
                GC.KeepAlive(forceHandle);

                using (BridgeService bridge = new BridgeService(config, true))
                using (TrayApp app = new TrayApp(config, bridge))
                {
                    if (Array.IndexOf(args, "--show-paper") >= 0) app.OpenPaperSettings();
                    Application.Run(app);
                }
            }
            return 0;
        }
    }
}
