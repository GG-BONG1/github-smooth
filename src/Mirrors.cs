using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

namespace GitHubSmooth
{
    /// <summary>A public GitHub proxy (prefix style: base + original URL) or a native mirror (GitHubFast).</summary>
    public class FileMirror
    {
        public string Id;
        public string Name;
        public string BaseUrl;
        public bool Raw;
        public bool Download;
        public bool Clone;
        public bool Api;
        public bool Native; // true for githubfast: baseUrl + original path (no "https://github.com" prefix)

        // Probe results
        public int Status;          // 0 unknown, 1 ok, 2 failed
        public double RawMs = -1;
        public double SpeedKBps = -1;
        public double ApiMs = -1;
        public bool DownloadOk;
        public bool ApiOk;
        public string Error = "";

        public FileMirror(string id, string name, string baseUrl, bool raw, bool download, bool clone, bool api, bool native)
        {
            Id = id; Name = name; BaseUrl = baseUrl; Raw = raw; Download = download; Clone = clone; Api = api; Native = native;
        }

        /// <summary>Build an accelerated URL for an original GitHub URL.</summary>
        public string AcceleratedUrl(string original)
        {
            if (Native)
            {
                string n = NativeUrl(original);
                return n ?? BaseUrl + original;
            }
            return BaseUrl.TrimEnd('/') + "/" + original;
        }

