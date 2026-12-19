using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace GitHubSmooth
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool server = false;
            bool noOpen = false;
            bool probe = false;
            string downloadUrl = null;
            string outPath = null;
            int port = 0;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                if (a == "--server") server = true;
                else if (a == "--no-open") noOpen = true;
                else if (a == "--probe") probe = true;
                else if (a == "--download" && i + 1 < args.Length) downloadUrl = args[++i];
                else if (a == "--out" && i + 1 < args.Length) outPath = args[++i];
                else if (a == "--port" && i + 1 < args.Length) int.TryParse(args[++i], out port);
                else if (a == "--help" || a == "-h" || a == "/?")
                {
                    Native.AttachParentConsole();
                    PrintUsage();
                    return 0;
                }
            }

            try
            {
                Paths.Ensure();
            }
            catch { }

            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)(3072 | 768 | 192); // TLS 1.2 | 1.1 | 1.0
            }
            catch
            {
                try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; } catch { }
            }
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.DefaultConnectionLimit = 64;

            // ---- CLI modes (no window) ----
            if (downloadUrl != null)
            {
                Native.AttachParentConsole();
                return RunDownloadCli(downloadUrl, outPath);
            }
            if (probe)
            {
                Native.AttachParentConsole();
                return RunProbeCli();
            }

            Settings settings = Settings.Load();
            if (port > 0) settings.Port = port;
            MirrorManager.Init(settings);

            if (server)
            {
                return RunServer(settings);
            }

            // ---- GUI ----
            bool createdNew;
            Mutex mutex = new Mutex(true, "GitHubSmooth_SingleInstance_v1", out createdNew);
            if (!createdNew)
            {
                // Already running: open the existing gateway in the browser and exit.
                try
                {
                    Settings existing = Settings.Load();
                    int p = existing.Port > 0 ? existing.Port : AppInfo.DefaultPort;
                    Browser.Open("http://127.0.0.1:" + p + "/", existing.PreferEdge);
                }
                catch { }
                return 0;
            }

            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    Log.Error("界面线程异常", e.Exception);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Log.Error("未处理异常", e.ExceptionObject as Exception);
                };

                Gateway gateway = new Gateway();
                string err = "";
                bool ok = gateway.Start(settings.Port, out err);
                string gatewayError = ok ? "" : err;
                if (ok && gateway.Port != settings.Port)
                {
                    settings.Port = gateway.Port;
                    try { settings.Save(); } catch { }
                }

                if (!MirrorManager.ProbeDone && !MirrorManager.IsProbing) MirrorManager.ProbeAllAsync();

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var form = new MainForm(gateway, settings, gatewayError, noOpen);
                Application.Run(form);
                try { gateway.Stop(); } catch { }
                return 0;
            }
            finally
            {
                try { mutex.ReleaseMutex(); } catch { }
                try { mutex.Dispose(); } catch { }
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("GitHub 畅行助手 " + AppInfo.Version);
            Console.WriteLine("  GitHubSmooth.exe                         启动图形界面（默认）");
            Console.WriteLine("  GitHubSmooth.exe --no-open               启动界面但不自动打开浏览器");
            Console.WriteLine("  GitHubSmooth.exe --server [--port N]     只运行本地加速网关（无窗口）");
            Console.WriteLine("  GitHubSmooth.exe --probe                 只做线路体检并保存结果");
            Console.WriteLine("  GitHubSmooth.exe --download <url> [--out <path>]  命令行加速下载");
        }

        private static void ProcessStart(string url)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        private static int RunServer(Settings settings)
        {
            bool createdNew;
            Mutex mutex = new Mutex(true, "GitHubSmooth_SingleInstance_v1", out createdNew);
            if (!createdNew)
            {
                Console.Error.WriteLine("GitHubSmooth is already running.");
                return 0;
            }
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Error("未处理异常", e.ExceptionObject as Exception); };
                MirrorManager.ProbeAllAsync();
                Gateway gateway = new Gateway();
                string err;
                if (!gateway.Start(settings.Port, out err))
                {
                    Log.Error("gateway start failed: " + err);
                    Console.Error.WriteLine("gateway start failed: " + err);
                    return 2;
                }
                if (gateway.Port != settings.Port)
                {
                    settings.Port = gateway.Port;
                    try { settings.Save(); } catch { }
                }
                Log.Info("SERVER READY " + gateway.BaseUrl);
                Console.WriteLine("GitHubSmooth gateway: " + gateway.BaseUrl);
                while (true) Thread.Sleep(1000);
            }
            finally
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }

        private static int RunProbeCli()
        {
            try
            {
                Settings settings = Settings.Load();
                MirrorManager.Init(settings);
                MirrorManager.ProbeAllSync();
                MirrorManager.SavePreferences(settings);
                settings.Save();
                Console.WriteLine("probe done");
                foreach (var m in Mirrors.All)
                {
                    Console.WriteLine(string.Format("{0,-26} status={1} raw={2:0}ms download={3:0.0}KB/s api={4} error={5}",
                        m.Id, m.Status, m.RawMs, m.SpeedKBps, m.ApiOk ? "ok" : "-", m.Error));
                    Console.WriteLine(string.Format("    best download={0} raw={1} clone={2} api={3}",
                        MirrorManager.BestDownload() != null ? MirrorManager.BestDownload().Id : "-",
                        MirrorManager.BestRaw() != null ? MirrorManager.BestRaw().Id : "-",
                        MirrorManager.BestClone() != null ? MirrorManager.BestClone().Id : "-",
                        MirrorManager.BestApi() != null ? MirrorManager.BestApi().Id : "-"));
                    break;
                }
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("probe failed", ex);
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        private static int RunDownloadCli(string input, string outPath)
        {
            try
            {
                Settings settings = Settings.Load();
                MirrorManager.Init(settings);
                if (string.IsNullOrEmpty(settings.BestDownload))
                {
                    Console.WriteLine("no saved line quality data, probing mirrors first...");
                    MirrorManager.ProbeAllSync();
                    MirrorManager.SavePreferences(settings);
                    settings.Save();
                }
                string err;
                string original = Downloader.NormalizeOriginalUrl(input, out err);
                if (original == null)
                {
                    Console.Error.WriteLine("invalid url: " + err);
                    return 1;
                }
                string final = Downloader.Download(original, outPath, delegate(DownloadProgress p)
                {
                    // console progress is best-effort
                }, CancellationToken.None);
                Console.WriteLine("saved: " + final);
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("download failed", ex);
                Console.Error.WriteLine("download failed: " + ex.Message);
                return 1;
            }
        }
    }
}
