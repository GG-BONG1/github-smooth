using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace GitHubSmooth
{
    internal class HttpResult
    {
        public int Status;            // 0 = network error
        public string ContentType = "";
        public byte[] Body = new byte[0];
        public string Location = "";
        public string RetryAfter = "";
        public string Error = "";
        public long ElapsedMs;
        public List<string> SetCookies = new List<string>();
        public string ContentDisposition = "";
        public string FinalUrl = "";
    }

    internal class HtmlCacheEntry
    {
        public byte[] Bytes;
        public string ContentType;
        public int Status;
        public DateTime When;
    }

    /// <summary>
    /// Local read-only GitHub gateway. The browser talks to http://127.0.0.1:port,
    /// the gateway fetches HTML from the GitHubFast mirror, rewrites links/assets to local routes,
    /// proxies static assets through fast mirrors, and reroutes file downloads to the best file mirror.
    /// </summary>
    public class Gateway : IDisposable
    {
        private MiniHttpServer _server;
        public int Port { get; private set; }

        // Per-request view: 127.0.0.1 = read-only mirror channel, localhost = official (logged-in) channel.
        [ThreadStatic] private static string _tlsBase;
        [ThreadStatic] private static bool _tlsOfficial;

        /// <summary>Base URL for the current request's origin; falls back to the read-only mirror origin.</summary>
        public string BaseUrl { get { return _tlsBase ?? ("http://127.0.0.1:" + Port); } }
        public string MirrorBaseUrl { get { return "http://127.0.0.1:" + Port; } }
        public string OfficialBaseUrl { get { return "http://localhost:" + Port; } }
        public bool OfficialMode { get { return _tlsOfficial; } }

        private readonly ConcurrentDictionary<string, HtmlCacheEntry> _htmlCache = new ConcurrentDictionary<string, HtmlCacheEntry>();
        private readonly ConcurrentDictionary<string, object> _locks = new ConcurrentDictionary<string, object>();
        private readonly ConcurrentDictionary<string, string> _latestTagCache = new ConcurrentDictionary<string, string>();

        private static readonly Regex ArchiveRegex = new Regex(@"^/([^/]+)/([^/]+)/archive/(.+)$", RegexOptions.Compiled);
        private static readonly Regex ReleaseRegex = new Regex(@"^/([^/]+)/([^/]+)/releases/download/(.+)$", RegexOptions.Compiled);
        private static readonly Regex LatestReleaseRegex = new Regex(@"^/([^/]+)/([^/]+)/releases/latest/download/(.+)$", RegexOptions.Compiled);
        private static readonly Regex LegacyArchiveRegex = new Regex(@"^/([^/]+)/([^/]+)/(zipball|tarball)/(.+)$", RegexOptions.Compiled);
        private static readonly Regex RepoRawRegex = new Regex(@"^/([^/]+)/([^/]+)/raw/(.+)$", RegexOptions.Compiled);
        private static readonly Regex BlockedRepoRegex = new Regex(@"^/[^/]+/[^/]+/(settings|issues/new|pulls/new|compare)(/|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public Gateway()
        {
            try
            {
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.DefaultConnectionLimit = 64;
            }
            catch { }
        }

        public bool Start(int preferredPort, out string error)
        {
            error = "";
            int bound;
            _server = new MiniHttpServer(Handle);
            if (!_server.Start(preferredPort, out bound, out error))
            {
                _server = null;
                return false;
            }
            Port = bound;
            Log.Info("本地加速网关已启动: " + BaseUrl);
            return true;
        }

        public void Stop()
        {
            try { if (_server != null) _server.Stop(); } catch { }
            _server = null;
        }

        public void Dispose() { Stop(); }

        private void Handle(GatewayContext ctx)
        {
            var req = ctx.Request;

            // Origin decides the channel:
            //   http://127.0.0.1:port  -> read-only public channel (mirror, no credentials)
            //   http://localhost:port  -> official channel (direct github.com; login/write allowed; credentials only reach GitHub)
            string hostHeader = req.Header("Host");
            string hostOnly = hostHeader;
            int hostColon = hostOnly.LastIndexOf(':');
            if (hostColon > 0) hostOnly = hostOnly.Substring(0, hostColon);
            hostOnly = hostOnly.Trim().Trim('[', ']').ToLowerInvariant();
            bool official = hostOnly == "localhost";
            _tlsOfficial = official;
            _tlsBase = (official ? "http://localhost:" : "http://127.0.0.1:") + Port;
            try
            {
                HandleCore(ctx, req, official);
            }
            finally
            {
                _tlsOfficial = false;
                _tlsBase = null;
            }
        }

        private void HandleCore(GatewayContext ctx, GatewayRequest req, bool official)
        {
            string raw = req.RawUrl ?? "/";
            if (!raw.StartsWith("/"))
            {
                // absolute-form request target
                try { var u = new Uri(raw); raw = u.PathAndQuery; } catch { raw = "/"; }
                if (!raw.StartsWith("/")) raw = "/" + raw;
            }
            string path = raw;
            string query = "";
            int qi = raw.IndexOf('?');
            if (qi >= 0) { path = raw.Substring(0, qi); query = raw.Substring(qi); }
            string decodedPath;
            try { decodedPath = Uri.UnescapeDataString(path); } catch { decodedPath = path; }
            string method = req.HttpMethod ?? "GET";

            if (path == "/favicon.ico")
            {
                SendBytes(ctx, 204, "image/x-icon", new byte[0], null);
                return;
            }
            if (!official && method != "GET" && method != "HEAD")
            {
                SendLocalPage(ctx, 403, "只读加速模式",
                    "这个只读入口只允许浏览公开页面，不支持登录、发帖、Star、Push 等写操作。",
                    "需要登录/写操作请点主窗口“登录 GitHub（官方）”，或打开 http://localhost:" + Port + "/login —— 官方通道只把请求转发给 github.com，不经过公共镜像。");
                return;
            }

            // ----- local gateway routes -----
            if (path == "/__health") { SendJson(ctx, 200, HealthJson()); return; }
            if (path == "/__about") { SendLocalPage(ctx, 200, "使用说明", AboutText(), null, true); return; }
            if (path.StartsWith("/__asset")) { ServeAsset(ctx, path.Substring("/__asset".Length)); return; }
            if (path.StartsWith("/assets/")) { ServeAsset(ctx, path); return; }
            if (path.StartsWith("/__uc/")) { ServeUserContent(ctx, path.Substring("/__uc".Length) + query); return; }
            if (path.StartsWith("/__avatar/")) { ServeUserContent(ctx, "/avatars" + path.Substring("/__avatar".Length) + query); return; }
            if (path.StartsWith("/__api/"))
            {
                if (official) ProxyApiOfficial(ctx, path.Substring("/__api".Length) + query);
                else ProxyApi(ctx, path.Substring("/__api".Length) + query);
                return;
            }
            if (path.StartsWith("/__raw/"))
            {
                string original = "https://raw.githubusercontent.com" + path.Substring("/__raw".Length) + query;
                if (official) ServeRawOfficial(ctx, original);
                else ServeRawAbsolute(ctx, original);
                return;
            }
            if ((path == "/search" || path == "/search/") && !official) { LocalSearch(ctx, query); return; }

            // ----- read-only mirror channel restrictions -----
            if (!official)
            {
                if (IsBlockedPath(decodedPath))
                {
                    SendLocalPage(ctx, 403, "只读加速 · 登录已禁用",
                        "为了不把账号密码或 Token 交给第三方镜像，这个只读入口不代理登录、注册、设置、通知等需要账号的页面。",
                        "需要登录请点主窗口“登录 GitHub（官方）”，或直接打开 http://localhost:" + Port + "/login —— 官方通道只把请求转发给官方 GitHub（POST、Cookie 都只到 github.com），不经过任何公共镜像。登录态与只读加速入口（127.0.0.1）是两套、互不共享。");
                    return;
                }

                // downloads: hand off to the fast file mirrors
                if (TryServeDownload(ctx, path, query)) return;

                // "Raw" button on file pages: /owner/repo/raw/refs/heads/main/path
                Match rm = RepoRawRegex.Match(path);
                if (rm.Success)
                {
                    string original = "https://raw.githubusercontent.com/" + rm.Groups[1].Value + "/" + rm.Groups[2].Value + "/" + rm.Groups[3].Value;
                    ServeRawAbsolute(ctx, original);
                    return;
                }

                // everything else: HTML page through the web mirror
                ServePage(ctx, path + query);
                return;
            }

            // ----- official channel: everything goes to official github.com, with cookies and POST bodies -----
            Match orm = RepoRawRegex.Match(path);
            if (orm.Success)
            {
                ServeRawOfficial(ctx, "https://github.com" + path + query);
                return;
            }
            ServeOfficialPage(ctx, path + query);
        }

        private static bool IsBlockedPath(string decodedPath)
        {
            string p = (decodedPath ?? "/").ToLowerInvariant();
            string[] prefixes = { "/login", "/signup", "/sessions", "/session", "/logout", "/settings", "/notifications", "/account", "/join", "/welcome", "/sso", "/auth" };
            foreach (string pre in prefixes)
            {
                if (p == pre || p.StartsWith(pre + "/")) return true;
            }
            if (BlockedRepoRegex.IsMatch(p)) return true;
            if (Regex.IsMatch(p, @"^/(organizations|orgs)/[^/]+/settings(/|$)")) return true;
            return false;
        }

        // =====================================================================
        // HTML page handling
        // =====================================================================

        private void ServePage(GatewayContext ctx, string pathAndQuery)
        {
            string key = pathAndQuery;
            HtmlCacheEntry entry;
            if (_htmlCache.TryGetValue(key, out entry))
            {
                if ((DateTime.UtcNow - entry.When).TotalSeconds < 20)
                {
                    SendHtmlEntry(ctx, entry, "HIT");
                    return;
                }
            }

            HttpResult r;
            string currentUrl = Mirrors.WebMirrorBase + pathAndQuery;
            int redirects = 0;
            while (true)
            {
                r = FetchUrl(currentUrl, "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8", 30000, false);
                if (r.Status == 301 || r.Status == 302 || r.Status == 303 || r.Status == 307 || r.Status == 308)
                {
                    redirects++;
                    if (redirects > 5) break;
                    string loc = r.Location;
                    if (string.IsNullOrEmpty(loc)) break;
                    Uri baseUri = new Uri(currentUrl);
                    Uri target;
                    try { target = new Uri(baseUri, loc); } catch { break; }
                    string host = target.Host.ToLowerInvariant();
                    if (host == "githubfast.com" || host == "www.githubfast.com")
                    {
                        currentUrl = Mirrors.WebMirrorBase + target.PathAndQuery;
                        continue;
                    }
                    if (host == "github.com" || host == "www.github.com")
                    {
                        currentUrl = Mirrors.WebMirrorBase + target.PathAndQuery;
                        continue;
                    }
                    if (host == "127.0.0.1" || host == "localhost")
                    {
                        RespondRedirect(ctx, target.PathAndQuery);
                        return;
                    }
                    if (target.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase) ||
                        target.AbsolutePath.StartsWith("/session", StringComparison.OrdinalIgnoreCase))
                    {
                        SendLocalPage(ctx, 403, "只读加速 · 登录已禁用",
                            "目标页面需要 GitHub 登录。为避免账号信息经过第三方镜像，只读入口不代理登录。",
                            "请点主窗口“登录 GitHub（官方）”，或打开 http://localhost:" + Port + "/login —— 官方通道只把请求转发给 github.com，不经过任何公共镜像。");
                        return;
                    }
                    Log.Info("网页镜像跳转到外部地址: " + target.Host);
                    RespondRedirect(ctx, target.AbsoluteUri);
                    return;
                }
                break;
            }

            if (r.Status == 0)
            {
                Log.Warn("网页镜像请求失败: " + key + " :: " + r.Error);
                SendLocalPage(ctx, 502, "网页镜像暂时不可用",
                    "无法从 GitHubFast 镜像读取页面。可能是镜像站限流、网络抖动或镜像维护中。",
                    "错误：" + r.Error + "\n\n可以稍后点击重试，或通过下方按钮使用官方直连。");
                return;
            }
            if (r.Status == 301 || r.Status == 302 || r.Status == 303 || r.Status == 307 || r.Status == 308)
            {
                SendLocalPage(ctx, 502, "页面跳转过多", "镜像返回了太多重定向，已停止。", "最后地址：" + currentUrl);
                return;
            }
            if (r.Status == 429)
            {
                SendLocalPage(ctx, 429, "镜像站限流了",
                    "GitHubFast 对当前出口做了临时限流（GitHub 的二级限流）。通常几分钟后恢复，搜索功能不受影响（本工具用 API 搜索）。",
                    "Retry-After: " + (string.IsNullOrEmpty(r.RetryAfter) ? "未知" : r.RetryAfter) + "\n建议等待 1-5 分钟后刷新本页。");
                return;
            }

            string contentType = string.IsNullOrEmpty(r.ContentType) ? "text/html; charset=utf-8" : r.ContentType;
            if (Util.LooksLikeHtml(contentType) && r.Status < 500)
            {
                string text = DecodeText(r.Body, contentType);
                string rewritten = RewriteHtml(text, true);
                byte[] bytes = Encoding.UTF8.GetBytes(rewritten);
                var e = new HtmlCacheEntry { Bytes = bytes, ContentType = "text/html; charset=utf-8", Status = r.Status, When = DateTime.UtcNow };
                _htmlCache[key] = e;
                TrimHtmlCache();
                SendHtmlEntry(ctx, e, "MISS");
            }
            else
            {
                SendBytes(ctx, r.Status, contentType, r.Body, "private, max-age=30");
            }
        }

        private void TrimHtmlCache()
        {
            if (_htmlCache.Count <= 40) return;
            var old = _htmlCache.OrderBy(delegate(KeyValuePair<string, HtmlCacheEntry> kv) { return kv.Value.When; }).Take(_htmlCache.Count - 30).ToList();
            foreach (var kv in old) { HtmlCacheEntry tmp; _htmlCache.TryRemove(kv.Key, out tmp); }
        }

        private void SendHtmlEntry(GatewayContext ctx, HtmlCacheEntry e, string cacheState)
        {
            byte[] body = e.Bytes;
            bool gzip = AcceptsGzip(ctx);
            if (gzip && body.Length > 1024)
            {
                body = GzipBytes(body);
                ctx.Response.Headers["Content-Encoding"] = "gzip";
            }
            ctx.Response.Headers["Vary"] = "Accept-Encoding";
            ctx.Response.Headers["X-GH-Cache"] = cacheState;
            SendBytes(ctx, e.Status, e.ContentType, body, "private, max-age=15");
        }

        private static string DecodeText(byte[] body, string contentType)
        {
            Encoding enc = Encoding.UTF8;
            try
            {
                Match m = Regex.Match(contentType ?? "", @"charset=([\w\-]+)", RegexOptions.IgnoreCase);
                if (m.Success && !m.Groups[1].Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                {
                    enc = Encoding.GetEncoding(m.Groups[1].Value);
                }
            }
            catch { enc = Encoding.UTF8; }
            string text = enc.GetString(body);
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            return text;
        }

        /// <summary>Rewrite GitHub/GitHubFast URLs in HTML to local gateway URLs.</summary>
        private string RewriteHtml(string html, bool injectBanner)
        {
            if (html == null) return "";
            string b = BaseUrl;

            // Meta CSP would block our injected banner / local routes; drop it.
            html = Regex.Replace(html, @"<meta[^>]*http-equiv\s*=\s*[""']Content-Security-Policy[""'][^>]*>", "", RegexOptions.IgnoreCase);

            html = RewriteHosts(html, b);

            if (injectBanner) html = InjectBanner(html);
            return html;
        }

        /// <summary>Same replacements for JS/CSS/SVG text.</summary>
        private string RewriteText(string text)
        {
            if (text == null) return "";
            return RewriteHosts(text, BaseUrl);
        }

        private string RewriteHosts(string text, string b)
        {
            string t = text;
            // Specific hostnames first.
            t = t.Replace("https://usercontent.githubfast.com", b + "/__uc");
            t = t.Replace("https://assets.githubfast.com", b + "/__asset");
            t = t.Replace("https://github.githubassets.com", b + "/__asset");
            t = t.Replace("https://api.github.com", b + "/__api");
            t = t.Replace("https://raw.githubusercontent.com", b + "/__raw");
            t = t.Replace("https://avatars.githubusercontent.com", b + "/__avatar");
            t = t.Replace("https://githubfast.com", b);
            t = t.Replace("https://www.githubfast.com", b);
            t = t.Replace("http://githubfast.com", b);
            t = t.Replace("https://github.com", b);
            t = t.Replace("https://www.github.com", b);
            t = t.Replace("http://github.com", b);

            // Protocol-relative variants.
            t = t.Replace("//usercontent.githubfast.com", b + "/__uc");
            t = t.Replace("//assets.githubfast.com", b + "/__asset");
            t = t.Replace("//github.githubassets.com", b + "/__asset");
            t = t.Replace("//api.github.com", b + "/__api");
            t = t.Replace("//raw.githubusercontent.com", b + "/__raw");
            t = t.Replace("//avatars.githubusercontent.com", b + "/__avatar");
            t = t.Replace("//githubfast.com", b);
            t = t.Replace("//github.com", b);
            return t;
        }

        private string InjectBanner(string html)
        {
            string banner;
            if (OfficialMode)
            {
                banner =
                    "<div id=\"ghs-bar\" style=\"position:fixed;left:14px;bottom:14px;z-index:2147483647;display:flex;align-items:center;gap:8px;" +
                    "padding:7px 11px;border-radius:10px;background:rgba(13,17,23,.94);color:#e6edf3;border:1px solid rgba(210,153,34,.55);" +
                    "box-shadow:0 6px 22px rgba(0,0,0,.45);font:12px/1.4 system-ui,-apple-system,'Segoe UI','Microsoft YaHei',sans-serif;backdrop-filter:blur(6px);\">" +
                    "<span style=\"color:#f0b429;font-weight:600\">🔐 GitHub 官方登录通道</span>" +
                    "<span style=\"color:#8b949e\">凭据只走官方</span>" +
                    "<a href=\"http://127.0.0.1:" + Port + "/\" style=\"color:#58a6ff;text-decoration:none\">只读加速入口</a>" +
                    "<a href=\"/__about\" target=\"_blank\" style=\"color:#58a6ff;text-decoration:none\">说明</a>" +
                    "</div>";
            }
            else
            {
                banner =
                    "<div id=\"ghs-bar\" style=\"position:fixed;left:14px;bottom:14px;z-index:2147483647;display:flex;align-items:center;gap:8px;" +
                    "padding:7px 11px;border-radius:10px;background:rgba(13,17,23,.92);color:#e6edf3;border:1px solid rgba(240,246,252,.18);" +
                    "box-shadow:0 6px 22px rgba(0,0,0,.45);font:12px/1.4 system-ui,-apple-system,'Segoe UI','Microsoft YaHei',sans-serif;backdrop-filter:blur(6px);\">" +
                    "<span style=\"color:#3fb950;font-weight:600\">⚡ GitHub 畅行</span>" +
                    "<span style=\"color:#8b949e\">只读加速</span>" +
                    "<a href=\"http://localhost:" + Port + "/login\" style=\"color:#f0b429;text-decoration:none\">登录（官方）</a>" +
                    "<a href=\"/__about\" target=\"_blank\" style=\"color:#58a6ff;text-decoration:none\">说明</a>" +
                    "</div>";
            }
            if (Regex.IsMatch(html, "</body>", RegexOptions.IgnoreCase))
            {
                return Regex.Replace(html, "</body>", banner + "</body>", RegexOptions.IgnoreCase);
            }
            return html + banner;
        }

        // =====================================================================
        // Static assets (/assets/...) via GitHub's asset CDN or public mirrors
        // =====================================================================

        private void ServeAsset(GatewayContext ctx, string relPath)
        {
            if (string.IsNullOrEmpty(relPath)) { SendBytes(ctx, 404, "text/plain", Encoding.UTF8.GetBytes("no asset"), null); return; }
            if (!relPath.StartsWith("/")) relPath = "/" + relPath;
            if (relPath.Contains("..")) { SendBytes(ctx, 400, "text/plain", Encoding.UTF8.GetBytes("bad path"), null); return; }

            string cacheFile = Path.Combine(Paths.AssetCacheDir, Util.Sha1(relPath));
            string metaFile = cacheFile + ".type";
            string cachedType;
            byte[] cached = TryReadCache(cacheFile, metaFile, out cachedType);
            if (cached != null)
            {
                SendBytes(ctx, 200, cachedType, cached, "public, max-age=604800");
                return;
            }

            object gate = _locks.GetOrAdd("asset:" + relPath, new object());
            lock (gate)
            {
                cached = TryReadCache(cacheFile, metaFile, out cachedType);
                if (cached != null)
                {
                    SendBytes(ctx, 200, cachedType, cached, "public, max-age=604800");
                    return;
                }
                string original = "https://github.githubassets.com" + relPath;
                string[] sources = new string[]
                {
                    "https://cdn.gh-proxy.org/" + original,
                    "https://gh-proxy.com/" + original,
                    original
                };
                foreach (string src in sources)
                {
                    TryFetchAsset(src, relPath, cacheFile, metaFile, out cached, out cachedType);
                    if (cached != null)
                    {
                        SendBytes(ctx, 200, cachedType, cached, "public, max-age=604800");
                        return;
                    }
                }
                Log.Warn("资源获取失败: " + relPath);
                SendBytes(ctx, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("asset unavailable"), "no-store");
            }
        }

        private void TryFetchAsset(string url, string relPath, string cacheFile, string metaFile, out byte[] data, out string contentType)
        {
            data = null;
            contentType = null;
            try
            {
                HttpResult r = FetchUrl(url, "*/*", 8000, true);
                if (r.Status != 200 || r.Body.Length == 0) return;
                string ct = string.IsNullOrEmpty(r.ContentType) ? Util.GuessContentType(relPath) : r.ContentType;
                byte[] body = r.Body;
                bool textual = IsTextual(ct, relPath);
                if (textual)
                {
                    string text = DecodeText(body, ct);
                    body = Encoding.UTF8.GetBytes(RewriteText(text));
                    if (ct.IndexOf("charset", StringComparison.OrdinalIgnoreCase) < 0 && ct.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) ct = ct + "; charset=utf-8";
                }
                data = body;
                contentType = ct;
                try
                {
                    File.WriteAllBytes(cacheFile, body);
                    File.WriteAllText(metaFile, ct, Encoding.UTF8);
                }
                catch { }
            }
            catch { }
        }

        private static bool IsTextual(string contentType, string path)
        {
            string ct = (contentType ?? "").ToLowerInvariant();
            string p = (path ?? "").ToLowerInvariant();
            if (ct.StartsWith("text/")) return true;
            if (ct.Contains("javascript") || ct.Contains("json") || ct.Contains("xml")) return true;
            if (p.EndsWith(".css") || p.EndsWith(".js") || p.EndsWith(".mjs") || p.EndsWith(".json") || p.EndsWith(".svg")) return true;
            return false;
        }

        private static byte[] TryReadCache(string cacheFile, string metaFile, out string contentType)
        {
            contentType = null;
            try
            {
                if (File.Exists(cacheFile) && File.Exists(metaFile))
                {
                    contentType = File.ReadAllText(metaFile, Encoding.UTF8).Trim();
                    if (contentType.Length == 0) contentType = "application/octet-stream";
                    return File.ReadAllBytes(cacheFile);
                }
            }
            catch { }
            return null;
        }

        // =====================================================================
        // User content (avatars / user-images / camo)
        // =====================================================================

        private void ServeUserContent(GatewayContext ctx, string rest)
        {
            if (string.IsNullOrEmpty(rest) || !rest.StartsWith("/") || rest.Contains("..")) { SendBytes(ctx, 404, "text/plain", Encoding.UTF8.GetBytes("not found"), null); return; }
            string cacheFile = Path.Combine(Paths.UserContentCacheDir, Util.Sha1(rest));
            string metaFile = cacheFile + ".type";
            string ct;
            byte[] data = TryReadCache(cacheFile, metaFile, out ct);
            if (data != null)
            {
                SendBytes(ctx, 200, ct, data, "public, max-age=604800");
                return;
            }
            object gate = _locks.GetOrAdd("uc:" + rest, new object());
            lock (gate)
            {
                data = TryReadCache(cacheFile, metaFile, out ct);
                if (data != null)
                {
                    SendBytes(ctx, 200, ct, data, "public, max-age=604800");
                    return;
                }
                string original;
                if (rest.StartsWith("/avatars/")) original = "https://avatars.githubusercontent.com" + rest.Substring("/avatars".Length);
                else if (rest.StartsWith("/user-images/")) original = "https://user-images.githubusercontent.com" + rest.Substring("/user-images".Length);
                else if (rest.StartsWith("/private-user-images/")) original = "https://private-user-images.githubusercontent.com" + rest.Substring("/private-user-images".Length);
                else if (rest.StartsWith("/camo/")) original = "https://camo.githubusercontent.com" + rest.Substring("/camo".Length);
                else original = "https://usercontent.githubfast.com" + rest;

                string[] sources = new string[]
                {
                    original,
                    "https://gh-proxy.com/" + original,
                    "https://cdn.gh-proxy.org/" + original,
                    "https://usercontent.githubfast.com" + rest
                };
                foreach (string src in sources)
                {
                    try
                    {
                        HttpResult r = FetchUrl(src, "image/avif,image/webp,image/apng,image/*,*/*;q=0.8", 8000, true);
                        if (r.Status == 200 && r.Body.Length > 0)
                        {
                            string type = string.IsNullOrEmpty(r.ContentType) ? Util.GuessContentType(rest) : r.ContentType;
                            try
                            {
                                File.WriteAllBytes(cacheFile, r.Body);
                                File.WriteAllText(metaFile, type, Encoding.UTF8);
                            }
                            catch { }
                            SendBytes(ctx, 200, type, r.Body, "public, max-age=604800");
                            return;
                        }
                    }
                    catch { }
                }
                Log.Warn("图片获取失败: " + rest.Substring(0, Math.Min(rest.Length, 80)));
                SendBytes(ctx, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("image unavailable"), "no-store");
            }
        }

        // =====================================================================
        // Raw files
        // =====================================================================

        private void ServeRawAbsolute(GatewayContext ctx, string originalUrl)
        {
            var candidates = MirrorManager.Candidates(false, false);
            string lastErr = "";
            foreach (var m in candidates)
            {
                string url;
                try { url = m.AcceleratedUrl(originalUrl); } catch { continue; }
                if (string.IsNullOrEmpty(url)) continue;
                try
                {
                    HttpResult r = FetchUrl(url, "*/*", 18000, true);
                    if (r.Status == 200 && r.Body.Length > 0)
                    {
                        string type = SanitizeRawContentType(r.ContentType, originalUrl);
                        SendBytes(ctx, 200, type, r.Body, "private, max-age=30");
                        return;
                    }
                    lastErr = "HTTP " + r.Status + " " + m.Name;
                }
                catch (Exception ex)
                {
                    lastErr = m.Name + ": " + ex.Message;
                }
            }
            Log.Warn("Raw 获取失败: " + originalUrl + " :: " + lastErr);
            SendLocalPage(ctx, 502, "Raw 文件获取失败",
                "所有加速线路都没能取到这个 Raw 文件。", "最后错误：" + lastErr);
        }

        private static string SanitizeRawContentType(string ct, string url)
        {
            string t = (ct ?? "").Trim();
            if (t.Length == 0) t = Util.GuessContentType(url);
            string low = t.ToLowerInvariant();
            // Never let raw repository files execute on the local gateway origin.
            if (low.StartsWith("text/") || low.Contains("html") || low.Contains("xml") || low.Contains("javascript") || low.Contains("json"))
                return "text/plain; charset=utf-8";
            return t;
        }

        // =====================================================================
        // GitHub API via mirrors (used by search fallback and latest-release resolution)
        // =====================================================================

        private HttpResult FetchViaApi(string pathAndQuery)
        {
            if (!pathAndQuery.StartsWith("/")) pathAndQuery = "/" + pathAndQuery;
            string original = "https://api.github.com" + pathAndQuery;
            var list = new List<FileMirror>();
            var best = MirrorManager.BestApi();
            if (best != null) list.Add(best);
            foreach (var m in Mirrors.All)
            {
                if (!list.Contains(m) && m.Api && m.Status == 1 && m.ApiOk) list.Add(m);
            }
            var gp = Mirrors.Find("gh-proxy.com");
            if (gp != null && !list.Contains(gp)) list.Add(gp);
            var cdn = Mirrors.Find("cdn.gh-proxy.org");
            if (cdn != null && !list.Contains(cdn)) list.Add(cdn);

            string lastErr = "";
            // mirrors first
            foreach (var m in list)
            {
                string url;
                try { url = m.AcceleratedUrl(original); } catch { continue; }
                if (string.IsNullOrEmpty(url)) continue;
                HttpResult r = FetchUrl(url, "application/vnd.github+json", 12000, true);
                if (r.Status == 200 || r.Status == 404 || r.Status == 422) return r;
                if (r.Status == 403 || r.Status == 429)
                {
                    lastErr = "HTTP " + r.Status + " " + m.Name;
                    continue; // another mirror may have a different egress IP
                }
                if (r.Status == 0) lastErr = m.Name + ": " + r.Error;
                else lastErr = "HTTP " + r.Status + " " + m.Name;
            }
            // last resort: direct API (works on some networks)
            HttpResult direct = FetchUrl(original, "application/vnd.github+json", 6000, true);
            if (direct.Status != 0) return direct;
            lastErr = "mirrors failed; direct: " + direct.Error;
            return new HttpResult { Status = 0, Error = lastErr };
        }

        private void ProxyApi(GatewayContext ctx, string pathAndQuery)
        {
            HttpResult r = FetchViaApi(pathAndQuery);
            if (r.Status == 0)
            {
                SendJson(ctx, 502, "{\"message\":\"API unavailable: " + EscapeJson(r.Error) + "\"}");
                return;
            }
            string ct = string.IsNullOrEmpty(r.ContentType) ? "application/json; charset=utf-8" : r.ContentType;
            SendBytes(ctx, r.Status, ct, r.Body, "private, max-age=10");
        }

        // =====================================================================
        // Local repository search (GitHub API), because the web mirror's /search is rate-limited
        // =====================================================================

        private void LocalSearch(GatewayContext ctx, string query)
        {
            string raw = query.StartsWith("?") ? query : "?" + query;
            string q = Util.QueryParam(raw, "q");
            string type = Util.QueryParam(raw, "type");
            string pStr = Util.QueryParam(raw, "p");
            int page = 1;
            int.TryParse(pStr, out page);
            if (page < 1) page = 1;
            if (string.IsNullOrEmpty(q) || q.Trim().Length == 0)
            {
                RespondRedirect(ctx, "/");
                return;
            }
            q = q.Trim();
            string kind = string.IsNullOrEmpty(type) ? "repositories" : type.ToLowerInvariant();
            bool users = kind == "users";
            string apiPath = (users ? "/search/users" : "/search/repositories") +
                             "?q=" + Uri.EscapeDataString(q) +
                             "&per_page=20&page=" + page.ToString(CultureInfo.InvariantCulture);
            HttpResult r = FetchViaApi(apiPath);

            string note = "";
            if (!users && kind != "repositories" && kind != "repos")
            {
                note = "当前入口只支持公开仓库搜索；代码、Issue、PR 搜索需要 GitHub 登录，已自动改为仓库搜索。";
            }

            if (r.Status == 0)
            {
                SendLocalPage(ctx, 502, "搜索失败", "无法通过 API 镜像完成搜索。", EscapeHtml(r.Error));
                return;
            }
            if (r.Status != 200)
            {
                string msg = "";
                try
                {
                    var errObj = Json.ParseObject(Encoding.UTF8.GetString(r.Body));
                    if (errObj != null && errObj.ContainsKey("message")) msg = Convert.ToString(errObj["message"]);
                }
                catch { }
                string friendly = r.Status == 403 || r.Status == 429
                    ? "GitHub API 未登录限流（每分钟约 10 次搜索），请稍等 1 分钟再试。"
                    : "GitHub API 返回 HTTP " + r.Status + "。";
                SendLocalPage(ctx, r.Status, "搜索暂时不可用", friendly, "原始信息：" + msg);
                return;
            }

            string json = Encoding.UTF8.GetString(r.Body);
            Dictionary<string, object> root = Json.ParseObject(json);
            if (root == null)
            {
                SendLocalPage(ctx, 502, "搜索失败", "API 返回了无法解析的数据。", null);
                return;
            }
            string html = users ? RenderUserSearch(q, root, page) : RenderRepoSearch(q, root, page);
            if (note.Length > 0)
            {
                html = html.Replace("<!--SEARCH-NOTE-->", "<div style=\"margin:0 0 14px;padding:10px 12px;border-radius:8px;background:#1f2937;border:1px solid #374151;color:#f0b429;font-size:13px\">" + Util.HtmlEncode(note) + "</div>");
            }
            else html = html.Replace("<!--SEARCH-NOTE-->", "");
            SendLocalPage(ctx, 200, "搜索: " + q, null, null, false, html);
        }

        private string RenderRepoSearch(string q, Dictionary<string, object> root, int page)
        {
            var sb = new StringBuilder();
            long total = 0;
            try { if (root.ContainsKey("total_count")) total = Convert.ToInt64(root["total_count"]); } catch { }
            var items = GetItems(root);
            sb.Append("<div style=\"display:flex;align-items:baseline;gap:10px;flex-wrap:wrap\"><h1 style=\"margin:0;font-size:20px\">仓库搜索</h1><span style=\"color:#8b949e\">“").Append(Util.HtmlEncode(q)).Append("” · 约 ").Append(total).Append(" 个结果</span></div>");
            sb.Append("<!--SEARCH-NOTE-->");
            sb.Append("<div style=\"margin:16px 0 6px;color:#8b949e;font-size:12px\">搜索结果来自 GitHub API（通过加速线路）；点击仓库名进入本地加速页面。</div>");
            if (items.Count == 0)
            {
                sb.Append("<div style=\"padding:28px 0;color:#8b949e\">没有找到匹配的仓库。</div>");
            }
            else
            {
                foreach (var d in items)
                {
                    string full = GetStr(d, "full_name");
                    string desc = GetStr(d, "description");
                    string lang = GetStr(d, "language");
                    string updated = GetStr(d, "updated_at");
                    long stars = GetLong(d, "stargazers_count");
                    string owner = "";
                    string avatar = "";
                    if (d.ContainsKey("owner"))
                    {
                        var od = d["owner"] as Dictionary<string, object>;
                        if (od != null) { owner = GetStr(od, "login"); avatar = GetStr(od, "avatar_url"); }
                    }
                    if (avatar.Length > 0) avatar = avatar.Replace("https://avatars.githubusercontent.com", BaseUrl + "/__avatar");
                    if (updated.Length >= 10) updated = updated.Substring(0, 10);
                    sb.Append("<div style=\"display:flex;gap:12px;padding:14px 0;border-bottom:1px solid #21262d\">");
                    if (avatar.Length > 0) sb.Append("<img src=\"").Append(Util.HtmlEncode(avatar)).Append("\" width=\"36\" height=\"36\" style=\"border-radius:8px;flex:none\" loading=\"lazy\" alt=\"\">");
                    sb.Append("<div style=\"min-width:0;flex:1\">");
                    sb.Append("<div><a href=\"/").Append(Util.HtmlEncode(full)).Append("\" style=\"font-size:16px;font-weight:600;color:#58a6ff;text-decoration:none\">").Append(Util.HtmlEncode(full)).Append("</a>");
                    sb.Append("<span style=\"margin-left:10px;color:#f0c674;font-size:12px\">★ ").Append(stars.ToString("N0", CultureInfo.InvariantCulture)).Append("</span>");
                    if (lang.Length > 0) sb.Append("<span style=\"margin-left:10px;color:#8b949e;font-size:12px\">").Append(Util.HtmlEncode(lang)).Append("</span>");
                    if (updated.Length == 10) sb.Append("<span style=\"margin-left:10px;color:#8b949e;font-size:12px\">更新于 ").Append(Util.HtmlEncode(updated)).Append("</span>");
                    sb.Append("</div>");
                    if (desc.Length > 0) sb.Append("<div style=\"margin-top:6px;color:#c9d1d9;font-size:13px;line-height:1.55\">").Append(Util.HtmlEncode(desc)).Append("</div>");
                    sb.Append("<div style=\"margin-top:7px;font-size:12px\"><a href=\"/").Append(Util.HtmlEncode(full)).Append("/releases\" style=\"color:#8b949e;text-decoration:none\">Releases</a><span style=\"color:#30363d;margin:0 8px\">|</span><a href=\"/").Append(Util.HtmlEncode(full)).Append("/archive/refs/heads/main.zip\" style=\"color:#8b949e;text-decoration:none\">下载 ZIP (main)</a></div>");
                    sb.Append("</div></div>");
                }
            }
            // pager
            sb.Append("<div style=\"margin-top:20px;display:flex;gap:10px\">");
            if (page > 1) sb.Append("<a href=\"/search?q=").Append(Uri.EscapeDataString(q)).Append("&type=repositories&p=").Append(page - 1).Append("\" style=\"color:#58a6ff\">← 上一页</a>");
            if (items.Count >= 20) sb.Append("<a href=\"/search?q=").Append(Uri.EscapeDataString(q)).Append("&type=repositories&p=").Append(page + 1).Append("\" style=\"color:#58a6ff\">下一页 →</a>");
            sb.Append("</div>");
            sb.Append("<div style=\"margin-top:22px;font-size:12px;color:#8b949e\">找不到？可以到 <a href=\"https://github.com/search?q=").Append(Uri.EscapeDataString(q)).Append("&type=repositories\" style=\"color:#58a6ff\">官方搜索页</a> 试试，或把仓库链接直接粘到本工具输入框里打开。</div>");
            return sb.ToString();
        }

        private string RenderUserSearch(string q, Dictionary<string, object> root, int page)
        {
            var sb = new StringBuilder();
            long total = 0;
            try { if (root.ContainsKey("total_count")) total = Convert.ToInt64(root["total_count"]); } catch { }
            var items = GetItems(root);
            sb.Append("<div style=\"display:flex;align-items:baseline;gap:10px\"><h1 style=\"margin:0;font-size:20px\">用户搜索</h1><span style=\"color:#8b949e\">“").Append(Util.HtmlEncode(q)).Append("” · 约 ").Append(total).Append(" 个结果</span></div>");
            sb.Append("<!--SEARCH-NOTE-->");
            if (items.Count == 0) sb.Append("<div style=\"padding:28px 0;color:#8b949e\">没有找到匹配的用户。</div>");
            else
            {
                foreach (var d in items)
                {
                    string login = GetStr(d, "login");
                    string avatar = GetStr(d, "avatar_url");
                    if (avatar.Length > 0) avatar = avatar.Replace("https://avatars.githubusercontent.com", BaseUrl + "/__avatar");
                    sb.Append("<div style=\"display:flex;align-items:center;gap:12px;padding:12px 0;border-bottom:1px solid #21262d\"><img src=\"").Append(Util.HtmlEncode(avatar)).Append("\" width=\"40\" height=\"40\" style=\"border-radius:50%\" alt=\"\"><a href=\"/").Append(Util.HtmlEncode(login)).Append("\" style=\"color:#58a6ff;font-size:16px;font-weight:600;text-decoration:none\">").Append(Util.HtmlEncode(login)).Append("</a></div>");
                }
            }
            sb.Append("<div style=\"margin-top:20px;display:flex;gap:10px\">");
            if (page > 1) sb.Append("<a href=\"/search?q=").Append(Uri.EscapeDataString(q)).Append("&type=users&p=").Append(page - 1).Append("\" style=\"color:#58a6ff\">← 上一页</a>");
            if (items.Count >= 20) sb.Append("<a href=\"/search?q=").Append(Uri.EscapeDataString(q)).Append("&type=users&p=").Append(page + 1).Append("\" style=\"color:#58a6ff\">下一页 →</a>");
            sb.Append("</div>");
            return sb.ToString();
        }

        private static List<Dictionary<string, object>> GetItems(Dictionary<string, object> root)
        {
            var result = new List<Dictionary<string, object>>();
            if (root == null || !root.ContainsKey("items") || root["items"] == null) return result;
            var seq = root["items"] as System.Collections.IEnumerable;
            if (seq == null) return result;
            foreach (object it in seq)
            {
                var d = it as Dictionary<string, object>;
                if (d != null) result.Add(d);
            }
            return result;
        }

        private static string GetStr(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return "";
            return Convert.ToString(d[key], CultureInfo.InvariantCulture) ?? "";
        }

        private static long GetLong(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return 0;
            try { return Convert.ToInt64(d[key], CultureInfo.InvariantCulture); } catch { return 0; }
        }

        // =====================================================================
        // Downloads: redirect to fast file mirrors
        // =====================================================================

        private bool TryServeDownload(GatewayContext ctx, string path, string query)
        {
            string original = null;
            bool latest = false;
            Match m = LatestReleaseRegex.Match(path);
            if (m.Success)
            {
                latest = true;
            }
            else if (!ReleaseRegex.IsMatch(path) && !ArchiveRegex.IsMatch(path) && !LegacyArchiveRegex.IsMatch(path))
            {
                return false;
            }

            if (latest)
            {
                Match lm = LatestReleaseRegex.Match(path);
                string owner = lm.Groups[1].Value, repo = lm.Groups[2].Value, file = lm.Groups[3].Value;
                string tag = ResolveLatestTag(owner, repo);
                if (string.IsNullOrEmpty(tag))
                {
                    SendLocalPage(ctx, 502, "无法解析最新版本号",
                        "未能从 GitHub API 查到 " + owner + "/" + repo + " 的最新 Release。", "可改用带具体版本号的下载链接。");
                    return true;
                }
                original = "https://github.com/" + owner + "/" + repo + "/releases/download/" + tag + "/" + file;
            }
            else
            {
                original = "https://github.com" + path + (string.IsNullOrEmpty(query) ? "" : query);
            }

            var candidates = MirrorManager.Candidates(true, false);
            string target = null;
            FileMirror used = null;
            foreach (var m2 in candidates)
            {
                string u = m2.AcceleratedUrl(original);
                if (!string.IsNullOrEmpty(u)) { target = u; used = m2; break; }
            }
            if (target == null)
            {
                SendLocalPage(ctx, 502, "没有可用的下载线路", "所有文件镜像都不可用。", "请稍后重试，或在主界面点击“重新测速”。");
                return true;
            }
            Log.Info("下载跳转: " + original + " -> " + (used == null ? "?" : used.Id));
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers["Location"] = target;
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.Body = new byte[0];
            return true;
        }

        private string ResolveLatestTag(string owner, string repo)
        {
            string key = owner + "/" + repo;
            string cached;
            if (_latestTagCache.TryGetValue(key, out cached)) return cached;
            HttpResult r = FetchViaApi("/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(repo) + "/releases/latest");
            if (r.Status != 200) return null;
            Dictionary<string, object> obj = Json.ParseObject(Encoding.UTF8.GetString(r.Body));
            string tag = GetStr(obj, "tag_name");
            if (!string.IsNullOrEmpty(tag))
            {
                _latestTagCache[key] = tag;
                return tag;
            }
            return null;
        }

        // =====================================================================
        // Official channel (http://localhost:port): direct github.com only.
        // Cookies, POST bodies and CSRF tokens are forwarded to GitHub itself and never to a mirror.
        // =====================================================================

        private string ToOfficialReference(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            string b = BaseUrl;
            if (value.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return "https://github.com" + value.Substring(b.Length);
            string m = MirrorBaseUrl;
            if (value.StartsWith(m, StringComparison.OrdinalIgnoreCase)) return "https://github.com" + value.Substring(m.Length);
            return value;
        }

        private static string RewriteSetCookieForLocalhost(string sc)
        {
            if (string.IsNullOrEmpty(sc)) return sc;
            string[] parts = sc.Split(';');
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (p.Length == 0) continue;
                // Cookies must belong to the localhost origin, so strip the upstream Domain attribute.
                if (i > 0 && p.StartsWith("domain=", StringComparison.OrdinalIgnoreCase)) continue;
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(p);
            }
            return sb.ToString();
        }

        private void CopyOfficialHeaders(HttpResult r, GatewayContext ctx)
        {
            if (r == null) return;
            foreach (string sc in r.SetCookies)
            {
                ctx.Response.AddHeader("Set-Cookie", RewriteSetCookieForLocalhost(sc));
            }
            if (!string.IsNullOrEmpty(r.ContentDisposition))
            {
                ctx.Response.AddHeader("Content-Disposition", r.ContentDisposition);
            }
        }

        /// <summary>
        /// One HTTP request to the official upstream (no redirect following).
        /// Prefers curl.exe with SNI + clean-IP candidate racing; falls back to HttpWebRequest when curl is missing.
        /// </summary>
        private static string MergeCookieHeader(string cookieJar, List<string> setCookies)
        {
            if (setCookies == null || setCookies.Count == 0) return cookieJar;
            var jar = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(cookieJar))
            {
                foreach (string part in cookieJar.Split(';'))
                {
                    string p = part.Trim();
                    int eq = p.IndexOf('=');
                    if (eq > 0) jar[p.Substring(0, eq).Trim()] = p.Substring(eq + 1).Trim();
                }
            }
            foreach (string sc in setCookies)
            {
                if (string.IsNullOrEmpty(sc)) continue;
                string first = sc.Split(';')[0].Trim();
                int eq = first.IndexOf('=');
                if (eq > 0) jar[first.Substring(0, eq).Trim()] = first.Substring(eq + 1).Trim();
            }
            var sb = new StringBuilder();
            foreach (var kv in jar)
            {
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(kv.Key).Append('=').Append(kv.Value);
            }
            return sb.ToString();
        }

        private HttpResult FetchOfficialOnce(string url, string method, byte[] body, GatewayRequest client, string cookieJar)
        {
            if (string.IsNullOrEmpty(DirectCurl.CurlPath)) return FetchOfficialOnceNet(url, method, body, client);
            var result = new HttpResult();
            try
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string ua = client.Header("User-Agent");
                headers["User-Agent"] = string.IsNullOrEmpty(ua) ? AppInfo.UserAgent : ua;
                string accept = client.Header("Accept");
                headers["Accept"] = string.IsNullOrEmpty(accept) ? "*/*" : accept;
                string lang = client.Header("Accept-Language");
                headers["Accept-Language"] = string.IsNullOrEmpty(lang) ? "zh-CN,zh;q=0.9,en;q=0.8" : lang;
                string referer = ToOfficialReference(client.Header("Referer"));
                if (!string.IsNullOrEmpty(referer)) headers["Referer"] = referer;
                string origin = client.Header("Origin");
                if (!string.IsNullOrEmpty(origin))
                {
                    if (origin.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) >= 0 || origin.IndexOf("localhost", StringComparison.OrdinalIgnoreCase) >= 0)
                        origin = "https://github.com";
                    headers["Origin"] = origin;
                }
                string ct = client.Header("Content-Type");
                if (!string.IsNullOrEmpty(ct)) headers["Content-Type"] = ct;
                string host = "";
                try { host = new Uri(url).Host.ToLowerInvariant(); } catch { }
                bool officialHost = host == "github.com" || host == "www.github.com" || host == "api.github.com";
                string cookie = string.IsNullOrEmpty(cookieJar) ? client.Header("Cookie") : cookieJar;
                if (officialHost && !string.IsNullOrEmpty(cookie)) headers["Cookie"] = cookie;
                string[] forward = { "X-CSRF-Token", "X-Requested-With", "X-GitHub-Client-Version", "X-GitHub-Target", "X-GitHub-Api-Version", "X-HTTP-Method-Override", "Turbo-Frame", "X-Turbo-Request-Id", "GitHub-Verified-Fetch", "X-GitHub-SSO" };
                foreach (string h in forward)
                {
                    string v = client.Header(h);
                    if (!string.IsNullOrEmpty(v)) headers[h] = v;
                }
                DirectHttpResponse dr = DirectCurl.Request(url, method, headers, body, 16);
                result.Status = dr.CurlExit == 0 ? dr.Status : 0;
                result.ContentType = dr.ContentType ?? "";
                result.Location = dr.Location ?? "";
                result.RetryAfter = dr.RetryAfter ?? "";
                result.ContentDisposition = dr.ContentDisposition ?? "";
                result.Body = dr.Body ?? new byte[0];
                if (dr.SetCookies != null) result.SetCookies.AddRange(dr.SetCookies);
                result.Error = dr.Error ?? "";
                if (result.Status == 0) result.Error = "直连失败: " + (result.Error.Length > 0 ? result.Error : "unknown");
                return result;
            }
            catch (Exception ex)
            {
                result.Status = 0;
                result.Error = "直连异常: " + ex.Message;
                return result;
            }
        }

        private HttpResult FetchOfficialOnceNet(string url, string method, byte[] body, GatewayRequest client)
        {
            var result = new HttpResult();
            var sw = Stopwatch.StartNew();
            HttpWebResponse resp = null;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = string.IsNullOrEmpty(method) ? "GET" : method;
                string ua = client.Header("User-Agent");
                req.UserAgent = string.IsNullOrEmpty(ua) ? AppInfo.UserAgent : ua;
                string accept = client.Header("Accept");
                req.Accept = string.IsNullOrEmpty(accept) ? "*/*" : accept;
                req.Timeout = 12000;
                req.ReadWriteTimeout = 20000;
                req.AllowAutoRedirect = false;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                string lang = client.Header("Accept-Language");
                req.Headers["Accept-Language"] = string.IsNullOrEmpty(lang) ? "zh-CN,zh;q=0.9,en;q=0.8" : lang;
                try { req.ServicePoint.Expect100Continue = false; } catch { }
                string referer = ToOfficialReference(client.Header("Referer"));
                if (!string.IsNullOrEmpty(referer)) { try { req.Referer = referer; } catch { } }
                string ct = client.Header("Content-Type");
                if (!string.IsNullOrEmpty(ct)) req.ContentType = ct;
                string host = "";
                try { host = new Uri(url).Host.ToLowerInvariant(); } catch { }
                bool officialHost = host == "github.com" || host == "www.github.com" || host == "api.github.com";
                // Never send the user's localhost cookies to non-GitHub hosts (e.g. signed CDN download URLs).
                string cookie = client.Header("Cookie");
                if (officialHost && !string.IsNullOrEmpty(cookie))
                {
                    try { req.Headers["Cookie"] = cookie; } catch { }
                }
                string origin = client.Header("Origin");
                if (!string.IsNullOrEmpty(origin))
                {
                    if (origin.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) >= 0 || origin.IndexOf("localhost", StringComparison.OrdinalIgnoreCase) >= 0)
                        origin = "https://github.com";
                    try { req.Headers["Origin"] = origin; } catch { }
                }
                string[] forward = { "X-CSRF-Token", "X-Requested-With", "X-GitHub-Client-Version", "X-GitHub-Target", "X-GitHub-Api-Version", "X-HTTP-Method-Override", "Turbo-Frame", "X-Turbo-Request-Id", "GitHub-Verified-Fetch", "X-GitHub-SSO" };
                foreach (string h in forward)
                {
                    string v = client.Header(h);
                    if (!string.IsNullOrEmpty(v)) { try { req.Headers[h] = v; } catch { } }
                }
                if (body != null && body.Length > 0 && !string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) && !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                {
                    req.ContentLength = body.Length;
                    using (var rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
                }
                resp = (HttpWebResponse)req.GetResponse();
                result.Status = (int)resp.StatusCode;
                result.ContentType = resp.ContentType ?? "";
                result.Location = resp.Headers["Location"] ?? "";
                result.RetryAfter = resp.Headers["Retry-After"] ?? "";
                result.ContentDisposition = resp.Headers["Content-Disposition"] ?? "";
                try
                {
                    foreach (string sc in resp.Headers.GetValues("Set-Cookie")) result.SetCookies.Add(sc);
                }
                catch { }
                try
                {
                    using (var stream = resp.GetResponseStream())
                    {
                        result.Body = ReadAllLimited(stream, 32 * 1024 * 1024);
                    }
                }
                catch (Exception readEx)
                {
                    if (result.Status == 200)
                    {
                        result.Status = 0;
                        result.Error = "读取中断: " + readEx.Message;
                        result.Body = new byte[0];
                    }
                }
            }
            catch (WebException wex)
            {
                var errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    try
                    {
                        result.Status = (int)errResp.StatusCode;
                        result.ContentType = errResp.ContentType ?? "";
                        result.Location = errResp.Headers["Location"] ?? "";
                        result.RetryAfter = errResp.Headers["Retry-After"] ?? "";
                        result.ContentDisposition = errResp.Headers["Content-Disposition"] ?? "";
                        try { foreach (string sc in errResp.Headers.GetValues("Set-Cookie")) result.SetCookies.Add(sc); } catch { }
                        using (var s = errResp.GetResponseStream()) result.Body = ReadAllLimited(s, 4 * 1024 * 1024);
                    }
                    catch { }
                    try { errResp.Close(); } catch { }
                }
                else
                {
                    result.Status = 0;
                    result.Error = wex.Status + ": " + wex.Message;
                }
            }
            catch (Exception ex)
            {
                result.Status = 0;
                result.Error = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                try { if (resp != null) resp.Close(); } catch { }
            }
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        /// <summary>Official fetch with one GET retry and controlled redirect handling.</summary>
        private HttpResult FetchOfficial(string upstreamHost, string method, string pathAndQuery, GatewayRequest client, bool followSameHostRedirects, bool followExternalRedirects)
        {
            var total = new HttpResult();
            string url = "https://" + upstreamHost + (pathAndQuery.StartsWith("/") ? pathAndQuery : "/" + pathAndQuery);
            string currentMethod = string.IsNullOrEmpty(method) ? "GET" : method;
            byte[] body = client.Body ?? new byte[0];
            string cookieJar = client.Header("Cookie");
            int retries = 0, redirects = 0;
            var sw = Stopwatch.StartNew();
            while (true)
            {
                HttpResult r = FetchOfficialOnce(url, currentMethod, body, client, cookieJar);
                if (r.SetCookies.Count > 0)
                {
                    total.SetCookies.AddRange(r.SetCookies);
                    cookieJar = MergeCookieHeader(cookieJar, r.SetCookies);
                }
                if (r.Status == 0 && (currentMethod == "GET" || currentMethod == "HEAD") && retries < 1)
                {
                    retries++;
                    Thread.Sleep(350);
                    continue;
                }
                if (r.Status == 0 || redirects >= 6)
                {
                    total.Status = r.Status;
                    total.Error = r.Error;
                    total.ElapsedMs = sw.ElapsedMilliseconds;
                    return total;
                }
                bool isRedirect = r.Status == 301 || r.Status == 302 || r.Status == 303 || r.Status == 307 || r.Status == 308;
                if (isRedirect && !string.IsNullOrEmpty(r.Location))
                {
                    Uri target;
                    try { target = new Uri(new Uri(url), r.Location); } catch { target = null; }
                    if (target != null)
                    {
                        if (currentMethod != "GET" && currentMethod != "HEAD")
                        {
                            Log.Info("官方写响应: " + currentMethod + " " + upstreamHost + ShortPath(pathAndQuery) + " -> " + r.Status + " " + target.Host + ShortPath(target.AbsolutePath) + " (Set-Cookie " + r.SetCookies.Count + ")");
                        }
                        string host = target.Host.ToLowerInvariant();
                        bool sameUpstream = host == upstreamHost || (upstreamHost == "github.com" && host == "www.github.com");
                        if (sameUpstream && followSameHostRedirects)
                        {
                            redirects++;
                            url = "https://" + upstreamHost + target.PathAndQuery;
                            if (r.Status == 303 || ((r.Status == 301 || r.Status == 302) && currentMethod != "GET" && currentMethod != "HEAD"))
                            {
                                currentMethod = "GET";
                                body = new byte[0];
                            }
                            continue;
                        }
                        if (!sameUpstream && followExternalRedirects)
                        {
                            redirects++;
                            url = target.AbsoluteUri;
                            if (currentMethod == "POST" && (r.Status == 301 || r.Status == 302 || r.Status == 303))
                            {
                                currentMethod = "GET";
                                body = new byte[0];
                            }
                            continue;
                        }
                        // Hand the redirect to the browser (downloads, external pages, ...).
                        total.Status = r.Status;
                        total.Location = target.AbsoluteUri;
                        total.ContentType = r.ContentType;
                        total.Body = r.Body;
                        total.RetryAfter = r.RetryAfter;
                        total.ContentDisposition = r.ContentDisposition;
                        total.Error = r.Error;
                        total.ElapsedMs = sw.ElapsedMilliseconds;
                        return total;
                    }
                }
                if (r.Status != 0 && currentMethod != "GET" && currentMethod != "HEAD")
                {
                    Log.Info("官方写响应: " + currentMethod + " " + upstreamHost + ShortPath(pathAndQuery) + " -> " + r.Status + " (Set-Cookie " + r.SetCookies.Count + ")");
                }
                total.Status = r.Status;
                total.ContentType = r.ContentType;
                total.Body = r.Body;
                total.Location = r.Location;
                total.RetryAfter = r.RetryAfter;
                total.ContentDisposition = r.ContentDisposition;
                total.Error = r.Error;
                total.ElapsedMs = sw.ElapsedMilliseconds;
                return total;
            }
        }

        private static string ShortPath(string pathAndQuery)
        {
            if (string.IsNullOrEmpty(pathAndQuery)) return "";
            string p = pathAndQuery;
            int q = p.IndexOf('?');
            if (q >= 0) p = p.Substring(0, q);
            if (p.Length > 80) p = p.Substring(0, 80) + "…";
            return p;
        }

        /// <summary>Rewrite an upstream redirect Location for the browser (official origin stays localhost; external hosts stay absolute).</summary>
        private string RewriteOfficialLocation(string location)
        {
            if (string.IsNullOrEmpty(location)) return location;
            try
            {
                var target = new Uri(location);
                string host = target.Host.ToLowerInvariant();
                if (host == "github.com" || host == "www.github.com")
                {
                    return BaseUrl + target.PathAndQuery;
                }
                if (host == "localhost" || host == "127.0.0.1")
                {
                    if (target.Port == Port) return BaseUrl + target.PathAndQuery;
                    return target.AbsoluteUri;
                }
                return target.AbsoluteUri;
            }
            catch
            {
                return location;
            }
        }

        private void ServeOfficialPage(GatewayContext ctx, string pathAndQuery)
        {
            var req = ctx.Request;
            // Never follow redirects here: let the browser do it so the URL, cookies and any POST->GET
            // transition stay exactly as GitHub intended (e.g. a successful login POST -> 302 -> /).
            HttpResult r = FetchOfficial("github.com", req.HttpMethod, pathAndQuery, req, false, false);
            CopyOfficialHeaders(r, ctx);
            if (r.Status == 0)
            {
                Log.Warn("官方直连失败: " + (pathAndQuery.Length > 120 ? pathAndQuery.Substring(0, 120) : pathAndQuery) + " :: " + r.Error);
                SendLocalPage(ctx, 502, "官方通道暂时连不上",
                    "直连 github.com 失败。这个通道完全走官方直连（不经过公共镜像），当前网络对 GitHub 的直连时好时坏。",
                    "错误：" + r.Error + "\n\n请刷新重试（多试几次通常能通）。公开内容建议改用“打开 GitHub”的只读加速入口。");
                return;
            }
            if (r.Status == 301 || r.Status == 302 || r.Status == 303 || r.Status == 307 || r.Status == 308)
            {
                string loc = RewriteOfficialLocation(r.Location);
                ctx.Response.StatusCode = r.Status;
                ctx.Response.Headers["Location"] = loc;
                ctx.Response.Headers["Cache-Control"] = "no-store";
                ctx.Response.Body = new byte[0];
                return;
            }
            if (Util.LooksLikeHtml(r.ContentType) && r.Status < 500)
            {
                string text = DecodeText(r.Body, r.ContentType);
                string rewritten = RewriteHtml(text, true);
                SendHtml(ctx, r.Status, rewritten, "private, no-store");
                return;
            }
            string ct = string.IsNullOrEmpty(r.ContentType) ? Util.GuessContentType(pathAndQuery) : r.ContentType;
            SendBytes(ctx, r.Status, ct, r.Body, "private, no-store");
        }

        private void ProxyApiOfficial(GatewayContext ctx, string pathAndQuery)
        {
            var req = ctx.Request;
            HttpResult r = FetchOfficial("api.github.com", req.HttpMethod, pathAndQuery, req, true, false);
            CopyOfficialHeaders(r, ctx);
            if (r.Status == 0)
            {
                SendJson(ctx, 502, "{\"message\":\"official API unavailable: " + EscapeJson(r.Error) + "\"}");
                return;
            }
            string ct = string.IsNullOrEmpty(r.ContentType) ? "application/json; charset=utf-8" : r.ContentType;
            SendBytes(ctx, r.Status, ct, r.Body, "private, no-store");
        }

        private void ServeRawOfficial(GatewayContext ctx, string originalUrl)
        {
            string gpath = null;
            const string rawPrefix = "https://raw.githubusercontent.com/";
            if (originalUrl.StartsWith(rawPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string rest = originalUrl.Substring(rawPrefix.Length);
                int i1 = rest.IndexOf('/');
                int i2 = i1 > 0 ? rest.IndexOf('/', i1 + 1) : -1;
                if (i1 > 0 && i2 > i1 + 1)
                {
                    gpath = "/" + rest.Substring(0, i1) + "/" + rest.Substring(i1 + 1, i2 - i1 - 1) + "/raw/" + rest.Substring(i2 + 1);
                }
            }
            else if (originalUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            {
                gpath = originalUrl.Substring("https://github.com".Length);
            }
            if (gpath == null)
            {
                SendLocalPage(ctx, 400, "Raw 路径不支持", "无法识别这个 Raw 链接。", originalUrl);
                return;
            }
            var req = ctx.Request;
            HttpResult r = FetchOfficial("github.com", "GET", gpath, req, true, true);
            CopyOfficialHeaders(r, ctx);
            if (r.Status == 0)
            {
                Log.Warn("官方 Raw 失败: " + gpath + " :: " + r.Error);
                SendLocalPage(ctx, 502, "Raw 获取失败", "官方直连读取 Raw 文件失败（网络超时）。", "错误：" + r.Error + "\n\n请刷新重试；公开 Raw 也可以回只读加速入口下载。");
                return;
            }
            if (r.Status != 200)
            {
                SendLocalPage(ctx, r.Status >= 400 && r.Status < 600 ? r.Status : 502, "Raw 获取失败",
                    "官方 GitHub 返回 HTTP " + r.Status + "。", "路径：" + gpath);
                return;
            }
            string ct = SanitizeRawContentType(r.ContentType, originalUrl);
            SendBytes(ctx, 200, ct, r.Body, "private, no-store");
        }

        // =====================================================================
        // HTTP helpers
        // =====================================================================

        private static HttpResult FetchUrl(string url, string accept, int timeoutMs, bool followRedirects)
        {
            var result = new HttpResult();
            var sw = Stopwatch.StartNew();
            HttpWebResponse resp = null;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = AppInfo.UserAgent;
                req.Accept = accept ?? "*/*";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.AllowAutoRedirect = followRedirects;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                req.Headers["Accept-Language"] = "zh-CN,zh;q=0.9,en;q=0.8";
                try { req.ServicePoint.Expect100Continue = false; } catch { }
                resp = (HttpWebResponse)req.GetResponse();
                result.Status = (int)resp.StatusCode;
                result.ContentType = resp.ContentType ?? "";
                result.Location = resp.Headers["Location"] ?? "";
                result.RetryAfter = resp.Headers["Retry-After"] ?? "";
                try
                {
                    using (var stream = resp.GetResponseStream())
                    {
                        result.Body = ReadAllLimited(stream, 30 * 1024 * 1024);
                    }
                }
                catch (Exception readEx)
                {
                    // Never let a truncated body look like a complete page.
                    if (result.Status == 200)
                    {
                        result.Status = 0;
                        result.Error = "读取中断: " + readEx.Message;
                        result.Body = new byte[0];
                    }
                }
            }
            catch (WebException wex)
            {
                var errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    try
                    {
                        result.Status = (int)errResp.StatusCode;
                        result.ContentType = errResp.ContentType ?? "";
                        result.Location = errResp.Headers["Location"] ?? "";
                        result.RetryAfter = errResp.Headers["Retry-After"] ?? "";
                        using (var s = errResp.GetResponseStream()) result.Body = ReadAllLimited(s, 4 * 1024 * 1024);
                    }
                    catch { }
                    try { errResp.Close(); } catch { }
                }
                else
                {
                    result.Status = 0;
                    result.Error = wex.Status + ": " + wex.Message;
                }
            }
            catch (Exception ex)
            {
                result.Status = 0;
                result.Error = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                try { if (resp != null) resp.Close(); } catch { }
            }
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        private static byte[] ReadAllLimited(Stream stream, int limit)
        {
            using (var ms = new MemoryStream())
            {
                byte[] buf = new byte[32768];
                int n;
                while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > limit) break;
                }
                return ms.ToArray();
            }
        }

        private static bool AcceptsGzip(GatewayContext ctx)
        {
            try
            {
                string ae = ctx.Request.Headers["Accept-Encoding"] ?? "";
                return ae.IndexOf("gzip", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        private static byte[] GzipBytes(byte[] data)
        {
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionMode.Compress, true))
                {
                    gz.Write(data, 0, data.Length);
                }
                return ms.ToArray();
            }
        }

        private static string EscapeJson(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
        }

        private static string EscapeHtml(string s) { return Util.HtmlEncode(s); }

        // =====================================================================
        // Response helpers
        // =====================================================================

        private void SendBytes(GatewayContext ctx, int status, string contentType, byte[] body, string cacheControl)
        {
            var resp = ctx.Response;
            resp.StatusCode = status;
            if (!string.IsNullOrEmpty(contentType)) resp.ContentType = contentType;
            if (!string.IsNullOrEmpty(cacheControl)) resp.Headers["Cache-Control"] = cacheControl;
            resp.Headers["X-Content-Type-Options"] = "nosniff";
            resp.Body = body ?? new byte[0];
        }

        private void SendJson(GatewayContext ctx, int status, string json)
        {
            SendBytes(ctx, status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json ?? "{}"), "no-store");
        }

        private void RespondRedirect(GatewayContext ctx, string location)
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers["Location"] = location;
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.Body = new byte[0];
        }

        private void SendHtml(GatewayContext ctx, int status, string html, string cacheControl)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(html ?? "");
            bool gzip = AcceptsGzip(ctx) && bytes.Length > 1024;
            if (gzip)
            {
                bytes = GzipBytes(bytes);
                ctx.Response.Headers["Content-Encoding"] = "gzip";
                ctx.Response.Headers["Vary"] = "Accept-Encoding";
            }
            SendBytes(ctx, status, "text/html; charset=utf-8", bytes, cacheControl);
        }

        private void SendLocalPage(GatewayContext ctx, int status, string title, string message, string detail)
        {
            SendLocalPage(ctx, status, title, message, detail, false, null);
        }

        private void SendLocalPage(GatewayContext ctx, int status, string title, string message, string detail, bool about)
        {
            SendLocalPage(ctx, status, title, message, detail, about, null);
        }

        private void SendLocalPage(GatewayContext ctx, int status, string title, string message, string detail, bool about, string contentHtml)
        {
            string body = contentHtml ?? LocalContent(title, message, detail, about);
            string html = PageShell(title, body);
            SendHtml(ctx, status, html, "no-store");
        }

        private string LocalContent(string title, string message, string detail, bool about)
        {
            var sb = new StringBuilder();
            sb.Append("<h1>").Append(Util.HtmlEncode(title)).Append("</h1>");
            if (!string.IsNullOrEmpty(message)) sb.Append("<p class=\"lead\">").Append(Util.HtmlEncode(message).Replace("\n", "<br>")).Append("</p>");
            if (!string.IsNullOrEmpty(detail))
                sb.Append("<pre class=\"detail\">").Append(Util.HtmlEncode(detail)).Append("</pre>");
            if (about)
            {
                sb.Append("<div class=\"card\"><b>两个入口、两套身份（互不共享）</b><p>① <b>只读加速入口</b>：<code>http://127.0.0.1:").Append(Port).Append("</code> —— 公开内容走 GitHubFast 网页镜像 + 公共文件镜像，快，但不登录、不写入；<br>② <b>官方登录通道</b>：<code>http://localhost:").Append(Port).Append("</code> —— 登录/写操作走这里。该来源下的页面、Cookie、POST、CSRF Token 只转发给官方 <code>github.com</code>，<b>不经过任何公共镜像</b>；登录态只保存在你浏览器里 localhost 来源的 Cookie 中。<br>两个来源的 Cookie 由浏览器天然隔离，所以在只读入口的登录状态不会带到官方通道，反之亦然。</p></div>");
                sb.Append("<div class=\"card\"><b>它是怎么工作的</b><p>只读入口把页面请求交给公开的 GitHub 网页镜像 GitHubFast，把图片/脚本等静态资源交给 GitHub 资源 CDN 或公共文件镜像，并把 Release、ZIP、Raw 下载跳到当前最快的文件镜像；搜索走 GitHub API（公共镜像转发）。官方通道则把请求直接发给官方 github.com / api.github.com（时好时坏，超时会自动重试一次）。</p></div>");
                sb.Append("<div class=\"card\"><b>能做什么</b><p>只读入口：浏览公开仓库、文件、Issue/PR、Releases、用户主页，搜索公开仓库和用户，多线程下载 Release / ZIP / Raw。<br>官方通道：用你的 GitHub 账号登录（密码 + TOTP 验证码；Passkey/WebAuthn 可能因来源不是 github.com 而不可用）、Star/Fork、Issue/PR 评论、通知、设置、私有仓库页面浏览，以及通过网关代理的 Raw 读取。公开内容仍建议回只读入口，速度更好。</p></div>");
                sb.Append("<div class=\"card warn\"><b>安全边界</b><p>① 只读入口不代理登录/写操作，请不要在只读入口（127.0.0.1）输入账号、密码或 Token；登录只在 localhost 官方通道进行，凭据只到 GitHub 官方。<br>② 只读入口的页面与文件经过公共镜像/代理，它们能看到、理论上也能篡改传输内容；下载可执行文件请核对官方 SHA256 或签名。<br>③ 官方通道完全依赖直连质量：当前网络直连 GitHub 时好时坏，页面超时请刷新重试（工具会自动重试一次）。<br>④ 本工具不是 VPN：不访问私有仓库的 git push、不加速 GitHub 以外站点、不绕过网络管制；私有仓库的 codeload 归档下载/大文件可能仍受限。<br>⑤ 镜像站可能限流或临时失效，稍后重试即可。</p></div>");
                sb.Append("<div class=\"card\"><b>小提示</b><p>只读入口的搜索框会由本工具用 API 完成公开仓库/用户搜索；官方通道的搜索走 GitHub 官方搜索页（登录后可搜代码）。加速下载大文件建议用主窗口的“加速下载文件”。主窗口“登录 GitHub（官方）”按钮直达官方通道。</p></div>");
            }
            sb.Append("<div class=\"actions\">");
            sb.Append("<a class=\"btn primary\" href=\"/\">回到 GitHub 首页</a>");
            if (OfficialMode) sb.Append("<a class=\"btn\" href=\"http://127.0.0.1:").Append(Port).Append("/\">只读加速入口</a>");
            else sb.Append("<a class=\"btn\" href=\"http://localhost:").Append(Port).Append("/login\">登录 GitHub（官方）</a>");
            sb.Append("<a class=\"btn\" href=\"/__about\">使用说明</a></div>");
            return sb.ToString();
        }

        private string PageShell(string title, string body)
        {
            return "<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                   "<title>" + Util.HtmlEncode(title) + " · GitHub 畅行</title>" +
                   "<style>" +
                   ":root{color-scheme:dark}*{box-sizing:border-box}" +
                   "body{margin:0;background:#0d1117;color:#e6edf3;font:15px/1.65 system-ui,-apple-system,'Segoe UI','Microsoft YaHei',sans-serif}" +
                   ".wrap{max-width:880px;margin:0 auto;padding:38px 22px 60px}" +
                   ".top{display:flex;align-items:center;gap:10px;margin-bottom:26px}" +
                   ".top a{color:#e6edf3;text-decoration:none;font-weight:700;font-size:17px}" +
                   ".dot{width:10px;height:10px;border-radius:50%;background:#3fb950;box-shadow:0 0 12px #3fb950}" +
                   "h1{font-size:24px;margin:0 0 12px;letter-spacing:.2px}" +
                   "p{margin:10px 0;color:#c9d1d9}" +
                   ".lead{font-size:16px}" +
                   ".detail{white-space:pre-wrap;word-break:break-word;background:#161b22;border:1px solid #30363d;border-radius:10px;padding:12px 14px;color:#8b949e;font-size:13px;margin:14px 0}" +
                   ".card{background:#161b22;border:1px solid #30363d;border-radius:12px;padding:14px 16px;margin:12px 0}" +
                   ".card b{display:block;margin-bottom:4px;color:#e6edf3}" +
                   ".card p{margin:4px 0;color:#c9d1d9;font-size:14px}" +
                   ".card.warn{border-color:#5a3e13;background:#1d1a12}" +
                   ".card.warn b{color:#f0b429}" +
                   "code{background:#1f2630;border:1px solid #30363d;border-radius:5px;padding:1px 5px;font-size:13px}" +
                   ".actions{display:flex;gap:10px;flex-wrap:wrap;margin-top:24px}" +
                   ".btn{display:inline-block;padding:9px 16px;border-radius:9px;border:1px solid #30363d;background:#21262d;color:#e6edf3;text-decoration:none;font-size:14px}" +
                   ".btn:hover{background:#30363d}" +
                   ".btn.primary{background:#238636;border-color:#2ea043;font-weight:600}" +
                   ".btn.primary:hover{background:#2ea043}" +
                   "a{color:#58a6ff}" +
                   "input[type=text],input[type=search]{background:#0d1117;border:1px solid #30363d;color:#e6edf3;border-radius:8px;padding:9px 12px;font-size:14px;outline:none}" +
                   "input[type=text]:focus,input[type=search]:focus{border-color:#58a6ff}" +
                   "button{cursor:pointer}" +
                   "</style></head><body><div class=\"wrap\"><div class=\"top\"><span class=\"dot\" style=\"" + (OfficialMode ? "background:#f0b429;box-shadow:0 0 12px #f0b429" : "") + "\"></span><a href=\"/\">GitHub 畅行</a><span style=\"color:" + (OfficialMode ? "#f0b429" : "#8b949e") + ";font-size:12px;margin-left:auto\">" +
                   (OfficialMode ? "官方登录通道 · 凭据只走 GitHub 官方 · localhost:" + Port : "本地只读加速 · 127.0.0.1:" + Port) + "</span></div>" +
                   (OfficialMode ? "" : "<form action=\"/search\" method=\"get\" style=\"display:flex;gap:8px;margin-bottom:22px\"><input type=\"hidden\" name=\"type\" value=\"repositories\"><input name=\"q\" type=\"search\" placeholder=\"搜索公开仓库，例如 fastgithub\" style=\"flex:1;min-width:0\"><button class=\"btn primary\" type=\"submit\">搜索</button></form>") +
                   body + "</div></body></html>";
        }

        private string AboutText()
        {
            return ""; // content rendered by LocalContent(about=true)
        }

        private string AboutHtml()
        {
            return PageShell("使用说明", LocalContent("使用说明", null, null, true));
        }

        private string HealthJson()
        {
            try
            {
                var rows = new List<Dictionary<string, object>>();
                foreach (var m in Mirrors.All)
                {
                    var d = new Dictionary<string, object>();
                    d["id"] = m.Id;
                    d["name"] = m.Name;
                    d["status"] = m.Status;
                    d["rawMs"] = Math.Round(m.RawMs, 0);
                    d["speedKBps"] = Math.Round(m.SpeedKBps, 1);
                    d["downloadOk"] = m.DownloadOk;
                    d["apiOk"] = m.ApiOk;
                    d["clone"] = m.Clone;
                    d["api"] = m.Api;
                    d["error"] = m.Error;
                    rows.Add(d);
                }
                var root = new Dictionary<string, object>();
                root["ok"] = true;
                root["name"] = AppInfo.Name;
                root["version"] = AppInfo.Version;
                root["port"] = Port;
                root["baseUrl"] = BaseUrl;
                root["webMirror"] = new Dictionary<string, object> { { "status", MirrorManager.WebStatus }, { "ms", Math.Round(MirrorManager.WebMs, 0) } };
                root["direct"] = new Dictionary<string, object> { { "status", MirrorManager.DirectStatus }, { "ms", Math.Round(MirrorManager.DirectMs, 0) } };
                var bd = MirrorManager.BestDownload();
                var br = MirrorManager.BestRaw();
                var bc = MirrorManager.BestClone();
                var ba = MirrorManager.BestApi();
                root["bestDownload"] = bd == null ? "" : bd.Id;
                root["bestRaw"] = br == null ? "" : br.Id;
                root["bestClone"] = bc == null ? "" : bc.Id;
                root["bestApi"] = ba == null ? "" : ba.Id;
                root["probeDone"] = MirrorManager.ProbeDone;
                root["mirrors"] = rows;
                return Json.Serialize(root);
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"error\":\"" + EscapeJson(ex.Message) + "\"}";
            }
        }
    }
}