        private string NativeUrl(string original)
        {
            if (original.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            {
                return BaseUrl.TrimEnd('/') + original.Substring("https://github.com".Length);
            }
            if (original.StartsWith("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase))
            {
                return RawToNative(original);
            }
            if (original.StartsWith("https://codeload.github.com/", StringComparison.OrdinalIgnoreCase))
            {
                // codeload.github.com/owner/repo/zip/refs/heads/main -> github.com/owner/repo/archive/refs/heads/main.zip
                string rest = original.Substring("https://codeload.github.com/".Length);
                var m = System.Text.RegularExpressions.Regex.Match(rest, @"^([^/]+)/([^/]+)/(zip|tar\.gz)/(.+)$");
                if (m.Success)
                {
                    string ext = m.Groups[3].Value == "zip" ? ".zip" : ".tar.gz";
                    return BaseUrl.TrimEnd('/') + "/" + m.Groups[1].Value + "/" + m.Groups[2].Value + "/archive/" + m.Groups[4].Value + ext;
                }
                return null;
            }
            return null;
        }

        /// <summary>raw.githubusercontent.com/owner/repo/tail -> githubfast.com/owner/repo/raw/tail</summary>
        public string RawToNative(string rawUrl)
        {
            const string prefix = "https://raw.githubusercontent.com/";
            if (!rawUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string rest = rawUrl.Substring(prefix.Length);
            int i1 = rest.IndexOf('/');
            if (i1 <= 0) return null;
            int i2 = rest.IndexOf('/', i1 + 1);
            if (i2 <= i1 + 1) return null;
            string owner = rest.Substring(0, i1);
            string repo = rest.Substring(i1 + 1, i2 - i1 - 1);
            string tail = rest.Substring(i2 + 1);
            return BaseUrl.TrimEnd('/') + "/" + owner + "/" + repo + "/raw/" + tail;
        }

        public override string ToString()
        {
            return Name;
        }
    }

    public static class Mirrors
    {
        public const string RawProbeUrl = "https://raw.githubusercontent.com/github/gitignore/main/Node.gitignore";
        public const string DownloadProbeUrl = "https://github.com/cli/cli/releases/download/v2.63.2/gh_2.63.2_windows_amd64.zip";
        public const string ApiProbeUrl = "https://api.github.com/repos/octocat/Hello-World";
        public const string WebMirrorBase = "https://githubfast.com";
        public const string WebProbePath = "/microsoft/vscode";

        public static readonly FileMirror[] All = new FileMirror[]
        {
            new FileMirror("cdn.gh-proxy.org", "gh-proxy CDN", "https://cdn.gh-proxy.org/", true, true, true, true, false),
            new FileMirror("ghproxy.imciel.com", "imciel", "https://ghproxy.imciel.com/", true, true, true, false, false),
            new FileMirror("gh-proxy.org", "gh-proxy.org", "https://gh-proxy.org/", true, true, true, false, false),
            new FileMirror("gh-proxy.com", "gh-proxy.com", "https://gh-proxy.com/", true, true, true, true, false),
            new FileMirror("github.chenc.dev", "chenc.dev", "https://github.chenc.dev/", true, true, true, false, false),
            new FileMirror("ghproxy.mirror.skybyte.me", "skybyte.me", "https://ghproxy.mirror.skybyte.me/", true, true, true, false, false),
            new FileMirror("github.cnxiaobai.com", "cnxiaobai", "https://github.cnxiaobai.com/", true, true, true, false, false),
            new FileMirror("ghproxy.icu", "ghproxy.icu", "https://ghproxy.icu/", true, true, true, false, false),
            new FileMirror("ghproxy.net", "ghproxy.net", "https://ghproxy.net/", true, true, true, false, false),
            new FileMirror("gitproxy.127731.xyz", "gitproxy.127731", "https://gitproxy.127731.xyz/", true, true, true, false, false),
            new FileMirror("githubfast.com", "GitHubFast（网页+文件）", "https://githubfast.com/", true, true, true, false, true)
        };

        public static FileMirror Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var m in All) if (m.Id == id) return m;
            return null;
        }
    }

    public static class MirrorManager
    {
        private static readonly object _lock = new object();
        private static bool _probing;
        private static string _preferredDownload = "";
        private static string _preferredRaw = "";
        private static string _preferredClone = "";
        private static string _preferredApi = "";

        public static bool IsProbing { get { lock (_lock) return _probing; } }
        public static bool ProbeDone;
        public static double WebMs = -1;
        public static int WebStatus; // 0 unknown, 1 ok, 2 failed
        public static double DirectMs = -1;
        public static int DirectStatus;

        public static event Action<FileMirror> OnMirrorUpdated; // raised from worker threads
        public static event Action OnProbeFinished;

        public static void Init(Settings s)
        {
            _preferredDownload = s.BestDownload ?? "";
            _preferredRaw = s.BestRaw ?? "";
            _preferredClone = s.BestClone ?? "";
            _preferredApi = s.BestApi ?? "";
        }

        public static void SavePreferences(Settings s)
        {
            s.BestDownload = _preferredDownload;
            s.BestRaw = _preferredRaw;
            s.BestClone = _preferredClone;
            s.BestApi = _preferredApi;
        }

        private static void Raise(FileMirror m)
        {
            try { var h = OnMirrorUpdated; if (h != null) h(m); } catch { }
        }

        private static void RaiseDone()
        {
            try { var h = OnProbeFinished; if (h != null) h(); } catch { }
        }

        public static void ProbeAllAsync()
        {
            lock (_lock)
            {
                if (_probing) return;
                _probing = true;
            }
            Thread t = new Thread(new ThreadStart(delegate
            {
                try
                {
                    ProbeAllCore();
                }
                catch (Exception ex)
                {
                    Log.Error("镜像体检异常", ex);
                }
                finally
                {
                    lock (_lock) { _probing = false; }
                    ProbeDone = true;
                    RaiseDone();
                }
            }));
            t.IsBackground = true;
            t.Name = "MirrorProbe";
            t.Start();
        }

        public static void ProbeAllSync()
        {
            lock (_lock)
            {
                if (_probing) return;
                _probing = true;
            }
            try { ProbeAllCore(); }
            finally
            {
                lock (_lock) { _probing = false; }
                ProbeDone = true;
            }
        }

        private static void ProbeAllCore()
        {
            Log.Info("开始线路体检（" + Mirrors.All.Length + " 条文件线路 + 网页镜像 + 直连）");
            foreach (var m in Mirrors.All)
            {
                m.Status = 0;
                m.Error = "";
            }
            WebStatus = 0; WebMs = -1;
            DirectStatus = 0; DirectMs = -1;
            int total = Mirrors.All.Length + 2;
            var done = new CountdownEvent(total);
            foreach (var m in Mirrors.All)
            {
                var mirror = m;
                ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    try { ProbeMirror(mirror); }
                    catch (Exception ex) { mirror.Status = 2; mirror.Error = ex.Message; }
                    Raise(mirror);
                    try { done.Signal(); } catch { }
                });
            }
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try { ProbeWebMirror(); }
                catch (Exception ex) { WebStatus = 2; WebMs = -1; Log.Warn("网页镜像探测异常: " + ex.Message); }
                try { done.Signal(); } catch { }
            });
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try { ProbeDirect(); }
                catch { DirectStatus = 2; DirectMs = -1; }
                try { done.Signal(); } catch { }
            });
            bool finished = done.Wait(45000);
            ChooseBest();
            Log.Info("线路体检完成" + (finished ? "" : "（部分线路超时）") + "：" + DescribeBest());
        }

        public static void ProbeMirror(FileMirror m)
        {
            m.Status = 2;
            m.RawMs = -1;
            m.SpeedKBps = -1;
            m.DownloadOk = false;
            m.ApiOk = false;
            m.ApiMs = -1;
            m.Error = "";

            // 1) raw probe (small text), two attempts because public mirrors are flaky
            bool rawOk = false;
            for (int attempt = 0; attempt < 2 && !rawOk; attempt++)
            {
                try
                {
                    string url = m.AcceleratedUrl(Mirrors.RawProbeUrl);
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.UserAgent = AppInfo.UserAgent;
                    req.Timeout = 9000;
                    req.ReadWriteTimeout = 9000;
                    req.AllowAutoRedirect = true;
                    req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                    var sw = Stopwatch.StartNew();
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var stream = resp.GetResponseStream())
                    {
                        byte[] buf = new byte[8192];
                        int total = 0;
                        int n;
                        while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += n;
                            if (total > 200000) break;
                        }
                        sw.Stop();
                        if ((int)resp.StatusCode == 200 && total > 1000)
                        {
                            rawOk = true;
                            m.RawMs = sw.Elapsed.TotalMilliseconds;
                            m.Error = "";
                        }
                        else m.Error = "raw HTTP " + (int)resp.StatusCode + " / " + total + "B";
                    }
                }
                catch (Exception ex)
                {
                    m.Error = "raw " + ShortError(ex);
                    if (attempt == 0) Thread.Sleep(300);
                }
            }
            m.Status = rawOk ? 1 : 2;

            // 2) download probe (range, up to ~320KB, 9s)
            if (m.Download && rawOk)
            {
                try
                {
                    string url = m.AcceleratedUrl(Mirrors.DownloadProbeUrl);
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.UserAgent = AppInfo.UserAgent;
                    req.Timeout = 9000;
                    req.ReadWriteTimeout = 9000;
                    req.AllowAutoRedirect = true;
                    req.AddRange(0, 327679);
                    req.AutomaticDecompression = DecompressionMethods.None;
                    var sw = Stopwatch.StartNew();
                    long total = 0;
                    try
                    {
                        using (var resp = (HttpWebResponse)req.GetResponse())
                        using (var stream = resp.GetResponseStream())
                        {
                            byte[] buf = new byte[16384];
                            int n;
                            while (total < 340000 && (n = stream.Read(buf, 0, buf.Length)) > 0)
                            {
                                total += n;
                            }
                        }
                    }
                    catch (WebException wex)
                    {
                        // partial data before timeout still tells us the mirror can serve files
                        if (wex.Status != WebExceptionStatus.Timeout && wex.Status != WebExceptionStatus.RequestCanceled)
                        {
                            // keep stats if some bytes arrived, otherwise record error
                        }
                    }
                    sw.Stop();
                    double sec = Math.Max(sw.Elapsed.TotalSeconds, 0.05);
                    if (total >= 65536)
                    {
                        m.DownloadOk = true;
                        m.SpeedKBps = total / 1024.0 / sec;
                    }
                    else if (string.IsNullOrEmpty(m.Error)) m.Error = "download无数据";
                }
                catch (Exception ex)
                {
                    if (string.IsNullOrEmpty(m.Error)) m.Error = "download " + ShortError(ex);
                }
            }

            // 3) API probe
            if (m.Api && rawOk)
            {
                try
                {
                    string url = m.AcceleratedUrl(Mirrors.ApiProbeUrl);
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.UserAgent = AppInfo.UserAgent;
                    req.Timeout = 8000;
                    req.ReadWriteTimeout = 8000;
                    req.AllowAutoRedirect = true;
                    req.Accept = "application/vnd.github+json";
                    var sw = Stopwatch.StartNew();
                    string body;
                    int code = 0;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var stream = resp.GetResponseStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        code = (int)resp.StatusCode;
                        body = reader.ReadToEnd();
                    }
                    sw.Stop();
                    if (code == 200 && body.IndexOf("Hello-World", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        m.ApiOk = true;
                        m.ApiMs = sw.Elapsed.TotalMilliseconds;
                    }
                }
                catch { }
            }
        }

        private static string ShortError(Exception ex)
        {
            var wex = ex as WebException;
            if (wex != null) return wex.Status.ToString();
            return ex.GetType().Name + ": " + ex.Message;
        }

        private static void ProbeWebMirror()
        {
            // Use a lightweight repo page with gzip via the CLI-compatible UA.
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(Mirrors.WebMirrorBase + Mirrors.WebProbePath);
                req.UserAgent = AppInfo.UserAgent;
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                req.AllowAutoRedirect = true;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                var sw = Stopwatch.StartNew();
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                {
                    int total = 0;
                    byte[] buf = new byte[16384];
                    int n;
                    while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                    {
                        total += n;
                        if (total > 500000) break;
                    }
                    sw.Stop();
                    if ((int)resp.StatusCode == 200 && total > 20000)
                    {
                        WebMs = sw.Elapsed.TotalMilliseconds;
                        WebStatus = 1;
                    }
                    else { WebStatus = 2; WebMs = -1; }
                }
            }
            catch (Exception ex)
            {
                WebStatus = 2; WebMs = -1;
                Log.Warn("网页镜像不可用: " + ShortError(ex));
            }
        }

        private static void ProbeDirect()
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://github.com/");
                req.UserAgent = AppInfo.UserAgent;
                req.Timeout = 7000;
                req.ReadWriteTimeout = 7000;
                req.AllowAutoRedirect = true;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                var sw = Stopwatch.StartNew();
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                {
                    int total = 0;
                    byte[] buf = new byte[8192];
                    int n;
                    while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                    {
                        total += n;
                        if (total > 100000) break;
                    }
                    sw.Stop();
                    if ((int)resp.StatusCode == 200 && total > 5000)
                    {
                        DirectMs = sw.Elapsed.TotalMilliseconds;
                        DirectStatus = 1;
                    }
                    else { DirectStatus = 2; DirectMs = -1; }
                }
            }
            catch
            {
                DirectStatus = 2; DirectMs = -1;
            }
        }

        private static void ChooseBest()
        {
            FileMirror bestDownload = null, bestRaw = null, bestClone = null, bestApi = null;
            foreach (var m in Mirrors.All)
            {
                if (m.Status == 1)
                {
                    if (m.Raw && (bestRaw == null || m.RawMs < bestRaw.RawMs)) bestRaw = m;
                    if (m.Api && m.ApiOk && (bestApi == null || m.ApiMs < bestApi.ApiMs)) bestApi = m;
                    if (m.Clone && (bestClone == null || ScoreClone(m) > ScoreClone(bestClone))) bestClone = m;
                }
                if (m.Status == 1 && m.Download && m.DownloadOk)
                {
                    if (bestDownload == null || m.SpeedKBps > bestDownload.SpeedKBps) bestDownload = m;
                }
            }
            if (bestDownload == null)
            {
                // fall back to any mirror that answered raw
                foreach (var m in Mirrors.All)
                    if (m.Status == 1 && m.Download && (bestDownload == null || m.RawMs < bestDownload.RawMs)) bestDownload = m;
            }
            if (bestDownload != null) _preferredDownload = bestDownload.Id;
            if (bestRaw != null) _preferredRaw = bestRaw.Id;
            if (bestClone != null) _preferredClone = bestClone.Id;
            if (bestApi != null) _preferredApi = bestApi.Id;
            if (string.IsNullOrEmpty(_preferredApi)) _preferredApi = "gh-proxy.com";
        }

        private static double ScoreClone(FileMirror m)
        {
            double speed = m.DownloadOk ? m.SpeedKBps : 0;
            double raw = m.RawMs > 0 ? m.RawMs : 5000;
            return speed - raw / 100.0;
        }

        private static string DescribeBest()
        {
            return string.Format("网页镜像={0} | 下载={1} | Raw={2} | Clone={3} | API={4}",
                WebStatus == 1 ? string.Format("OK {0:0}ms", WebMs) : "不可用",
                PreferredDownloadName(), PreferredRawName(), PreferredCloneName(), PreferredApiName());
        }

        private static string PreferredDownloadName() { var m = BestDownload(false); return m == null ? "-" : m.Id; }
        private static string PreferredRawName() { var m = BestRaw(false); return m == null ? "-" : m.Id; }
        private static string PreferredCloneName() { var m = BestClone(false); return m == null ? "-" : m.Id; }
        private static string PreferredApiName() { var m = BestApi(false); return m == null ? "-" : m.Id; }

        private static FileMirror FirstByDefaultOrder(bool requireDownload)
        {
            string[] order = { "gh-proxy.com", "gh-proxy.org", "cdn.gh-proxy.org", "ghproxy.imciel.com", "githubfast.com" };
            foreach (string id in order)
            {
                var m = Mirrors.Find(id);
                if (m == null) continue;
                if (requireDownload && !m.Download) continue;
                return m;
            }
            return Mirrors.All[0];
        }

        public static FileMirror BestDownload() { return BestDownload(true); }
        public static FileMirror BestRaw() { return BestRaw(true); }
        public static FileMirror BestClone() { return BestClone(true); }
        public static FileMirror BestApi() { return BestApi(true); }

        public static FileMirror BestDownload(bool allowUnknown)
        {
            lock (_lock)
            {
                var p = Mirrors.Find(_preferredDownload);
                if (p != null && p.Status == 1 && (p.DownloadOk || !ProbeDone)) return p;
                if (ProbeDone)
                {
                    FileMirror best = null;
                    foreach (var m in Mirrors.All)
                        if (m.Status == 1 && m.Download && m.DownloadOk && (best == null || m.SpeedKBps > best.SpeedKBps)) best = m;
                    if (best != null) return best;
                    foreach (var m in Mirrors.All)
                        if (m.Status == 1 && m.Download && (best == null || m.RawMs < best.RawMs)) best = m;
                    if (best != null) return best;
                }
                if (allowUnknown) return FirstByDefaultOrder(true);
                return null;
            }
        }

        public static FileMirror BestRaw(bool allowUnknown)
        {
            lock (_lock)
            {
                var p = Mirrors.Find(_preferredRaw);
                if (p != null && p.Status == 1) return p;
                if (ProbeDone)
                {
                    FileMirror best = null;
                    foreach (var m in Mirrors.All)
                        if (m.Status == 1 && m.Raw && (best == null || m.RawMs < best.RawMs)) best = m;
                    if (best != null) return best;
                }
                return allowUnknown ? FirstByDefaultOrder(false) : null;
            }
        }

        public static FileMirror BestClone(bool allowUnknown)
        {
            lock (_lock)
            {
                var p = Mirrors.Find(_preferredClone);
                if (p != null && p.Status == 1 && p.Clone) return p;
                if (ProbeDone)
                {
                    FileMirror best = null;
                    foreach (var m in Mirrors.All)
                        if (m.Status == 1 && m.Clone && (best == null || ScoreClone(m) > ScoreClone(best))) best = m;
                    if (best != null) return best;
                }
                return allowUnknown ? FirstByDefaultOrder(false) : null;
            }
        }

        private static FileMirror BestApi(bool allowUnknown)
        {
            lock (_lock)
            {
                var p = Mirrors.Find(_preferredApi);
                if (p != null && p.Status == 1 && p.Api && p.ApiOk) return p;
                if (ProbeDone)
                {
                    FileMirror best = null;
                    foreach (var m in Mirrors.All)
                        if (m.Status == 1 && m.Api && m.ApiOk && (best == null || m.ApiMs < best.ApiMs)) best = m;
                    if (best != null) return best;
                }
                if (allowUnknown) { var m = Mirrors.Find("gh-proxy.com"); if (m != null) return m; }
                return null;
            }
        }

        public static void ReportFailure(FileMirror m)
        {
            if (m == null) return;
            lock (_lock)
            {
                m.Status = 2;
                m.Error = "运行时失败";
                if (_preferredDownload == m.Id) _preferredDownload = "";
                if (_preferredRaw == m.Id) _preferredRaw = "";
                if (_preferredClone == m.Id) _preferredClone = "";
                if (_preferredApi == m.Id) _preferredApi = "";
            }
            Raise(m);
        }

        /// <summary>Ordered candidate list for a task; starts from preferred, then other healthy mirrors, then fallbacks.</summary>
        public static List<FileMirror> Candidates(bool needDownload, bool needClone)
        {
            var list = new List<FileMirror>();
            var preferred = needDownload ? BestDownload(false) : (needClone ? BestClone(false) : BestRaw(false));
            if (preferred != null && (!needDownload || preferred.Download) && (!needClone || preferred.Clone)) list.Add(preferred);
            var rest = Mirrors.All
                .Where(delegate(FileMirror m)
                {
                    return m.Status == 1 &&
                           (!needDownload || (m.Download && m.DownloadOk)) &&
                           (!needClone || m.Clone);
                })
                .OrderByDescending(delegate(FileMirror m) { return needDownload ? m.SpeedKBps : (m.DownloadOk ? m.SpeedKBps : 0); })
                .ThenBy(delegate(FileMirror m) { return m.RawMs; })
                .ToList();
            foreach (var m in rest) if (!list.Contains(m)) list.Add(m);
            // anything with raw ok
            foreach (var m in Mirrors.All)
            {
                if (list.Contains(m)) continue;
                if (m.Status == 1 && m.Raw && (!needDownload || m.Download) && (!needClone || m.Clone)) list.Add(m);
            }
            if (list.Count == 0)
            {
                // never probed / all failed: defaults
                string[] order = { "gh-proxy.com", "gh-proxy.org", "cdn.gh-proxy.org", "ghproxy.imciel.com", "githubfast.com" };
                foreach (string id in order)
                {
                    var m = Mirrors.Find(id);
                    if (m != null && (!needDownload || m.Download) && (!needClone || m.Clone)) list.Add(m);
                }
            }
            return list;
        }
    }
}
