using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace GitHubSmooth
{
    public class GatewayRequest
    {
        public string HttpMethod = "GET";
        public string RawUrl = "/";
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Body = new byte[0];

        public string Header(string name)
        {
            string v;
            return Headers.TryGetValue(name, out v) ? v : "";
        }
    }

    public class GatewayResponse
    {
        public int StatusCode = 200;
        public string ContentType = "text/plain; charset=utf-8";
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<KeyValuePair<string, string>> ExtraHeaders = new List<KeyValuePair<string, string>>();
        public byte[] Body = new byte[0];

        public void AddHeader(string name, string value)
        {
            if (string.IsNullOrEmpty(name) || value == null) return;
            ExtraHeaders.Add(new KeyValuePair<string, string>(name, value));
        }
    }

    public class GatewayContext
    {
        public GatewayRequest Request;
        public GatewayResponse Response;
    }

    /// <summary>
    /// Tiny HTTP/1.1 server on TcpListener. HttpListener depends on HTTP.sys and can be
    /// unavailable in restricted/sandboxed sessions, so the gateway brings its own loopback server.
    /// Every response is fully buffered and the connection is closed afterwards (Connection: close).
    /// </summary>
    public class MiniHttpServer
    {
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private readonly Action<GatewayContext> _handler;

        public MiniHttpServer(Action<GatewayContext> handler)
        {
            _handler = handler;
        }

        public bool Start(int preferredPort, out int port, out string error)
        {
            error = "";
            port = 0;
            int start = preferredPort;
            if (start < 1024 || start > 65000) start = AppInfo.DefaultPort;
            for (int p = start; p < start + 25 && p <= 65535; p++)
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, p);
                    l.Start(128);
                    _listener = l;
                    port = p;
                    _running = true;
                    _thread = new Thread(AcceptLoop);
                    _thread.IsBackground = true;
                    _thread.Name = "MiniHttpAccept";
                    _thread.Start();
                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            }
            return false;
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            _listener = null;
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(20);
                    continue;
                }
                ThreadPool.QueueUserWorkItem(ProcessClient, client);
            }
        }

        private void ProcessClient(object state)
        {
            var client = (TcpClient)state;
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = 15000;
                    client.SendTimeout = 60000;
                    NetworkStream stream = client.GetStream();
                    GatewayRequest req = ReadRequest(stream);
                    if (req == null) return;
                    var resp = new GatewayResponse();
                    var ctx = new GatewayContext { Request = req, Response = resp };
                    try
                    {
                        _handler(ctx);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("网关处理异常 " + req.RawUrl + " :: " + ex.Message);
                        resp = new GatewayResponse();
                        resp.StatusCode = 500;
                        resp.ContentType = "text/plain; charset=utf-8";
                        resp.Body = Encoding.UTF8.GetBytes("网关内部错误: " + ex.Message);
                        ctx.Response = resp;
                    }
                    WriteResponse(stream, req, resp);
                }
            }
            catch
            {
                // client went away / timeout: nothing to do
            }
        }

        private class BodyReader
        {
            private readonly NetworkStream _stream;
            private readonly byte[] _prefix;
            private int _pos;

            public BodyReader(NetworkStream stream, byte[] data, int start)
            {
                _stream = stream;
                _prefix = data;
                _pos = start;
            }

            private int ReadByte()
            {
                if (_pos < _prefix.Length) return _prefix[_pos++];
                int b = _stream.ReadByte();
                return b;
            }

            public byte[] ReadExact(int count)
            {
                byte[] result = new byte[count];
                int done = 0;
                while (done < count)
                {
                    if (_pos < _prefix.Length)
                    {
                        int take = Math.Min(count - done, _prefix.Length - _pos);
                        Buffer.BlockCopy(_prefix, _pos, result, done, take);
                        _pos += take;
                        done += take;
                    }
                    else
                    {
                        int n = _stream.Read(result, done, count - done);
                        if (n <= 0) throw new IOException("请求体不完整");
                        done += n;
                    }
                }
                return result;
            }

            private string ReadLine()
            {
                var sb = new StringBuilder();
                while (sb.Length < 8192)
                {
                    int b = ReadByte();
                    if (b < 0) break;
                    if (b == 13)
                    {
                        int n = ReadByte();
                        if (n == 10) break;
                        if (n >= 0) sb.Append((char)n);
                        continue;
                    }
                    sb.Append((char)b);
                }
                return sb.ToString();
            }

            public byte[] ReadChunked(int limit)
            {
                using (var ms = new MemoryStream())
                {
                    while (true)
                    {
                        string sizeLine = ReadLine();
                        int semi = sizeLine.IndexOf(';');
                        if (semi >= 0) sizeLine = sizeLine.Substring(0, semi);
                        sizeLine = sizeLine.Trim();
                        if (sizeLine.Length == 0) continue;
                        int size;
                        if (!int.TryParse(sizeLine, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out size)) throw new IOException("chunked 格式错误");
                        if (size == 0)
                        {
                            // consume trailers until blank line
                            while (true)
                            {
                                string line = ReadLine();
                                if (line.Length == 0) break;
                            }
                            break;
                        }
                        if (ms.Length + size > limit) throw new IOException("请求体过大");
                        byte[] chunk = ReadExact(size);
                        ms.Write(chunk, 0, chunk.Length);
                        ReadExact(2); // trailing CRLF
                    }
                    return ms.ToArray();
                }
            }
        }

        private static GatewayRequest ReadRequest(NetworkStream stream)
        {
            var ms = new MemoryStream();
            byte[] buf = new byte[8192];
            int headerEnd = -1;
            while (ms.Length < 131072)
            {
                int n = stream.Read(buf, 0, buf.Length);
                if (n <= 0) return null;
                ms.Write(buf, 0, n);
                byte[] arr = ms.ToArray();
                headerEnd = FindHeaderEnd(arr, arr.Length);
                if (headerEnd >= 0) break;
            }
            if (headerEnd < 0) return null;
            byte[] data = ms.ToArray();
            string head = Encoding.ASCII.GetString(data, 0, headerEnd);
            string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;
            string[] first = lines[0].Split(' ');
            if (first.Length < 2) return null;
            var req = new GatewayRequest();
            req.HttpMethod = first[0].Trim().ToUpperInvariant();
            req.RawUrl = first[1];
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                int idx = line.IndexOf(':');
                if (idx <= 0) continue;
                string key = line.Substring(0, idx).Trim();
                string val = line.Substring(idx + 1).Trim();
                if (key.Length == 0) continue;
                if (!req.Headers.ContainsKey(key)) req.Headers[key] = val;
            }
            // request body (needed for the official login / write channel)
            var reader = new BodyReader(stream, data, headerEnd + 4);
            int contentLength;
            if (int.TryParse(req.Header("Content-Length"), out contentLength) && contentLength > 0)
            {
                if (contentLength > 64 * 1024 * 1024) return null;
                req.Body = reader.ReadExact(contentLength);
            }
            else if (req.Header("Transfer-Encoding").IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                req.Body = reader.ReadChunked(64 * 1024 * 1024);
            }
            return req;
        }

        private static int FindHeaderEnd(byte[] data, int len)
        {
            for (int i = 0; i + 3 < len; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10) return i;
            }
            return -1;
        }

        private static void WriteResponse(NetworkStream stream, GatewayRequest req, GatewayResponse resp)
        {
            var sb = new StringBuilder(512);
            sb.Append("HTTP/1.1 ").Append(resp.StatusCode).Append(' ').Append(Reason(resp.StatusCode)).Append("\r\n");
            sb.Append("Content-Type: ").Append(string.IsNullOrEmpty(resp.ContentType) ? "application/octet-stream" : resp.ContentType).Append("\r\n");
            byte[] body = resp.Body ?? new byte[0];
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            sb.Append("Connection: close\r\n");
            foreach (var kv in resp.Headers)
            {
                string k = kv.Key;
                if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                    k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                    k.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                    k.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
                sb.Append(k).Append(": ").Append(Clean(kv.Value)).Append("\r\n");
            }
            if (resp.ExtraHeaders != null)
            {
                foreach (var kv in resp.ExtraHeaders)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                    sb.Append(Clean(kv.Key)).Append(": ").Append(Clean(kv.Value)).Append("\r\n");
                }
            }
            sb.Append("\r\n");
            byte[] header = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(header, 0, header.Length);
            if (!string.Equals(req.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase) && body.Length > 0)
            {
                stream.Write(body, 0, body.Length);
            }
            stream.Flush();
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r", " ").Replace("\n", " ");
        }

        private static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 301: return "Moved Permanently";
                case 302: return "Found";
                case 400: return "Bad Request";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 422: return "Unprocessable Entity";
                case 429: return "Too Many Requests";
                case 500: return "Internal Server Error";
                case 502: return "Bad Gateway";
                case 504: return "Gateway Timeout";
                default: return "OK";
            }
        }
    }
}
