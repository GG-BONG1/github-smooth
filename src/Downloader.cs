using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GitHubSmooth
{
    public class DownloadProgress
    {
        public long Total;
        public long Done;
        public double SpeedBps;
        public string Phase = "";
        public int ChunksDone;
        public int ChunksTotal;
        public string Message = "";
    }

    /// <summary>
    /// Multi-connection, multi-mirror downloader for public GitHub files
    /// (Release assets, raw files, archive ZIP/TAR).
    /// </summary>
    public static class Downloader
    {
        private class Chunk
        {
            public int Index;
            public long Start;
            public long End;
            public long Length { get { return End - Start + 1; } }
        }

        /// <summary>Convert a pasted GitHub / gateway URL into the original canonical URL.</summary>
        public static string NormalizeOriginalUrl(string input, out string error)
        {
            error = "";
            string s = (input ?? "").Trim().Trim('"');
            if (s.Length == 0) { error = "请输入 GitHub 文件链接（Release / Raw / ZIP）"; return null; }

            // If someone pasted a mirror-prefixed URL, strip the prefix back to the GitHub URL.
            int idx = s.IndexOf("https://github.com/", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) idx = s.IndexOf("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) idx = s.IndexOf("https://codeload.github.com/", StringComparison.OrdinalIgnoreCase);
            if (idx > 0) s = s.Substring(idx);

            if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s;

            Uri uri;
            if (!Uri.TryCreate(s, UriKind.Absolute, out uri)) { error = "链接格式不正确"; return null; }
            string host = uri.Host.ToLowerInvariant();

            // local gateway URL -> map back
            if ((host == "127.0.0.1" || host == "localhost"))
            {
                string p = uri.AbsolutePath;
                if (p.StartsWith("/__raw/")) return "https://raw.githubusercontent.com" + p.Substring("/__raw".Length);
                // /owner/repo/raw/... -> raw.githubusercontent.com
                Match rm = Regex.Match(p, "^/([^/]+)/([^/]+)/raw/(.+)$");
                if (rm.Success) return "https://raw.githubusercontent.com/" + rm.Groups[1].Value + "/" + rm.Groups[2].Value + "/" + rm.Groups[3].Value;
                // /owner/repo/{archive,releases}...
                if (Regex.IsMatch(p, "^/[^/]+/[^/]+/(archive|releases|zipball|tarball)/")) return "https://github.com" + p;
                error = "这是本工具的加速页面地址，不是可下载的文件链接";
                return null;
            }

            if (host == "raw.githubusercontent.com")
            {
                return uri.GetLeftPart(UriPartial.Path) + (string.IsNullOrEmpty(uri.Query) ? "" : uri.Query);
            }
            if (host == "github.com" || host == "www.github.com")
            {
                string p = uri.AbsolutePath;
                Match rm = Regex.Match(p, "^/([^/]+)/([^/]+)/raw/(.+)$");
                if (rm.Success) return "https://raw.githubusercontent.com/" + rm.Groups[1].Value + "/" + rm.Groups[2].Value + "/" + rm.Groups[3].Value;
                if (Regex.IsMatch(p, "^/[^/]+/[^/]+/(archive|releases|zipball|tarball)/"))
                    return "https://github.com" + p + (string.IsNullOrEmpty(uri.Query) ? "" : uri.Query);
                if (Regex.IsMatch(p, "^/[^/]+/[^/]+/raw/"))
                    return "https://github.com" + p;
                error = "这是 GitHub 页面链接，不是文件下载链接。请粘贴 Release 资产、Raw 文件或仓库 ZIP 的链接（浏览页面请用主窗口“加速打开”）";
                return null;
            }
            if (host == "codeload.github.com")
            {
                return uri.GetLeftPart(UriPartial.Path) + (string.IsNullOrEmpty(uri.Query) ? "" : uri.Query);
            }
            error = "只支持 GitHub 的文件链接（github.com / raw.githubusercontent.com / codeload.github.com）";
            return null;
        }

        public static List<string> BuildCandidateUrls(string original)
        {
            bool isRaw = original.StartsWith("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase);
            var mirrors = MirrorManager.Candidates(!isRaw, false);
            var urls = new List<string>();
            foreach (var m in mirrors)
            {
                try
                {
                    string u = m.AcceleratedUrl(original);
                    if (!string.IsNullOrEmpty(u) && !urls.Contains(u)) urls.Add(u);
                }
                catch { }
            }
            return urls;
        }

        public static string SuggestFileName(string original, string contentDisposition)
        {
            string name = ParseContentDisposition(contentDisposition);
            if (!string.IsNullOrEmpty(name)) return Util.SafeFileName(name);
            try
            {
                var uri = new Uri(original);
                string p = uri.AbsolutePath;
                Match am = Regex.Match(p, "^/([^/]+)/([^/]+)/archive/(.+)$");
                if (am.Success)
                {
                    string repo = am.Groups[2].Value;
                    string tail = am.Groups[3].Value; // refs/heads/main.zip
                    string[] seg = tail.Split('/');
                    string last = seg[seg.Length - 1];
                    string refName = seg.Length >= 2 ? seg[seg.Length - 2] : "";
                    // refs/heads/main.zip -> main.zip
                    if (last.EndsWith(".zip") || last.EndsWith(".tar.gz"))
                    {
                        string ext = last.EndsWith(".tar.gz") ? ".tar.gz" : ".zip";
                        string baseName = last.Substring(0, last.Length - ext.Length);
                        return Util.SafeFileName(repo + "-" + baseName + ext);
                    }
                    return Util.SafeFileName(repo + "-" + last);
                }
                Match lm = Regex.Match(p, "^/([^/]+)/([^/]+)/(zipball|tarball)/(.+)$");
                if (lm.Success)
                {
                    string repo = lm.Groups[2].Value;
                    string ext = lm.Groups[3].Value == "zipball" ? ".zip" : ".tar.gz";
                    string tail = lm.Groups[4].Value.TrimEnd('/');
                    tail = tail.Replace("/", "-");
                    return Util.SafeFileName(repo + "-" + tail + ext);
                }
                string lastSeg = p.TrimEnd('/').Split('/').Last();
                return Util.SafeFileName(Uri.UnescapeDataString(lastSeg));
            }
            catch { return "download.bin"; }
        }

        private static string ParseContentDisposition(string cd)
        {
            if (string.IsNullOrEmpty(cd)) return null;
            try
            {
                Match m = Regex.Match(cd, @"filename\*\s*=\s*([^;]+)", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string v = m.Groups[1].Value.Trim().Trim('"');
                    int idx = v.IndexOf("''", StringComparison.Ordinal);
                    if (idx >= 0) v = v.Substring(idx + 2);
                    return Uri.UnescapeDataString(v);
                }
                m = Regex.Match(cd, @"filename\s*=\s*""?([^"";]+)""?", RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value.Trim();
            }
            catch { }
            return null;
        }

        public static string EnsureUniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 1; i < 1000; i++)
            {
                string p = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(p)) return p;
            }
            return Path.Combine(dir, name + "-" + DateTime.Now.Ticks + ext);
        }

        /// <summary>Download the file. Returns the final path. Throws OperationCanceledException when cancelled.</summary>
        public static string Download(string original, string outputPath, Action<DownloadProgress> onProgress, CancellationToken token)
        {
            if (onProgress == null) onProgress = delegate { };
            List<string> urls = BuildCandidateUrls(original);
            if (urls.Count == 0) throw new Exception("没有可用的加速线路（请先在线路体检或检查网络）");

            Log.Info("开始下载: " + original + "（候选线路 " + urls.Count + " 条）");

            // ---- probe size / range / filename ----
            long totalSize = -1;
            bool rangeOk = false;
            string disposition = "";
            string probeError = "";
            int probed = 0;
            foreach (string u in urls)
            {
                if (probed >= 6) break;
                probed++;
                long size; bool range; string cd;
                if (Probe(u, token, out size, out range, out cd, out probeError))
                {
                    totalSize = size;
                    rangeOk = range;
                    disposition = cd;
                    break;
                }
                Log.Warn("探测下载大小失败: " + HostOf(u) + " :: " + probeError);
            }
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);

            string fileName = SuggestFileName(original, disposition);
            string outPath = outputPath;
            if (string.IsNullOrEmpty(outPath))
            {
                Directory.CreateDirectory(Paths.DownloadsDir);
                outPath = EnsureUniquePath(Path.Combine(Paths.DownloadsDir, fileName));
            }
            else
            {
                if (Directory.Exists(outPath)) outPath = Path.Combine(outPath, fileName);
                string dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(outPath)) outPath = EnsureUniquePath(outPath);
            }
            string tmp = outPath + ".part";
            if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }

            var prog = new DownloadProgress();
            prog.Total = totalSize > 0 ? totalSize : 0;
            prog.Phase = "下载中";
            progressSink = onProgress;
            progressState = prog;
            var sw = Stopwatch.StartNew();
            long prevBytes = 0;
            DateTime prevTime = DateTime.UtcNow;
            object progLock = new object();
            long bytesDone = 0;

            Timer timer = new Timer(delegate(object st)
            {
                lock (progLock)
                {
                    long done = Interlocked.Read(ref bytesDone);
                    prog.Done = done;
                    prog.Total = Math.Max(prog.Total, totalSize);
                    DateTime now = DateTime.UtcNow;
                    double dt = (now - prevTime).TotalSeconds;
                    if (dt > 0.05)
                    {
                        double inst = (done - prevBytes) / dt;
                        prog.SpeedBps = prog.SpeedBps <= 0 ? inst : (prog.SpeedBps * 0.65 + inst * 0.35);
                        prevBytes = done;
                        prevTime = now;
                    }
                    try { onProgress(prog); } catch { }
                }
            }, null, 250, 250);

            try
            {
                bool usedMulti = false;
                int chunkCount = 1;
                if (rangeOk && totalSize >= 1024 * 1024)
                {
                    if (totalSize >= 8 * 1024 * 1024) chunkCount = 6;
                    else if (totalSize >= 3 * 1024 * 1024) chunkCount = 4;
                    else chunkCount = 2;
                    usedMulti = true;
                }

                if (usedMulti && chunkCount > 1)
                {
                    prog.ChunksTotal = chunkCount;
                    try
                    {
                        MultiDownload(urls, tmp, totalSize, chunkCount, token, delegate(int n) { Interlocked.Add(ref bytesDone, n); });
                        // verify
                        var fi = new FileInfo(tmp);
                        if (fi.Length != totalSize)
                        {
                            // corrupt/partial: fall through to single stream
                            Log.Warn("分片文件大小不符: " + fi.Length + " / " + totalSize + "，改用单线程重试");
                            try { File.Delete(tmp); } catch { }
                            throw new RetrySingleException("分片大小不符");
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                        Log.Warn("分片下载失败，改用单线程: " + ex.Message);
                        try { File.Delete(tmp); } catch { }
                        bytesDone = 0;
                        prog.SpeedBps = 0;
                        SingleDownload(urls, tmp, token, delegate(int n) { Interlocked.Add(ref bytesDone, n); });
                    }
                }
                else
                {
                    SingleDownload(urls, tmp, token, delegate(int n) { Interlocked.Add(ref bytesDone, n); });
                }

                timer.Dispose();
                if (token.IsCancellationRequested) throw new OperationCanceledException(token);

                // finalize
                string finalPath = outPath;
                try { if (File.Exists(finalPath)) finalPath = EnsureUniquePath(finalPath); } catch { }
                File.Move(tmp, finalPath);
                long finalLen = 0;
                try { finalLen = new FileInfo(finalPath).Length; } catch { }
                prog.Done = finalLen;
                if (finalLen > 0) prog.Total = finalLen;
                prog.Phase = "完成";
                prog.Message = "已保存到 " + finalPath;
                prog.SpeedBps = 0;
                try { onProgress(prog); } catch { }
                Log.Info("下载完成: " + finalPath + " (" + Util.FormatBytes(finalLen) + ", " + sw.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s)");
                return finalPath;
            }
            catch (OperationCanceledException)
            {
                try { timer.Dispose(); } catch { }
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                Log.Warn("下载已取消: " + original);
                throw;
            }
            catch (Exception)
            {
                try { timer.Dispose(); } catch { }
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            finally
            {
                progressSink = null;
                progressState = null;
            }
        }

        // these two are only used to keep the compiler happy about unused locals in older code paths
        private static Action<DownloadProgress> progressSink;
        private static DownloadProgress progressState;

        private class RetrySingleException : Exception
        {
            public RetrySingleException(string msg) : base(msg) { }
        }

        private static string HostOf(string url)
        {
            try { return new Uri(url).Host; } catch { return "?"; }
        }

        /// <summary>GET with Range: bytes=0-0 to learn file size / range support / filename.</summary>
        private static bool Probe(string url, CancellationToken token, out long size, out bool range, out string disposition, out string error)
        {
            size = -1; range = false; disposition = ""; error = "";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = AppInfo.UserAgent;
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                req.AllowAutoRedirect = true;
                req.AddRange(0, 0);
                req.AutomaticDecompression = DecompressionMethods.None;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    disposition = resp.Headers["Content-Disposition"] ?? "";
                    if (code == 206)
                    {
                        string cr = resp.Headers["Content-Range"] ?? "";
                        Match m = Regex.Match(cr, @"bytes\s+\d+-\d+/(\d+)");
                        if (m.Success)
                        {
                            long.TryParse(m.Groups[1].Value, out size);
                            range = size > 0;
                        }
                        if (size <= 0) { range = false; }
                        return true;
                    }
                    if (code == 200)
                    {
                        if (resp.ContentLength > 0) size = resp.ContentLength;
                        range = false;
                        return true;
                    }
                    error = "HTTP " + code;
                    return false;
                }
            }
            catch (WebException wex)
            {
                var r = wex.Response as HttpWebResponse;
                if (r != null) { error = "HTTP " + (int)r.StatusCode; try { r.Close(); } catch { } }
                else error = wex.Status + ": " + wex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        private static void SingleDownload(List<string> urls, string tmp, CancellationToken token, Action<int> onBytes)
        {
            Exception last = null;
            foreach (string url in urls)
            {
                if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.UserAgent = AppInfo.UserAgent;
                    req.Timeout = 20000;
                    req.ReadWriteTimeout = 30000;
                    req.AllowAutoRedirect = true;
                    req.AutomaticDecompression = DecompressionMethods.None;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        int code = (int)resp.StatusCode;
                        if (code != 200) throw new Exception("HTTP " + code);
                        using (var stream = resp.GetResponseStream())
                        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.Read))
                        {
                            byte[] buf = new byte[65536];
                            int n;
                            while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                            {
                                if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                                fs.Write(buf, 0, n);
                                onBytes(n);
                            }
                        }
                    }
                    Log.Info("单线程下载成功: " + HostOf(url));
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    last = ex;
                    Log.Warn("单线程线路失败 " + HostOf(url) + " :: " + ex.Message);
                }
            }
            throw new Exception("所有线路下单线程下载都失败了：" + (last == null ? "未知" : last.Message), last);
        }

        private static void MultiDownload(List<string> urls, string tmp, long total, int chunkCount, CancellationToken token, Action<int> onBytes)
        {
            // preallocate the temp file
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
            {
                fs.SetLength(total);
            }
            var chunks = new List<Chunk>();
            long chunkSize = (long)Math.Ceiling((double)total / chunkCount);
            for (int i = 0; i < chunkCount; i++)
            {
                long start = i * chunkSize;
                long end = Math.Min(total - 1, start + chunkSize - 1);
                if (start > end) break;
                chunks.Add(new Chunk { Index = i, Start = start, End = end });
            }
            int actual = chunks.Count;
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var tasks = new Task[actual];
                for (int i = 0; i < actual; i++)
                {
                    Chunk c = chunks[i];
                    tasks[i] = Task.Factory.StartNew(delegate
                    {
                        RunChunkWithRetries(c, actual, urls, tmp, linked.Token, token, onBytes);
                    }, TaskCreationOptions.LongRunning);
                }
                try
                {
                    Task.WaitAll(tasks);
                }
                catch (AggregateException aex)
                {
                    if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                    var real = aex.Flatten().InnerExceptions.FirstOrDefault();
                    throw new Exception(real == null ? "分片下载失败" : real.Message, real);
                }
            }
            Log.Info("多线程下载完成（" + actual + " 段）");
        }

        private static void RunChunkWithRetries(Chunk c, int totalChunks, List<string> urls, string tmp, CancellationToken linkedToken, CancellationToken userToken, Action<int> onBytes)
        {
            Exception last = null;
            int attempts = Math.Min(urls.Count * 2, 8);
            for (int a = 0; a < attempts; a++)
            {
                if (linkedToken.IsCancellationRequested || userToken.IsCancellationRequested) throw new OperationCanceledException();
                string url = urls[(c.Index + a) % urls.Count];
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.UserAgent = AppInfo.UserAgent;
                    req.Timeout = 20000;
                    req.ReadWriteTimeout = 25000;
                    req.AllowAutoRedirect = true;
                    req.AddRange(c.Start, c.End);
                    req.AutomaticDecompression = DecompressionMethods.None;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        int code = (int)resp.StatusCode;
                        if (code != 206) throw new Exception("线路不支持分段 (HTTP " + code + ")");
                        long written = 0;
                        using (var stream = resp.GetResponseStream())
                        using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                        {
                            fs.Seek(c.Start, SeekOrigin.Begin);
                            byte[] buf = new byte[65536];
                            int n;
                            while (written < c.Length && (n = stream.Read(buf, 0, buf.Length)) > 0)
                            {
                                if (linkedToken.IsCancellationRequested || userToken.IsCancellationRequested) throw new OperationCanceledException();
                                int use = (int)Math.Min(n, c.Length - written);
                                fs.Write(buf, 0, use);
                                written += use;
                                onBytes(use);
                            }
                        }
                        if (written < c.Length) throw new Exception("分段数据不完整 (" + written + "/" + c.Length + ")");
                    }
                    Log.Info("分片 " + (c.Index + 1) + "/" + totalChunks + " 完成 via " + HostOf(url));
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    last = ex;
                    Log.Warn("分片 " + (c.Index + 1) + " 线路失败 " + HostOf(url) + " :: " + ex.Message);
                    if (linkedToken.IsCancellationRequested) break;
                    Thread.Sleep(200);
                }
            }
            throw new Exception("分片 " + (c.Index + 1) + " 失败: " + (last == null ? "未知" : last.Message), last);
        }
    }
}
