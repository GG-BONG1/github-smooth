using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace GitHubSmooth
{
    public class MainForm : Form
    {
        private readonly Gateway _gateway;
        private readonly Settings _settings;
        private readonly bool _noOpen;
        private string _gatewayError = "";

        private Label _lblStatus;
        private Label _lblProbeStatus;
        private TextBox _txtAddress;
        private Button _btnOpen;
        private Button _btnDirect;
        private Button _btnGo;
        private Button _btnProbe;
        private Button _btnDownload;
        private Button _btnClone;
        private Button _btnCopyLink;
        private Button _btnHelp;
        private Button _btnLog;
        private CheckBox _chkAutoOpen;
        private DataGridView _grid;
        private NotifyIcon _tray;
        private ContextMenuStrip _trayMenu;
        private readonly StringBuilder _logBuffer = new StringBuilder();
        private Button _btnLogin;
        private CheckBox _chkEdge;
        private bool _loginNoticeShown;
        private bool _reallyExit;
        private bool _balloonShown;
        private bool _autoOpened;

        public MainForm(Gateway gateway, Settings settings, string gatewayError, bool noOpen)
        {
            _gateway = gateway;
            _settings = settings;
            _gatewayError = gatewayError ?? "";
            _noOpen = noOpen;
            BuildUi();
            Log.OnLog += LogHandler;
            MirrorManager.OnMirrorUpdated += MirrorUpdated;
            MirrorManager.OnProbeFinished += ProbeFinished;
            FormClosing += OnClosing;
            FormClosed += OnClosed;
            Shown += OnShown;
            Load += delegate { RefreshGrid(); };
            Native.UseDarkTitleBar(this);
        }

        // ------------------------------------------------------------------ UI
        private void BuildUi()
        {
            Text = "GitHub 畅行助手";
            ClientSize = new Size(740, 480);
            StartPosition = FormStartPosition.Manual;
            Location = new Point(40, 40);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Font(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var lblTitle = Theme.MakeLabel("GitHub 畅行助手", 17f, Theme.Text, true);
            lblTitle.Location = new Point(24, 12);
            Controls.Add(lblTitle);

            var lblSub = Theme.MakeLabel("只读加速 · 公开镜像 · 本地网关 · 免安装", 8.5f, Theme.Muted, false);
            lblSub.Location = new Point(26, 48);
            Controls.Add(lblSub);

            _lblStatus = Theme.MakeLabel("", 9f, Theme.Green, true);
            _lblStatus.Location = new Point(360, 24);
            _lblStatus.Size = new Size(356, 24);
            _lblStatus.TextAlign = ContentAlignment.MiddleRight;
            _lblStatus.AutoSize = false;
            Controls.Add(_lblStatus);

            _btnOpen = Theme.MakeButton("打开 GitHub", true);
            _btnOpen.Font = Theme.Font(12f, true);
            _btnOpen.Location = new Point(24, 78);
            _btnOpen.Size = new Size(200, 44);
            _btnOpen.Click += delegate { OpenGitHubHome(); };
            Controls.Add(_btnOpen);

            _btnDirect = Theme.MakeButton("直连官网", false);
            _btnDirect.Font = Theme.Font(8.5f);
            _btnDirect.Location = new Point(236, 88);
            _btnDirect.Size = new Size(88, 26);
            _btnDirect.Click += delegate { OpenUrl("https://github.com/"); };
            Controls.Add(_btnDirect);

            _btnLogin = Theme.MakeButton("登录 GitHub（官方）", false);
            _btnLogin.Font = Theme.Font(10f, true);
            _btnLogin.BackColor = Theme.GreenBg;
            _btnLogin.ForeColor = Color.White;
            _btnLogin.FlatAppearance.BorderSize = 0;
            _btnLogin.FlatAppearance.MouseOverBackColor = Color.FromArgb(46, 160, 67);
            _btnLogin.FlatAppearance.MouseDownBackColor = Color.FromArgb(35, 134, 54);
            _btnLogin.Location = new Point(336, 78);
            _btnLogin.Size = new Size(180, 44);
            _btnLogin.Click += delegate { OpenOfficialLogin(); };
            Controls.Add(_btnLogin);

            var lblLoginHint = Theme.MakeLabel("登录/写入只走官方，不经过公共镜像", 7.5f, Theme.Muted, false);
            lblLoginHint.Location = new Point(526, 93);
            Controls.Add(lblLoginHint);

            _txtAddress = Theme.MakeTextBox(false);
            _txtAddress.Location = new Point(24, 134);
            _txtAddress.Size = new Size(536, 30);
            _txtAddress.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; GoAddress(); }
            };
            Controls.Add(_txtAddress);

            _btnGo = Theme.MakeButton("加速打开", false);
            _btnGo.Location = new Point(568, 132);
            _btnGo.Size = new Size(148, 34);
            _btnGo.Click += delegate { GoAddress(); };
            Controls.Add(_btnGo);

            var lblProbe = Theme.MakeLabel("线路体检", 10.5f, Theme.Text, true);
            lblProbe.Location = new Point(24, 178);
            Controls.Add(lblProbe);

            _lblProbeStatus = Theme.MakeLabel("启动后自动检测…", 8.5f, Theme.Muted, false);
            _lblProbeStatus.Location = new Point(100, 181);
            _lblProbeStatus.AutoSize = false;
            _lblProbeStatus.Size = new Size(530, 22);
            _lblProbeStatus.AutoEllipsis = true;
            _lblProbeStatus.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(_lblProbeStatus);

            _btnProbe = Theme.MakeButton("重新测速", false);
            _btnProbe.Font = Theme.Font(8.5f);
            _btnProbe.Location = new Point(644, 174);
            _btnProbe.Size = new Size(72, 28);
            _btnProbe.Click += delegate { StartProbe(); };
            Controls.Add(_btnProbe);

            _grid = new DataGridView();
            _grid.Location = new Point(24, 208);
            _grid.Size = new Size(692, 140);
            _grid.TabStop = false;
            Theme.StyleGrid(_grid);
            _grid.Columns.Add("name", "线路");
            _grid.Columns.Add("type", "类型");
            _grid.Columns.Add("status", "状态");
            _grid.Columns.Add("detail", "延迟 / 下载速度");
            _grid.Columns[0].FillWeight = 30f;
            _grid.Columns[1].FillWeight = 14f;
            _grid.Columns[2].FillWeight = 19f;
            _grid.Columns[3].FillWeight = 37f;
            foreach (DataGridViewColumn c in _grid.Columns)
            {
                c.SortMode = DataGridViewColumnSortMode.NotSortable;
                c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            }
            Controls.Add(_grid);

            var lblTools = Theme.MakeLabel("工具", 10.5f, Theme.Text, true);
            lblTools.Location = new Point(24, 356);
            Controls.Add(lblTools);

            _btnDownload = Theme.MakeButton("加速下载文件…", false);
            _btnDownload.Location = new Point(24, 378);
            _btnDownload.Size = new Size(150, 34);
            _btnDownload.Click += delegate { OpenDownloadForm(); };
            Controls.Add(_btnDownload);

            _btnClone = Theme.MakeButton("复制 Git Clone 命令", false);
            _btnClone.Location = new Point(182, 378);
            _btnClone.Size = new Size(160, 34);
            _btnClone.Click += delegate { CopyCloneCommand(); };
            Controls.Add(_btnClone);

            _btnCopyLink = Theme.MakeButton("复制加速链接", false);
            _btnCopyLink.Location = new Point(350, 378);
            _btnCopyLink.Size = new Size(130, 34);
            _btnCopyLink.Click += delegate { CopyAcceleratedLink(); };
            Controls.Add(_btnCopyLink);

            _btnHelp = Theme.MakeButton("使用说明", false);
            _btnHelp.Location = new Point(488, 378);
            _btnHelp.Size = new Size(96, 34);
            _btnHelp.Click += delegate { ShowHelp(); };
            Controls.Add(_btnHelp);

            _btnLog = Theme.MakeButton("日志", false);
            _btnLog.Location = new Point(592, 378);
            _btnLog.Size = new Size(76, 34);
            _btnLog.Click += delegate { ShowLogDialog(); };
            Controls.Add(_btnLog);

            _chkAutoOpen = new CheckBox();
            _chkAutoOpen.Text = "启动时自动在浏览器打开 GitHub";
            _chkAutoOpen.Font = Theme.Font(8.5f);
            _chkAutoOpen.ForeColor = Theme.Muted;
            _chkAutoOpen.BackColor = Color.Transparent;
            _chkAutoOpen.AutoSize = true;
            _chkAutoOpen.Location = new Point(24, 422);
            _chkAutoOpen.Checked = _settings.AutoOpen;
            _chkAutoOpen.CheckedChanged += delegate
            {
                _settings.AutoOpen = _chkAutoOpen.Checked;
                try { _settings.Save(); } catch { }
            };
            Controls.Add(_chkAutoOpen);

            _chkEdge = new CheckBox();
            _chkEdge.Text = "优先用 Edge 打开";
            _chkEdge.Font = Theme.Font(8.5f);
            _chkEdge.ForeColor = Theme.Muted;
            _chkEdge.BackColor = Color.Transparent;
            _chkEdge.AutoSize = true;
            _chkEdge.Location = new Point(300, 422);
            _chkEdge.Checked = _settings.PreferEdge;
            _chkEdge.CheckedChanged += delegate
            {
                _settings.PreferEdge = _chkEdge.Checked;
                try { _settings.Save(); } catch { }
            };
            Controls.Add(_chkEdge);

            var lnkData = new LinkLabel();
            lnkData.Text = "打开数据目录";
            lnkData.Font = Theme.Font(8.5f);
            lnkData.LinkColor = Theme.Accent;
            lnkData.ActiveLinkColor = Theme.Accent;
            lnkData.VisitedLinkColor = Theme.Accent;
            lnkData.LinkBehavior = LinkBehavior.HoverUnderline;
            lnkData.BackColor = Color.Transparent;
            lnkData.AutoSize = true;
            lnkData.Location = new Point(632, 424);
            lnkData.LinkClicked += delegate { OpenFolder(Paths.DataDir); };
            Controls.Add(lnkData);

            var lblNote = Theme.MakeLabel("127.0.0.1 只读入口禁止登录/写入，公开内容走公共镜像（可能看到传输内容，下载请核对官方 SHA256）；登录/写操作请点“登录 GitHub（官方）”，只走 github.com。本工具不是 VPN，不能访问私有仓库的 push 或 GitHub 之外的站点。", 7.5f, Theme.Muted, false);
            lblNote.Location = new Point(24, 446);
            lblNote.MaximumSize = new Size(692, 34);
            lblNote.AutoSize = true;
            Controls.Add(lblNote);

            // tray icon
            _trayMenu = new ContextMenuStrip();
            _trayMenu.Items.Add("打开 GitHub", null, delegate { OpenGitHubHome(); });
            _trayMenu.Items.Add("登录 GitHub（官方通道）", null, delegate { OpenOfficialLogin(); });
            _trayMenu.Items.Add("显示主窗口", null, delegate { RestoreFromTray(); });
            _trayMenu.Items.Add("加速下载文件…", null, delegate { RestoreFromTray(); OpenDownloadForm(); });
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add("退出", null, delegate { ExitApplication(); });
            _tray = new NotifyIcon();
            try { _tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            _tray.Text = "GitHub 畅行助手";
            _tray.ContextMenuStrip = _trayMenu;
            _tray.Visible = true;
            _tray.DoubleClick += delegate { RestoreFromTray(); };

            Load += delegate
            {
                Native.SetCue(_txtAddress, "粘贴 GitHub 链接或 owner/repo，回车即可加速打开");
                UpdateStatusLabel();
                RefreshGrid();
            };
        }

        private void UpdateStatusLabel()
        {
            if (_gateway != null && _gatewayError.Length == 0 && _gateway.Port > 0)
            {
                _lblStatus.ForeColor = Theme.Green;
                _lblStatus.Text = "● 加速通道已就绪 · 127.0.0.1:" + _gateway.Port;
            }
            else if (_gatewayError.Length > 0)
            {
                _lblStatus.ForeColor = Theme.Red;
                _lblStatus.Text = "● 加速通道启动失败";
            }
            else
            {
                _lblStatus.ForeColor = Theme.Yellow;
                _lblStatus.Text = "● 加速通道启动中…";
            }
        }

        // ------------------------------------------------------------------ events
        private void OnShown(object sender, EventArgs e)
        {
            UiScale.Apply(this);
            BeginInvoke(new Action(delegate { UiScale.CenterForm(this); }));
            UpdateStatusLabel();
            if (_gatewayError.Length > 0)
            {
                Log.Error("加速通道启动失败: " + _gatewayError);
                MessageBox.Show(this, "本地加速网关启动失败：\n" + _gatewayError + "\n\n可能端口被占用或系统限制了本地监听。你仍可使用“直连官网”，或关闭占用端口的程序后重启本工具。", "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                Log.Info("就绪：" + _gateway.BaseUrl);
                if (!MirrorManager.ProbeDone && !MirrorManager.IsProbing) StartProbe();
                else if (MirrorManager.IsProbing)
                {
                    _btnProbe.Enabled = false;
                    _btnProbe.Text = "测速中";
                    _lblProbeStatus.ForeColor = Theme.Yellow;
                    _lblProbeStatus.Text = "正在检测线路（约 15–45 秒）…";
                }
                if (_settings.AutoOpen && !_autoOpened && !_noOpen)
                {
                    _autoOpened = true;
                    BeginInvoke(new Action(delegate { OpenGitHubHome(); }));
                }
            }
        }

        private void StartProbe()
        {
            if (MirrorManager.IsProbing) return;
            _btnProbe.Enabled = false;
            _btnProbe.Text = "测速中";
            _lblProbeStatus.ForeColor = Theme.Yellow;
            _lblProbeStatus.Text = "正在检测线路（约 15–45 秒）…";
            MirrorManager.ProbeAllAsync();
        }

        private void MirrorUpdated(FileMirror m)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                if (InvokeRequired) { BeginInvoke(new Action(RefreshGrid)); return; }
                RefreshGrid();
            }
            catch { }
        }

        private void ProbeFinished()
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                if (InvokeRequired) { BeginInvoke(new Action(ProbeFinishedUi)); return; }
                ProbeFinishedUi();
            }
            catch { }
        }

        private void ProbeFinishedUi()
        {
            _btnProbe.Enabled = true;
            _btnProbe.Text = "重新测速";
            _lblProbeStatus.ForeColor = Theme.Muted;
            MirrorManager.SavePreferences(_settings);
            try { _settings.Save(); } catch { }
            var bd = MirrorManager.BestDownload();
            _lblProbeStatus.Text = "测速完成 · 当前下载线路：" + (bd == null ? "—" : bd.Name) + (MirrorManager.WebStatus == 1 ? " · 网页镜像可用" : " · 网页镜像不可用");
            RefreshGrid();
        }

        private void RefreshGrid()
        {
            try
            {
                if (_grid == null || _grid.IsDisposed) return;
                _grid.SuspendLayout();
                _grid.Rows.Clear();

                string webStatus = MirrorManager.WebStatus == 1 ? "✓ 可用" : (MirrorManager.WebStatus == 2 ? "✗ 不可用" : "检测中…");
                string webDetail = MirrorManager.WebStatus == 1 ? string.Format("{0:0.0} 秒 / 页面（GitHubFast 网页镜像）", MirrorManager.WebMs / 1000.0) : (MirrorManager.WebStatus == 2 ? "网页镜像超时或被限流" : "等待检测");
                int wi = _grid.Rows.Add("GitHubFast 网页镜像", "网页镜像", webStatus, webDetail);
                StyleRow(wi, MirrorManager.WebStatus == 1 ? Theme.Green : (MirrorManager.WebStatus == 2 ? Theme.Red : Theme.Muted));

                string dStatus = MirrorManager.DirectStatus == 1 ? "✓ 可用" : (MirrorManager.DirectStatus == 2 ? "✗ 超时" : "检测中…");
                string dDetail = MirrorManager.DirectStatus == 1 ? string.Format("{0:0.0} 秒（直连）", MirrorManager.DirectMs / 1000.0) : "本地网络直连不稳定，建议走加速入口";
                int di = _grid.Rows.Add("GitHub 官方直连", "直连", dStatus, dDetail);
                StyleRow(di, MirrorManager.DirectStatus == 1 ? Theme.Green : (MirrorManager.DirectStatus == 2 ? Theme.Red : Theme.Muted));

                var bestD = MirrorManager.BestDownload(false);
                var bestR = MirrorManager.BestRaw(false);
                var bestC = MirrorManager.BestClone(false);
                foreach (var m in Mirrors.All)
                {
                    string st, detail;
                    if (m.Status == 0) { st = "检测中…"; detail = "等待检测"; }
                    else if (m.Status == 1)
                    {
                        st = "✓ 可用";
                        detail = string.Format("延迟 {0:0} ms", m.RawMs);
                        if (m.DownloadOk) detail += string.Format(" · 下载 {0:0} KB/s", m.SpeedKBps);
                        if (m.ApiOk) detail += " · API";
                        var tags = new System.Collections.Generic.List<string>();
                        if (m == bestD) tags.Add("下载");
                        if (m == bestR) tags.Add("Raw");
                        if (m == bestC) tags.Add("Clone");
                        if (tags.Count > 0) detail += " · 选用:" + string.Join("/", tags.ToArray());
                    }
                    else { st = "✗ 超时/不可用"; detail = string.IsNullOrEmpty(m.Error) ? "无响应" : m.Error; }
                    int ri = _grid.Rows.Add(m.Name, m.Native ? "网页+文件" : "文件线路", st, detail);
                    StyleRow(ri, m.Status == 1 ? Theme.Green : (m.Status == 2 ? Theme.Red : Theme.Muted));
                }
                try { _grid.ClearSelection(); _grid.CurrentCell = null; } catch { }
            }
            catch { }
            finally
            {
                try { _grid.ResumeLayout(); } catch { }
            }
        }

        private void StyleRow(int rowIndex, Color statusColor)
        {
            try
            {
                if (rowIndex < 0 || rowIndex >= _grid.Rows.Count) return;
                var row = _grid.Rows[rowIndex];
                row.Cells[0].Style.ForeColor = Theme.Text;
                row.Cells[1].Style.ForeColor = Theme.Muted;
                row.Cells[2].Style.ForeColor = statusColor;
                row.Cells[3].Style.ForeColor = Theme.Muted;
            }
            catch { }
        }

        // ------------------------------------------------------------------ actions
        private void OpenGitHubHome()
        {
            if (_gateway == null || _gateway.Port == 0 || _gatewayError.Length > 0)
            {
                MessageBox.Show(this, "本地加速通道尚未就绪，无法打开加速入口。\n" + (_gatewayError.Length > 0 ? _gatewayError : "请稍后再试，或使用“直连官网”。"), "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            OpenUrl(_gateway.BaseUrl + "/");
        }

        private void OpenOfficialLogin()
        {
            if (_gateway == null || _gateway.Port == 0 || _gatewayError.Length > 0)
            {
                MessageBox.Show(this, "本地网关尚未就绪，无法打开官方登录通道。\n" + (_gatewayError.Length > 0 ? _gatewayError : "请稍后再试。"), "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string url = "http://localhost:" + _gateway.Port + "/login";
            if (!_loginNoticeShown)
            {
                string msg = "即将打开官方登录通道：\n" + url + "\n\n" +
                    "· 这个来源（localhost）下的页面、Cookie、POST 与 CSRF Token 只转发给官方 github.com，不经过任何公共镜像；\n" +
                    "· 登录态只存在你浏览器里 localhost 来源的 Cookie 中，与只读加速入口（127.0.0.1）隔离；\n" +
                    "· 官方通道走直连，当前网络时好时坏：页面超时请刷新重试（工具会自动重试一次）；\n" +
                    "· 建议用密码 + TOTP 验证码登录；Passkey/WebAuthn 可能因来源不是 github.com 而不可用；\n" +
                    "· 登录后在这个通道里做 Star、Issue、通知、私有仓库浏览等；公开内容仍建议回只读加速入口。\n\n" +
                    "继续打开？";
                var r = MessageBox.Show(this, msg, "官方登录通道", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                if (r != DialogResult.OK) return;
                _loginNoticeShown = true;
            }
            Log.Info("打开官方登录通道（凭据只走 github.com）: " + url);
            OpenUrl(url);
        }

        private void GoAddress()
        {
            string input = (_txtAddress.Text ?? "").Trim();
            if (_gateway == null || _gateway.Port == 0 || _gatewayError.Length > 0)
            {
                MessageBox.Show(this, "本地加速通道未启动，无法打开加速入口。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string target;
            try { target = BuildGatewayUrl(input); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法解析这个地址：" + ex.Message, "地址无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            OpenUrl(target);
        }

        private string BuildGatewayUrl(string input)
        {
            string b = _gateway.BaseUrl;
            string s = (input ?? "").Trim().Trim('"');
            if (s.Length == 0) return b + "/";
            if (s.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return s;

            if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (Regex.IsMatch(s, @"^(www\.)?github\.com/", RegexOptions.IgnoreCase) || s.StartsWith("raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase))
                    s = "https://" + s;
                else if (s.StartsWith("/"))
                    return b + s;
                else if (Regex.IsMatch(s, @"^[A-Za-z0-9_.\-]+/[A-Za-z0-9_.\-]+(/.*)?$"))
                    return b + "/" + s;
                else
                    return b + "/search?q=" + Uri.EscapeDataString(s) + "&type=repositories";
            }

            Uri uri;
            if (!Uri.TryCreate(s, UriKind.Absolute, out uri)) throw new Exception("链接格式不正确");
            string host = uri.Host.ToLowerInvariant();
            if (host == "github.com" || host == "www.github.com" || host == "githubfast.com" || host == "www.githubfast.com")
                return b + uri.PathAndQuery;
            if (host == "raw.githubusercontent.com")
                return b + "/__raw" + uri.PathAndQuery;
            if (host == "codeload.github.com")
            {
                Match m = Regex.Match(uri.AbsolutePath, @"^/([^/]+)/([^/]+)/(zip|tar\.gz)/(.+)$");
                if (m.Success)
                {
                    string ext = m.Groups[3].Value == "zip" ? ".zip" : ".tar.gz";
                    return b + "/" + m.Groups[1].Value + "/" + m.Groups[2].Value + "/archive/" + m.Groups[4].Value + ext;
                }
                return b + "/" + uri.PathAndQuery.TrimStart('/');
            }
            if (host == "127.0.0.1" || host == "localhost") return s;
            return s; // external site: open as-is
        }

        private void OpenUrl(string url)
        {
            try
            {
                bool edge = _settings.PreferEdge && Browser.EdgePath() != null;
                Log.Info((edge ? "用 Edge 打开: " : "打开浏览器: ") + url);
                if (!Browser.Open(url, _settings.PreferEdge))
                {
                    throw new Exception("未找到可用的浏览器");
                }
            }
            catch (Exception ex)
            {
                Log.Error("打开浏览器失败: " + ex.Message);
                MessageBox.Show(this, "无法打开浏览器：" + ex.Message + "\n请手动访问：" + url, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenDownloadForm()
        {
            using (var f = new DownloadForm((_txtAddress.Text ?? "").Trim()))
            {
                f.ShowDialog(this);
            }
        }

        private static bool HasGit()
        {
            try
            {
                string path = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string dir in path.Split(';'))
                {
                    if (dir.Trim().Length == 0) continue;
                    try { if (File.Exists(Path.Combine(dir.Trim(), "git.exe"))) return true; } catch { }
                }
            }
            catch { }
            return false;
        }

        private void CopyCloneCommand()
        {
            string input = (_txtAddress.Text ?? "").Trim();
            string owner = null, repo = null;
            if (_gateway != null && input.StartsWith(_gateway.BaseUrl, StringComparison.OrdinalIgnoreCase))
                input = input.Substring(_gateway.BaseUrl.Length);
            Match m = Regex.Match(input, @"(?:github\.com[/:]|^/|^)([A-Za-z0-9_.\-]+)/([A-Za-z0-9_.\-]+?)(?:\.git)?(?:[/?#]|$)");
            if (m.Success) { owner = m.Groups[1].Value; repo = m.Groups[2].Value; }
            if (string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(repo))
            {
                MessageBox.Show(this, "请先在地址框粘贴一个 GitHub 仓库链接，例如：\nhttps://github.com/microsoft/vscode\n或直接写：microsoft/vscode", "需要仓库链接", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var mirror = MirrorManager.BestClone();
            if (mirror == null) mirror = Mirrors.Find("gh-proxy.com");
            string official = "https://github.com/" + owner + "/" + repo + ".git";
            string accel = mirror.AcceleratedUrl(official);
            string cmd = "git clone " + accel;
            try { Clipboard.SetText(cmd); } catch { }
            Log.Info("Git Clone 命令: " + cmd);
            bool hasGit = HasGit();
            string msg = "已复制到剪贴板：\n\n" + cmd + "\n\n" +
                "· 线路：" + mirror.Name + "\n" +
                "· 这是只读克隆。克隆完成后建议把 origin 改回官方地址：\n  git remote set-url origin " + official + "\n" +
                "· 镜像只适合公开仓库；push / 私有仓库请走官方直连或你自己的合规线路。\n" +
                (hasGit ? "" : "· 本机暂未检测到 git，安装 Git 后即可直接运行这条命令。\n");
            MessageBox.Show(this, msg, "Git Clone 加速", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void CopyAcceleratedLink()
        {
            string input = (_txtAddress.Text ?? "").Trim();
            string err;
            string original = Downloader.NormalizeOriginalUrl(input, out err);
            if (original == null)
            {
                string fallback = null;
                if (_gateway != null && _gateway.Port > 0) fallback = BuildGatewayUrl(input);
                if (!string.IsNullOrEmpty(fallback) && fallback.StartsWith(_gateway.BaseUrl, StringComparison.OrdinalIgnoreCase))
                {
                    try { Clipboard.SetText(fallback); } catch { }
                    MessageBox.Show(this, "这是页面链接，不是文件下载链接。\n已复制本地加速页面地址：\n" + fallback, "已复制", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show(this, "先粘贴一个可下载的 GitHub 链接（Release 资产 / Raw 文件 / 仓库 ZIP）。", "链接无效", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }
            var urls = Downloader.BuildCandidateUrls(original);
            if (urls.Count == 0)
            {
                MessageBox.Show(this, "当前没有可用线路，请先点“重新测速”。", "没有线路", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string best = urls[0];
            try { Clipboard.SetText(best); } catch { }
            Log.Info("复制加速链接: " + best);
            MessageBox.Show(this, "已复制加速链接：\n\n" + best + "\n\n线路：" + new Uri(best).Host + "\n可直接粘贴到浏览器、下载工具（IDM/aria2）或命令行。", "已复制", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ShowHelp()
        {
            using (var f = new Form())
            {
                f.Text = "使用说明 · GitHub 畅行助手";
                f.ClientSize = new Size(680, 470);
                f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedSingle;
                f.MaximizeBox = false;
                f.MinimizeBox = false;
                f.BackColor = Theme.Bg;
                f.ForeColor = Theme.Text;
                f.Font = Theme.Font(9.5f);
                f.AutoScaleMode = AutoScaleMode.None;
                f.ShowInTaskbar = false;
                try { f.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
                Native.UseDarkTitleBar(f);

                var tb = Theme.MakeTextBox(true);
                tb.Location = new Point(20, 16);
                tb.Size = new Size(640, 380);
                tb.Font = Theme.Font(9f);
                tb.BackColor = Theme.Panel;
                tb.Text = BuildHelpText();
                tb.SelectionStart = 0;
                tb.SelectionLength = 0;
                f.Controls.Add(tb);

                var btnWeb = Theme.MakeButton("打开网页版说明", false);
                btnWeb.Location = new Point(20, 412);
                btnWeb.Size = new Size(160, 36);
                btnWeb.Click += delegate
                {
                    if (_gateway != null && _gateway.Port > 0) OpenUrl(_gateway.BaseUrl + "/__about");
                };
                f.Controls.Add(btnWeb);

                var btnData = Theme.MakeButton("打开数据目录", false);
                btnData.Location = new Point(190, 412);
                btnData.Size = new Size(140, 36);
                btnData.Click += delegate { OpenFolder(Paths.DataDir); };
                f.Controls.Add(btnData);

                var btnOk = Theme.MakeButton("知道了", true);
                btnOk.Location = new Point(552, 412);
                btnOk.Size = new Size(108, 36);
                btnOk.Click += delegate { f.Close(); };
                f.Controls.Add(btnOk);
                f.AcceptButton = btnOk;
                f.CancelButton = btnOk;
                f.Shown += delegate
                {
                    UiScale.Apply(f);
                    f.BeginInvoke(new Action(delegate { UiScale.CenterForm(f); }));
                };
                f.ShowDialog(this);
            }
        }

        private string BuildHelpText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("【怎么用】");
            sb.AppendLine("1. 启动后，本工具在 127.0.0.1 上运行一个只读加速网关，并自动用 Edge 打开 GitHub（可在主界面取消“优先用 Edge 打开”，改用系统默认浏览器；本机默认是夸克）。");
            sb.AppendLine("2. 在浏览器里正常点链接、看仓库、看 Issue / Release；链接会自动留在本地加速入口内。");
            sb.AppendLine("3. 想打开别的仓库：把 GitHub 链接粘到主窗口地址框，点“加速打开”（回车也行）。");
            sb.AppendLine("4. 下载 Release / ZIP / Raw：用“加速下载文件…”，支持多线程 + 多线路自动切换；也可以粘贴链接后点“复制加速链接”。");
            sb.AppendLine("5. “线路体检”会实测每一条公共镜像，自动选当前最快的下载 / Raw / Clone / API 线路；线路失效时点“重新测速”。");
            sb.AppendLine("6. 关闭主窗口会最小化到托盘，加速通道继续工作；退出请右键托盘图标 →“退出”。");
            sb.AppendLine();
            sb.AppendLine("【登录 GitHub（官方通道）】");
            sb.AppendLine("· 只读加速入口（127.0.0.1）不允许登录/写入，避免账号密码经过第三方镜像。");
            sb.AppendLine("· 点“登录 GitHub（官方）”：打开 http://localhost:" + (_gateway != null ? _gateway.Port : AppInfo.DefaultPort) + "/login。");
            sb.AppendLine("· localhost 这个来源下的请求只转发给官方 github.com / api.github.com：HTML、POST、Cookie、CSRF Token 都不经过公共镜像。");
            sb.AppendLine("· 登录态保存在浏览器里 localhost 来源的 Cookie 中，与 127.0.0.1 只读入口天然隔离。");
            sb.AppendLine("· 官方通道完全走直连，当前网络时好时坏，超时就刷新重试（工具会自动重试一次）；建议密码 + TOTP，Passkey 可能因来源不同不可用。");
            sb.AppendLine("· 登录后：Star/Fork、Issue/PR 评论、通知、设置、私有仓库页面浏览可用；私有仓库大文件/ZIP 归档、git push 仍可能受限。");
            sb.AppendLine("· 公开内容仍推荐回只读加速入口（更快）；两个入口的登录状态互不共享。");
            sb.AppendLine();
            sb.AppendLine("【界面上的状态】");
            sb.AppendLine("· 网页镜像：GitHubFast（公开的 GitHub 网页镜像，只允许命令行客户端访问，所以由本工具转一手）。");
            sb.AppendLine("· 文件线路：公共 GitHub 文件代理（gh-proxy 系等），用于 Release / ZIP / Raw 加速和下载跳转。");
            sb.AppendLine("· 搜索：网页镜像的 /search 被 GitHub 限流，本工具改用 GitHub API（搜索公开仓库与用户，未登录约 10 次/分钟）。");
            sb.AppendLine();
            sb.AppendLine("【安全边界】");
            sb.AppendLine("· 只读入口（127.0.0.1）：登录、注册、设置、通知、Star、Fork、评论、Push 等写操作都被拦截；不要在只读入口输入账号、密码、Token。");
            sb.AppendLine("· 登录只在 localhost 官方通道进行，凭据只到 GitHub 官方；官方通道同样受直连质量影响。");
            sb.AppendLine("· 公共镜像与代理能看到、理论上也能篡改传输内容；下载可执行文件请核对官方 SHA256 或签名。");
            sb.AppendLine("· 本工具不是 VPN，不能访问私有仓库、不能访问 GitHub 之外的站点，也不绕过任何网络管制。");
            sb.AppendLine("· 镜像站可能限流或临时失效（页面提示 429 时等几分钟再试；搜索限流等 1 分钟）。");
            sb.AppendLine();
            sb.AppendLine("【Git Clone】");
            sb.AppendLine("· 粘贴仓库链接后点“复制 Git Clone 命令”，会自动带上当前最快的 clone 线路。");
            sb.AppendLine("· 克隆后建议执行 git remote set-url origin https://github.com/owner/repo.git，把远端改回官方；镜像只能只读克隆。");
            sb.AppendLine();
            sb.AppendLine("【文件位置】");
            sb.AppendLine("· 数据目录：" + Paths.DataDir);
            sb.AppendLine("· 下载目录：" + Paths.DownloadsDir);
            sb.AppendLine("· 日志文件：" + Paths.LogFile);
            sb.AppendLine("· 设置文件：" + Paths.SettingsFile + "（端口、自动打开、上次最优线路）");
            sb.AppendLine("· 命令行：GitHubSmooth.exe --server（无窗口运行网关）；--download <url> [--out <路径>]（命令行下载）；--no-open 不自动开浏览器；--probe 只做线路体检。");
            return sb.ToString();
        }

        private void ShowLogDialog()
        {
            using (var f = new Form())
            {
                f.Text = "运行日志";
                f.ClientSize = new Size(660, 400);
                f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedSingle;
                f.MaximizeBox = false;
                f.MinimizeBox = false;
                f.BackColor = Theme.Bg;
                f.ForeColor = Theme.Text;
                f.Font = Theme.Font(9.5f);
                f.AutoScaleMode = AutoScaleMode.None;
                f.ShowInTaskbar = false;
                try { f.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
                Native.UseDarkTitleBar(f);

                var tb = Theme.MakeTextBox(true);
                tb.Location = new Point(18, 16);
                tb.Size = new Size(624, 316);
                tb.Font = new Font("Consolas", 8.5f);
                tb.BackColor = Theme.Panel;
                tb.Text = _logBuffer.ToString();
                tb.SelectionStart = tb.TextLength;
                tb.ScrollToCaret();
                f.Controls.Add(tb);

                var btnData = Theme.MakeButton("打开日志文件", false);
                btnData.Location = new Point(18, 348);
                btnData.Size = new Size(140, 36);
                btnData.Click += delegate { OpenFolder(Paths.LogDir); };
                f.Controls.Add(btnData);

                var btnOk = Theme.MakeButton("关闭", true);
                btnOk.Location = new Point(534, 348);
                btnOk.Size = new Size(108, 36);
                btnOk.Click += delegate { f.Close(); };
                f.Controls.Add(btnOk);
                f.AcceptButton = btnOk;
                f.CancelButton = btnOk;
                f.Shown += delegate
                {
                    UiScale.Apply(f);
                    f.BeginInvoke(new Action(delegate { UiScale.CenterForm(f); }));
                };
                f.ShowDialog(this);
            }
        }

        private void OpenFolder(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
                else MessageBox.Show(this, "目录不存在：" + dir, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法打开目录：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        // ------------------------------------------------------------------ tray & closing
        private void RestoreFromTray()
        {
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        private void ExitApplication()
        {
            _reallyExit = true;
            Close();
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (!_reallyExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                ShowInTaskbar = false;
                if (!_balloonShown)
                {
                    _balloonShown = true;
                    try { _tray.ShowBalloonTip(2500, "GitHub 畅行助手", "加速通道仍在后台运行。双击托盘图标可重新打开窗口，右键可退出。", ToolTipIcon.Info); } catch { }
                }
                return;
            }
            MirrorManager.SavePreferences(_settings);
            try { _settings.Save(); } catch { }
            Log.OnLog -= LogHandler;
            MirrorManager.OnMirrorUpdated -= MirrorUpdated;
            MirrorManager.OnProbeFinished -= ProbeFinished;
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); } } catch { }
            try { if (_gateway != null) _gateway.Stop(); } catch { }
        }

        private void OnClosed(object sender, FormClosedEventArgs e)
        {
            try { Application.Exit(); } catch { }
        }

        // ------------------------------------------------------------------ log
        private void LogHandler(string line)
        {
            try
            {
                lock (_logBuffer)
                {
                    _logBuffer.AppendLine(line);
                    if (_logBuffer.Length > 30000) _logBuffer.Remove(0, _logBuffer.Length - 22000);
                }
            }
            catch { }
        }
    }
}
