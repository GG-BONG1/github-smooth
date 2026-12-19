using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GitHubSmooth
{
    public class ProgressBarEx : Control
    {
        private double _value;
        public Color BarColor = Theme.Accent;

        public ProgressBarEx()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel2;
            Height = 12;
        }

        public double Value
        {
            get { return _value; }
            set
            {
                double v = value;
                if (v < 0) v = 0;
                if (v > 1) v = 1;
                if (Math.Abs(v - _value) > 0.0005 || (v >= 1 && _value < 1))
                {
                    _value = v;
                    Invalidate();
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = RoundedRect(r, Height / 2))
            using (var bg = new SolidBrush(Theme.Panel2))
            {
                g.FillPath(bg, path);
            }
            if (_value > 0)
            {
                int w = (int)Math.Round((Width - 1) * _value);
                if (w < 2) w = 2;
                Rectangle r2 = new Rectangle(0, 0, w, Height - 1);
                using (var path2 = RoundedRect(r2, Height / 2))
                using (var brush = new SolidBrush(BarColor))
                {
                    g.FillPath(brush, path2);
                }
            }
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            if (d > bounds.Width) d = bounds.Width;
            if (d > bounds.Height) d = bounds.Height;
            var path = new GraphicsPath();
            if (d <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public class DownloadForm : Form
    {
        private TextBox txtUrl;
        private TextBox txtDir;
        private Button btnBrowse;
        private Button btnStart;
        private Button btnCancel;
        private Button btnFolder;
        private Button btnClose;
        private ProgressBarEx bar;
        private Label lblFile;
        private Label lblStatus;
        private Label lblMeta;
        private TextBox txtLog;
        private CancellationTokenSource _cts;
        private volatile bool _running;
        private string _finalPath = "";
        private string _suggested = "";

        public DownloadForm(string initialUrl)
        {
            Text = "加速下载文件";
            ClientSize = new Size(680, 466);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Font(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var lbl1 = Theme.MakeLabel("下载链接（Release 资产 / Raw 文件 / 仓库 ZIP）", 9f, Theme.Muted, false);
            lbl1.Location = new Point(24, 18);
            Controls.Add(lbl1);

            txtUrl = Theme.MakeTextBox(false);
            txtUrl.Location = new Point(24, 42);
            txtUrl.Size = new Size(632, 28);
            txtUrl.Text = initialUrl ?? "";
            txtUrl.TextChanged += delegate { UpdateSuggested(); };
            Controls.Add(txtUrl);

            var lbl2 = Theme.MakeLabel("保存目录", 9f, Theme.Muted, false);
            lbl2.Location = new Point(24, 82);
            Controls.Add(lbl2);

            txtDir = Theme.MakeTextBox(false);
            txtDir.Location = new Point(24, 106);
            txtDir.Size = new Size(524, 28);
            try { Directory.CreateDirectory(Paths.DownloadsDir); } catch { }
            txtDir.Text = Paths.DownloadsDir;
            Controls.Add(txtDir);

            btnBrowse = Theme.MakeButton("浏览…", false);
            btnBrowse.Location = new Point(558, 104);
            btnBrowse.Size = new Size(98, 32);
            btnBrowse.Click += delegate
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "选择保存目录";
                    dlg.SelectedPath = Directory.Exists(txtDir.Text) ? txtDir.Text : Paths.DownloadsDir;
                    if (dlg.ShowDialog(this) == DialogResult.OK) txtDir.Text = dlg.SelectedPath;
                }
            };
            Controls.Add(btnBrowse);

            lblFile = Theme.MakeLabel("文件名：粘贴链接后自动识别", 8.5f, Theme.Muted, false);
            lblFile.Location = new Point(24, 146);
            Controls.Add(lblFile);

            bar = new ProgressBarEx();
            bar.Location = new Point(24, 178);
            bar.Size = new Size(632, 14);
            Controls.Add(bar);

            lblStatus = Theme.MakeLabel("准备就绪", 10f, Theme.Text, true);
            lblStatus.Location = new Point(24, 202);
            Controls.Add(lblStatus);

            lblMeta = Theme.MakeLabel("", 8.5f, Theme.Muted, false);
            lblMeta.Location = new Point(24, 228);
            lblMeta.MaximumSize = new Size(632, 40);
            Controls.Add(lblMeta);

            btnStart = Theme.MakeButton("开始下载", true);
            btnStart.Location = new Point(24, 266);
            btnStart.Size = new Size(132, 38);
            btnStart.Click += delegate { StartDownload(); };
            Controls.Add(btnStart);

            btnCancel = Theme.MakeButton("取消", false);
            btnCancel.Location = new Point(166, 266);
            btnCancel.Size = new Size(88, 38);
            btnCancel.Enabled = false;
            btnCancel.Click += delegate { CancelDownload(); };
            Controls.Add(btnCancel);

            btnFolder = Theme.MakeButton("打开所在文件夹", false);
            btnFolder.Location = new Point(264, 266);
            btnFolder.Size = new Size(150, 38);
            btnFolder.Enabled = false;
            btnFolder.Click += delegate { OpenFolder(); };
            Controls.Add(btnFolder);

            btnClose = Theme.MakeButton("关闭", false);
            btnClose.Location = new Point(568, 266);
            btnClose.Size = new Size(88, 38);
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);

            var lblLog = Theme.MakeLabel("下载日志", 8.5f, Theme.Muted, false);
            lblLog.Location = new Point(24, 320);
            Controls.Add(lblLog);

            txtLog = Theme.MakeTextBox(true);
            txtLog.Location = new Point(24, 342);
            txtLog.Size = new Size(632, 104);
            txtLog.Font = new Font("Consolas", 8.5f);
            txtLog.BackColor = Theme.Panel;
            Controls.Add(txtLog);

            UpdateSuggested();
            Log.OnLog += LogHandler;
            FormClosed += delegate { Log.OnLog -= LogHandler; };
            FormClosing += delegate
            {
                if (_running)
                {
                    try { if (_cts != null) _cts.Cancel(); } catch { }
                }
            };
            Native.UseDarkTitleBar(this);
            Load += delegate
            {
                Native.SetCue(txtUrl, "https://github.com/owner/repo/releases/download/v1.0/file.zip");
            };
            Shown += delegate
            {
                UiScale.Apply(this);
                BeginInvoke(new Action(delegate { UiScale.CenterForm(this); }));
            };
            txtUrl.Focus();
            txtUrl.SelectionStart = txtUrl.Text.Length;
        }

        private void LogHandler(string line)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                if (InvokeRequired) { BeginInvoke(new Action<string>(AppendLog), line); return; }
                AppendLog(line);
            }
            catch { }
        }

        private void AppendLog(string line)
        {
            try
            {
                txtLog.AppendText(line + Environment.NewLine);
                if (txtLog.TextLength > 20000) txtLog.Text = txtLog.Text.Substring(txtLog.TextLength - 16000);
            }
            catch { }
        }

        private void UpdateSuggested()
        {
            string err;
            string url = Downloader.NormalizeOriginalUrl(txtUrl.Text, out err);
            if (!string.IsNullOrEmpty(url))
            {
                _suggested = Downloader.SuggestFileName(url, "");
                lblFile.Text = "文件名：" + _suggested + "（如镜像返回 Content-Disposition，会以镜像文件名为准）";
                lblFile.ForeColor = Theme.Text;
            }
            else
            {
                _suggested = "download.bin";
                lblFile.Text = "文件名：粘贴链接后自动识别";
                lblFile.ForeColor = Theme.Muted;
            }
        }

        private void StartDownload()
        {
            if (_running) return;
            string err;
            string original = Downloader.NormalizeOriginalUrl(txtUrl.Text, out err);
            if (original == null)
            {
                MessageBox.Show(this, err, "链接无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string dir = txtDir.Text.Trim();
            if (dir.Length == 0) dir = Paths.DownloadsDir;
            try { Directory.CreateDirectory(dir); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存目录不可用：" + ex.Message, "无法下载", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!Directory.Exists(dir))
            {
                MessageBox.Show(this, "保存目录不存在：" + dir, "无法下载", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // If mirror decides the final name differently, engine handles File.Move; we pass a dir + suggested name.
            string outPath = Path.Combine(dir, string.IsNullOrEmpty(_suggested) ? "download.bin" : _suggested);
            _cts = new CancellationTokenSource();
            _running = true;
            _finalPath = "";
            btnStart.Enabled = false;
            btnCancel.Enabled = true;
            btnFolder.Enabled = false;
            bar.BarColor = Theme.Accent;
            bar.Value = 0;
            lblStatus.ForeColor = Theme.Text;
            lblStatus.Text = "正在连接线路…";
            lblMeta.Text = "";
            AppendLog("[开始] " + original);
            var token = _cts.Token;
            Task.Factory.StartNew(delegate
            {
                try
                {
                    string p = Downloader.Download(original, outPath, OnProgress, token);
                    BeginInvoke(new Action<string>(OnDone), p);
                }
                catch (OperationCanceledException)
                {
                    try { BeginInvoke(new Action(OnCancelled)); } catch { }
                }
                catch (Exception ex)
                {
                    try { BeginInvoke(new Action<Exception>(OnError), ex); } catch { }
                }
            }, TaskCreationOptions.LongRunning);
        }

        private void OnProgress(DownloadProgress p)
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) { BeginInvoke(new Action<DownloadProgress>(OnProgress), p); return; }
                if (p.Total > 0)
                {
                    double v = (double)p.Done / p.Total;
                    bar.Value = v;
                    string eta = "";
                    if (p.SpeedBps > 1024 && p.Done < p.Total)
                    {
                        double sec = (p.Total - p.Done) / p.SpeedBps;
                        eta = " · 剩余约 " + FormatEta(sec);
                    }
                    lblMeta.Text = string.Format("已下载 {0} / {1} · {2}{3}", Util.FormatBytes(p.Done), Util.FormatBytes(p.Total),
                        p.SpeedBps > 0 ? Util.FormatSpeed(p.SpeedBps) : "—", eta);
                }
                else
                {
                    lblMeta.Text = string.Format("已下载 {0} · {1}", Util.FormatBytes(p.Done), p.SpeedBps > 0 ? Util.FormatSpeed(p.SpeedBps) : "—");
                    // indeterminate-ish animation is unnecessary; keep bar at a gentle pulse
                    bar.Value = (DateTime.Now.Millisecond / 1000.0) * 0.6 + 0.2;
                }
                if (p.ChunksTotal > 1) lblStatus.Text = string.Format("下载中 · 多线程 {0} 段", p.ChunksTotal);
                else lblStatus.Text = "下载中…";
            }
            catch { }
        }

        private static string FormatEta(double sec)
        {
            if (sec < 60) return ((int)Math.Ceiling(sec)) + " 秒";
            if (sec < 3600) return ((int)(sec / 60)) + " 分 " + ((int)(sec % 60)) + " 秒";
            return ((int)(sec / 3600)) + " 小时 " + ((int)((sec % 3600) / 60)) + " 分";
        }

        private void OnDone(string path)
        {
            _running = false;
            _finalPath = path;
            bar.BarColor = Theme.Green;
            bar.Value = 1;
            lblStatus.ForeColor = Theme.Green;
            lblStatus.Text = "✓ 下载完成";
            try { lblMeta.Text = "已保存到 " + path + "（" + Util.FormatBytes(new FileInfo(path).Length) + "）"; } catch { lblMeta.Text = "已保存到 " + path; }
            btnStart.Enabled = true;
            btnStart.Text = "再次下载";
            btnCancel.Enabled = false;
            btnFolder.Enabled = true;
            AppendLog("[完成] " + path);
        }

        private void OnCancelled()
        {
            _running = false;
            lblStatus.ForeColor = Theme.Muted;
            lblStatus.Text = "已取消";
            lblMeta.Text = "未完成的临时文件已清理";
            btnStart.Enabled = true;
            btnCancel.Enabled = false;
            AppendLog("[取消] 下载已取消");
        }

        private void OnError(Exception ex)
        {
            _running = false;
            lblStatus.ForeColor = Theme.Red;
            lblStatus.Text = "下载失败";
            lblMeta.Text = ex.Message;
            btnStart.Enabled = true;
            btnCancel.Enabled = false;
            AppendLog("[失败] " + ex.Message);
            MessageBox.Show(this, "下载失败：\n" + ex.Message + "\n\n可以点击“开始下载”重试；主窗口的“重新测速”会更新可用线路。", "下载失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void CancelDownload()
        {
            if (!_running) return;
            lblStatus.Text = "正在取消…";
            btnCancel.Enabled = false;
            try { if (_cts != null) _cts.Cancel(); } catch { }
        }

        private void OpenFolder()
        {
            try
            {
                if (!string.IsNullOrEmpty(_finalPath) && File.Exists(_finalPath))
                {
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + _finalPath + "\"");
                }
                else
                {
                    string dir = txtDir.Text.Trim();
                    if (Directory.Exists(dir)) System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法打开文件夹：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }
}
