using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace GitHubSmooth
{
    public static class AppInfo
    {
        public const string Name = "GitHub 畅行助手";
        public const string Version = "1.0.0";
        // GitHubFast only allows CLI / git clients (browser User-Agents get a 403 page),
        // so the local gateway identifies itself as a plain HTTP client.
        public const string UserAgent = "curl/8.13.0";
        public const int DefaultPort = 18613;
        public const string OfficialGitHub = "https://github.com/";
    }

    public static class Paths
    {
        public static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory;
        public static string DataDir = "";
        public static string CacheDir = "";
        public static string AssetCacheDir = "";
        public static string UserContentCacheDir = "";
        public static string LogDir = "";
        public static string SettingsFile = "";
        public static string LogFile = "";
        public static string DownloadsDir = "";

        static Paths()
        {
            Initialize();
        }

        private static bool CanWriteDir(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".ghs_write_test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Pick the first writable data directory: %LOCALAPPDATA%, next to the exe (portable), or TEMP.</summary>
        public static void Initialize()
        {
            if (DataDir.Length > 0) return;
            string local = "";
            try { local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } catch { }
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(local)) candidates.Add(Path.Combine(local, "GitHubSmooth"));
            candidates.Add(Path.Combine(AppDir, "data"));
            try { candidates.Add(Path.Combine(Path.GetTempPath(), "GitHubSmooth")); } catch { }
            foreach (string c in candidates)
            {
                if (CanWriteDir(c)) { DataDir = c; break; }
            }
            if (DataDir.Length == 0) DataDir = Path.Combine(AppDir, "data");
            CacheDir = Path.Combine(DataDir, "cache");
            AssetCacheDir = Path.Combine(CacheDir, "assets");
            UserContentCacheDir = Path.Combine(CacheDir, "uc");
            LogDir = Path.Combine(DataDir, "logs");
            SettingsFile = Path.Combine(DataDir, "settings.ini");
            LogFile = Path.Combine(LogDir, "app.log");

            string downloads = "";
            try { downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "GitHubSmooth"); } catch { }
            if (!string.IsNullOrEmpty(downloads) && CanWriteDir(downloads)) DownloadsDir = downloads;
            else DownloadsDir = Path.Combine(DataDir, "downloads");
        }

        public static void Ensure()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                Directory.CreateDirectory(CacheDir);
                Directory.CreateDirectory(AssetCacheDir);
                Directory.CreateDirectory(UserContentCacheDir);
                Directory.CreateDirectory(LogDir);
                Directory.CreateDirectory(DownloadsDir);
            }
            catch { }
        }
    }

    public static class Log
    {
        private static readonly object _sync = new object();
        private static bool _fileFailed;

        public static void Info(string msg) { Write("INFO", msg); }
        public static void Warn(string msg) { Write("WARN", msg); }
        public static void Error(string msg) { Write("ERROR", msg); }
        public static void Error(string msg, Exception ex)
        {
            Write("ERROR", msg + " :: " + (ex == null ? "?" : ex.GetType().Name + ": " + ex.Message));
        }

        public static void Write(string level, string msg)
        {
            string line = string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, msg);
            lock (_sync)
            {
                try
                {
                    if (!_fileFailed)
                    {
                        File.AppendAllText(Paths.LogFile, string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}{3}", DateTime.Now, level, msg, Environment.NewLine), Encoding.UTF8);
                    }
                }
                catch
                {
                    _fileFailed = true;
                }
            }
            try
            {
                var handler = OnLog;
                if (handler != null) handler(line);
            }
            catch { }
        }

        public static event Action<string> OnLog;
    }

    public class Settings
    {
        public bool AutoOpen = true;
        public bool PreferEdge = true;
        public int Port = AppInfo.DefaultPort;
        public string BestDownload = "";
        public string BestRaw = "";
        public string BestClone = "";
        public string BestApi = "";
        public string LastProbe = "";

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(Paths.SettingsFile)) return s;
                foreach (string raw in File.ReadAllLines(Paths.SettingsFile, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    string k = line.Substring(0, idx).Trim();
                    string v = line.Substring(idx + 1).Trim();
                    switch (k)
                    {
                        case "AutoOpen": s.AutoOpen = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                        case "PreferEdge": s.PreferEdge = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                        case "Port": { int p; if (int.TryParse(v, out p) && p >= 1024 && p <= 65535) s.Port = p; break; }
                        case "BestDownload": s.BestDownload = v; break;
                        case "BestRaw": s.BestRaw = v; break;
                        case "BestClone": s.BestClone = v; break;
                        case "BestApi": s.BestApi = v; break;
                        case "LastProbe": s.LastProbe = v; break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("读取设置失败", ex);
            }
            return s;
        }

        public void Save()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# GitHub 畅行助手 settings");
                sb.AppendLine("AutoOpen=" + (AutoOpen ? "1" : "0"));
                sb.AppendLine("PreferEdge=" + (PreferEdge ? "1" : "0"));
                sb.AppendLine("Port=" + Port.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("BestDownload=" + BestDownload);
                sb.AppendLine("BestRaw=" + BestRaw);
                sb.AppendLine("BestClone=" + BestClone);
                sb.AppendLine("BestApi=" + BestApi);
                sb.AppendLine("LastProbe=" + LastProbe);
                File.WriteAllText(Paths.SettingsFile, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log.Error("保存设置失败", ex);
            }
        }
    }

    public static class Util
    {
        public static string HtmlEncode(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");
        }

        public static string Sha1(string s)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder();
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static string Md5(string s)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder();
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static string FormatBytes(double bytes)
        {
            if (bytes < 1024) return string.Format("{0:0} B", bytes);
            if (bytes < 1024 * 1024) return string.Format("{0:0.0} KB", bytes / 1024.0);
            if (bytes < 1024 * 1024 * 1024) return string.Format("{0:0.0} MB", bytes / 1024.0 / 1024.0);
            return string.Format("{0:0.00} GB", bytes / 1024.0 / 1024.0 / 1024.0);
        }

        public static string FormatSpeed(double bytesPerSec)
        {
            return FormatBytes(bytesPerSec) + "/s";
        }

        public static string SafeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "download.bin";
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            name = name.Trim().TrimEnd('.');
            if (name.Length == 0) return "download.bin";
            if (name.Length > 120) name = name.Substring(0, 120);
            return name;
        }

        public static string GuessContentType(string path)
        {
            string p = (path ?? "").ToLowerInvariant();
            if (p.EndsWith(".css")) return "text/css; charset=utf-8";
            if (p.EndsWith(".js") || p.EndsWith(".mjs")) return "text/javascript; charset=utf-8";
            if (p.EndsWith(".json")) return "application/json; charset=utf-8";
            if (p.EndsWith(".svg")) return "image/svg+xml";
            if (p.EndsWith(".png")) return "image/png";
            if (p.EndsWith(".jpg") || p.EndsWith(".jpeg")) return "image/jpeg";
            if (p.EndsWith(".webp")) return "image/webp";
            if (p.EndsWith(".gif")) return "image/gif";
            if (p.EndsWith(".ico")) return "image/x-icon";
            if (p.EndsWith(".woff")) return "font/woff";
            if (p.EndsWith(".woff2")) return "font/woff2";
            if (p.EndsWith(".ttf")) return "font/ttf";
            if (p.EndsWith(".otf")) return "font/otf";
            if (p.EndsWith(".html") || p.EndsWith(".htm")) return "text/html; charset=utf-8";
            if (p.EndsWith(".zip")) return "application/zip";
            if (p.EndsWith(".gz") || p.EndsWith(".tgz")) return "application/gzip";
            if (p.EndsWith(".txt") || p.EndsWith(".md") || p.EndsWith(".log")) return "text/plain; charset=utf-8";
            return "application/octet-stream";
        }

        public static string CombineUrl(string baseUrl, string path)
        {
            if (baseUrl.EndsWith("/")) baseUrl = baseUrl.Substring(0, baseUrl.Length - 1);
            if (!path.StartsWith("/")) path = "/" + path;
            return baseUrl + path;
        }

        public static string TrimTrailingSlash(string s)
        {
            return (s ?? "").TrimEnd('/');
        }

        public static string QueryParam(string rawUrl, string name)
        {
            try
            {
                int q = rawUrl.IndexOf('?');
                if (q < 0) return null;
                string query = rawUrl.Substring(q + 1);
                foreach (string part in query.Split('&'))
                {
                    if (part.Length == 0) continue;
                    int eq = part.IndexOf('=');
                    string k = eq >= 0 ? part.Substring(0, eq) : part;
                    string v = eq >= 0 ? part.Substring(eq + 1) : "";
                    k = Uri.UnescapeDataString(k.Replace("+", " "));
                    if (k.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        return Uri.UnescapeDataString(v.Replace("+", " "));
                    }
                }
            }
            catch { }
            return null;
        }

        public static string GetOrigin(string url)
        {
            try
            {
                var u = new Uri(url);
                return u.Scheme + "://" + u.Host;
            }
            catch { return ""; }
        }

        public static bool LooksLikeHtml(string contentType)
        {
            return contentType != null && contentType.IndexOf("text/html", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string ReadAllTextSafe(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null; } catch { return null; }
        }
    }

    /// <summary>
    /// Opens web URLs in Microsoft Edge when available (the system default browser on this machine is Quark),
    /// falling back to the default browser when Edge is missing or the preference is off.
    /// </summary>
    public static class Browser
    {
        public static string EdgePath()
        {
            try
            {
                var candidates = new List<string>();
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(pf86)) candidates.Add(Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"));
                if (!string.IsNullOrEmpty(pf)) candidates.Add(Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"));
                if (!string.IsNullOrEmpty(local)) candidates.Add(Path.Combine(local, "Microsoft", "Edge", "Application", "msedge.exe"));
                foreach (string p in candidates)
                {
                    try { if (File.Exists(p)) return p; } catch { }
                }
            }
            catch { }
            return null;
        }

        public static bool Open(string url, bool preferEdge)
        {
            if (string.IsNullOrEmpty(url)) return false;
            if (preferEdge)
            {
                string edge = EdgePath();
                if (edge != null)
                {
                    try
                    {
                        var psi = new ProcessStartInfo();
                        psi.FileName = edge;
                        psi.Arguments = "\"" + url.Replace("\"", "%22") + "\"";
                        psi.UseShellExecute = true;
                        Process.Start(psi);
                        return true;
                    }
                    catch { }
                }
            }
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }
    }

    /// <summary>Small helper around System.Web.Script.Serialization.JavaScriptSerializer (no external deps).</summary>
    public static class Json
    {
        public static Dictionary<string, object> ParseObject(string json)
        {
            try
            {
                var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                return ser.Deserialize<Dictionary<string, object>>(json);
            }
            catch { return null; }
        }

        public static object ParseValue(string json)
        {
            try
            {
                var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                return ser.DeserializeObject(json);
            }
            catch { return null; }
        }

        public static string Serialize(object o)
        {
            try
            {
                var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                return ser.Serialize(o);
            }
            catch { return "{}"; }
        }
    }
}
