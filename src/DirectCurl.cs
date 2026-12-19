using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace GitHubSmooth
{
    public class DirectHttpResponse
    {
        public int Status;
        public byte[] Body = new byte[0];
        public string ContentType = "";
        public string Location = "";
        public string RetryAfter = "";
        public string ContentDisposition = "";
        public List<string> SetCookies = new List<string>();
        public string Error = "";
        public int CurlExit = -1;
        public string Ip = "";
        public int RawHttpCode; // HTTP status curl saw, even if curl later timed out
    }

    /// <summary>
    /// Direct-to-GitHub HTTP client used by the official (login) channel.
    /// The local DNS for github.com is polluted and direct connectivity is flaky, so this class:
    ///   * resolves clean A records over DoH (223.5.5.5),
    ///   * keeps a pool of known GitHub IPs,
    ///   * connects with curl.exe + SNI via --resolve to a chosen IP,
    ///   * races several candidate IPs for GET/HEAD (first complete response wins) and remembers the good IP,
    ///   * for POST/write requests uses the remembered good IP (or tries safe fallbacks).
    /// Cookies and bodies are passed to curl over stdin (not the command line); temp files are deleted.
    /// </summary>
    public static class DirectCurl
    {
        private static readonly object _cacheLock = new object();
        private static readonly Dictionary<string, List<string>> _dohCache = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> _dohTime = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, string> _goodIp = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, string[]> _known = new ConcurrentDictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        static DirectCurl()
        {
            _known["github.com"] = new string[]
            {
                "20.27.177.113", "20.247.166.64", "20.205.243.166", "57.155.223.240", "20.200.245.247",
                "140.82.112.3", "140.82.113.3", "140.82.114.3", "20.26.156.215", "20.6.7.17", "20.201.28.151",
                "20.207.73.82", "20.233.83.145", "20.29.134.23", "20.87.245.6", "20.248.137.48"
            };
            _known["api.github.com"] = new string[]
            {
                "20.205.243.168", "20.247.166.64", "20.6.7.18", "20.27.177.113", "20.200.245.247"
            };
            _known["raw.githubusercontent.com"] = new string[]
            {
                "185.199.108.133", "185.199.109.133", "185.199.110.133", "185.199.111.133"
            };
            _known["objects.githubusercontent.com"] = new string[]
            {
                "185.199.108.133", "185.199.109.133", "185.199.110.133", "185.199.111.133"
            };
            _known["codeload.github.com"] = new string[]
            {
                "20.6.7.16", "57.155.223.241", "20.205.243.167", "20.247.166.64"
            };
        }

        public static string CurlPath
        {
            get
            {
                try
                {
                    string sys = Path.Combine(Environment.SystemDirectory, "curl.exe");
                    if (File.Exists(sys)) return sys;
                }
                catch { }
                try
                {
                    string path = Environment.GetEnvironmentVariable("PATH") ?? "";
                    foreach (string dir in path.Split(';'))
                    {
                        if (dir.Trim().Length == 0) continue;
                        try
                        {
                            string p = Path.Combine(dir.Trim(), "curl.exe");
                            if (File.Exists(p)) return p;
                        }
                        catch { }
                    }
                }
                catch { }
                return null;
            }
        }

        private sealed class Candidate
        {
            public string Ip;
        }

        private static List<string> GetCandidates(string host)
        {
            var list = new List<string>();
            string good;
            if (_goodIp.TryGetValue(host, out good) && !string.IsNullOrEmpty(good)) list.Add(good);
            foreach (string ip in ResolveDoh(host))
            {
                if (!list.Contains(ip)) list.Add(ip);
            }
            string[] known;
            if (_known.TryGetValue(host, out known))
            {
                foreach (string ip in known) if (!list.Contains(ip)) list.Add(ip);
            }
            return list;
        }

        private static List<string> ResolveDoh(string host)
        {
            lock (_cacheLock)
            {
                List<string> cached;
                DateTime t;
                if (_dohCache.TryGetValue(host, out cached) && _dohTime.TryGetValue(host, out t) && (DateTime.UtcNow - t).TotalSeconds < 120)
                    return new List<string>(cached);
            }
            var ips = new List<string>();
            string[] endpoints = { "https://223.5.5.5/resolve?name=", "https://223.6.6.6/resolve?name=" };
            foreach (string ep in endpoints)
            {
                try
                {
                    string url = ep + Uri.EscapeDataString(host) + "&type=A";
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.UserAgent = AppInfo.UserAgent;
                    req.Timeout = 5000;
                    req.ReadWriteTimeout = 5000;
                    req.Accept = "application/json";
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var stream = resp.GetResponseStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string json = reader.ReadToEnd();
                        var obj = Json.ParseObject(json);
                        if (obj != null && obj.ContainsKey("Answer") && obj["Answer"] != null)
                        {
                            var seq = obj["Answer"] as System.Collections.IEnumerable;
                            if (seq != null)
                            {
                                foreach (object it in seq)
                                {
                                    var d = it as Dictionary<string, object>;
                                    if (d == null) continue;
                                    string type = d.ContainsKey("type") ? Convert.ToString(d["type"]) : "";
                                    string data = d.ContainsKey("data") ? Convert.ToString(d["data"]) : "";
                                    if (type == "1" && !string.IsNullOrEmpty(data) && !ips.Contains(data)) ips.Add(data);
                                }
                            }
                        }
                    }
                    if (ips.Count > 0) break;
                }
                catch { }
            }
            lock (_cacheLock)
            {
                _dohCache[host] = ips;
                _dohTime[host] = DateTime.UtcNow;
            }
            return ips;
        }

        /// <summary>Issue one HTTP(S) request. GET/HEAD race candidate IPs; writes prefer the remembered good IP.</summary>
        public static DirectHttpResponse Request(string url, string method, Dictionary<string, string> headers, byte[] body, int timeoutSec)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != UriSchemes.Https) return new DirectHttpResponse { Status = 0, Error = "bad url" };
            if (string.IsNullOrEmpty(method)) method = "GET";
            method = method.ToUpperInvariant();
            bool readOnly = method == "GET" || method == "HEAD";
            if (readOnly) return RaceGet(uri, method, headers, body, timeoutSec);
            // Writes: first race a harmless GET on the same host to learn a currently-working IP,
            // then send the POST/PUT only to that IP (never to several IPs at once, to avoid double submits).
            try
            {
                var probeUri = new Uri("https://" + uri.Host + "/robots.txt");
                RaceGet(probeUri, "GET", null, null, Math.Min(timeoutSec, 12));
            }
            catch { }
            return Sequential(uri, method, headers, body, timeoutSec);
        }

        private static DirectHttpResponse RaceGet(Uri uri, string method, Dictionary<string, string> headers, byte[] body, int timeoutSec)
        {
            List<string> all = GetCandidates(uri.Host);
            if (all.Count == 0) return new DirectHttpResponse { Status = 0, Error = "no candidate IPs for " + uri.Host };
            List<string> candidates = all.Take(6).ToList();
            var winner = new DirectHttpResponse[1];
            using (var done = new CountdownEvent(candidates.Count))
            {
                foreach (string ip in candidates)
                {
                    string ipCopy = ip;
                    ThreadPool.QueueUserWorkItem(delegate(object state)
                    {
                        try
                        {
                            DirectHttpResponse r = RunOnce(uri, ipCopy, method, headers, body, timeoutSec);
                            if (r.Status > 0 && r.CurlExit == 0)
                            {
                                lock (winner)
                                {
                                    if (winner[0] == null)
                                    {
                                        winner[0] = r;
                                        _goodIp[uri.Host] = ipCopy;
                                    }
                                }
                            }
                        }
                        catch { }
                        finally { try { done.Signal(); } catch { } }
                    });
                }
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < (timeoutSec + 4) * 1000L)
                {
                    lock (winner)
                    {
                        if (winner[0] != null) return winner[0];
                    }
                    if (done.IsSet) break;
                    Thread.Sleep(50);
                }
                lock (winner)
                {
                    if (winner[0] != null) return winner[0];
                }
            }
            return new DirectHttpResponse { Status = 0, Error = "all candidate IPs failed", CurlExit = -1 };
        }

        private static DirectHttpResponse Sequential(Uri uri, string method, Dictionary<string, string> headers, byte[] body, int timeoutSec)
        {
            List<string> candidates = GetCandidates(uri.Host);
            if (candidates.Count == 0) return new DirectHttpResponse { Status = 0, Error = "no candidate IPs for " + uri.Host };
            int tried = 0;
            DirectHttpResponse last = null;
            foreach (string ip in candidates)
            {
                if (tried >= 4) break;
                tried++;
                DirectHttpResponse r = RunOnce(uri, ip, method, headers, body, timeoutSec);
                last = r;
                if (r.CurlExit == 0 && r.Status > 0)
                {
                    _goodIp[uri.Host] = ip;
                    try { Log.Info("官方直连写请求成功: " + method + " " + uri.Host + uri.AbsolutePath + " via " + ip); } catch { }
                    return r;
                }
                try { Log.Warn("官方直连写请求失败: " + method + " " + uri.Host + uri.AbsolutePath + " via " + ip + " :: " + r.Error); } catch { }
                // Only retry another IP when the HTTP request was certainly never sent
                // (connection/TLS failure, or timeout before any HTTP status arrived). Safe for POST.
                bool neverSent = r.CurlExit == 6 || r.CurlExit == 7 || r.CurlExit == 35 || (r.CurlExit == 28 && r.RawHttpCode == 0);
                if (!neverSent) break;
            }
            string dummy;
            _goodIp.TryRemove(uri.Host, out dummy);
            return last ?? new DirectHttpResponse { Status = 0, Error = "no candidate IPs" };
        }

        private static string ConfigQuote(string value)
        {
            if (value == null) return "";
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
        }

        private static string ConfigPath(string path)
        {
            return path.Replace("\\", "/").Replace("\"", "\\\"");
        }

        private static DirectHttpResponse RunOnce(Uri uri, string ip, string method, Dictionary<string, string> headers, byte[] body, int timeoutSec)
        {
            var resp = new DirectHttpResponse();
            resp.Ip = ip;
            string curl = CurlPath;
            if (string.IsNullOrEmpty(curl)) { resp.Status = 0; resp.Error = "curl.exe not found"; return resp; }
            string dir = Path.Combine(Paths.DataDir, "tmp");
            string id = Guid.NewGuid().ToString("N");
            string bodyFile = Path.Combine(dir, id + ".body");
            string hdrFile = Path.Combine(dir, id + ".hdr");
            string postFile = Path.Combine(dir, id + ".post");
            try
            {
                Directory.CreateDirectory(dir);
                bool hasBody = body != null && body.Length > 0 && method != "GET" && method != "HEAD";
                if (hasBody) File.WriteAllBytes(postFile, body);

                var cfg = new StringBuilder();
                cfg.AppendLine("url = \"" + ConfigQuote(uri.AbsoluteUri) + "\"");
                cfg.AppendLine("resolve = \"" + uri.Host + ":443:" + ip + "\"");
                cfg.AppendLine("max-time = " + timeoutSec.ToString(CultureInfo.InvariantCulture));
                cfg.AppendLine("connect-timeout = 5");
                cfg.AppendLine("silent");
                cfg.AppendLine("show-error");
                cfg.AppendLine("compressed");
                cfg.AppendLine("ssl-no-revoke");
                cfg.AppendLine("http1.1");
                cfg.AppendLine("output = \"" + ConfigPath(bodyFile) + "\"");
                cfg.AppendLine("dump-header = \"" + ConfigPath(hdrFile) + "\"");
                cfg.AppendLine("write-out = \"%{http_code}\"");
                cfg.AppendLine("header = \"Expect:\"");
                if (method == "HEAD") cfg.AppendLine("head");
                else if (method != "GET") cfg.AppendLine("request = \"" + method + "\"");
                if (hasBody) cfg.AppendLine("data-binary = \"@" + ConfigPath(postFile) + "\"");
                else if (method == "POST") cfg.AppendLine("data = \"\"");
                if (headers != null)
                {
                    foreach (var kv in headers)
                    {
                        if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                        if (kv.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
                        if (kv.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                        cfg.AppendLine("header = \"" + ConfigQuote(kv.Key + ": " + kv.Value) + "\"");
                    }
                }

                var psi = new ProcessStartInfo();
                psi.FileName = curl;
                psi.Arguments = "-K -";
                psi.UseShellExecute = false;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                using (var p = Process.Start(psi))
                {
                    p.StandardInput.Write(cfg.ToString());
                    p.StandardInput.Close();
                    string stdout = p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit((timeoutSec + 12) * 1000))
                    {
                        try { p.Kill(); } catch { }
                        resp.Status = 0; resp.Error = "curl timeout"; resp.CurlExit = 28;
                        return resp;
                    }
                    p.WaitForExit();
                    resp.CurlExit = p.ExitCode;
                    resp.Error = (stderr ?? "").Trim();
                    int code;
                    int.TryParse((stdout ?? "").Trim(), out code);
                    resp.Status = code;
                    resp.RawHttpCode = code;
                    if (p.ExitCode != 0 || code <= 0)
                    {
                        if (resp.Error.Length == 0) resp.Error = "curl exit " + p.ExitCode;
                        return resp;
                    }
                    if (File.Exists(hdrFile))
                    {
                        ParseHeaders(File.ReadAllText(hdrFile, Encoding.UTF8), resp);
                    }
                    if (File.Exists(bodyFile)) resp.Body = File.ReadAllBytes(bodyFile);
                    else resp.Body = new byte[0];
                    return resp;
                }
            }
            catch (Exception ex)
            {
                resp.Status = 0;
                resp.Error = ex.GetType().Name + ": " + ex.Message;
                return resp;
            }
            finally
            {
                try { if (File.Exists(bodyFile)) File.Delete(bodyFile); } catch { }
                try { if (File.Exists(hdrFile)) File.Delete(hdrFile); } catch { }
                try { if (File.Exists(postFile)) File.Delete(postFile); } catch { }
            }
        }

        private static void ParseHeaders(string text, DirectHttpResponse resp)
        {
            resp.ContentType = "";
            resp.Location = "";
            resp.RetryAfter = "";
            resp.ContentDisposition = "";
            resp.SetCookies.Clear();
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            foreach (string raw in lines)
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;
                if (line.StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase))
                {
                    // new response block (e.g. after 100 Continue): reset collected headers
                    resp.ContentType = "";
                    resp.Location = "";
                    resp.RetryAfter = "";
                    resp.ContentDisposition = "";
                    resp.SetCookies.Clear();
                    continue;
                }
                int idx = line.IndexOf(':');
                if (idx <= 0) continue;
                string key = line.Substring(0, idx).Trim();
                string val = line.Substring(idx + 1).Trim();
                if (key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) resp.ContentType = val;
                else if (key.Equals("Location", StringComparison.OrdinalIgnoreCase)) resp.Location = val;
                else if (key.Equals("Retry-After", StringComparison.OrdinalIgnoreCase)) resp.RetryAfter = val;
                else if (key.Equals("Content-Disposition", StringComparison.OrdinalIgnoreCase)) resp.ContentDisposition = val;
                else if (key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) resp.SetCookies.Add(val);
            }
        }

        private static class UriSchemes
        {
            public const string Https = "https";
        }
    }
}
