using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GitHubSmooth
{
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(13, 17, 23);
        public static readonly Color Panel = Color.FromArgb(22, 27, 34);
        public static readonly Color Panel2 = Color.FromArgb(33, 38, 45);
        public static readonly Color Border = Color.FromArgb(48, 54, 61);
        public static readonly Color Text = Color.FromArgb(230, 237, 243);
        public static readonly Color Muted = Color.FromArgb(139, 148, 158);
        public static readonly Color Accent = Color.FromArgb(47, 129, 247);
        public static readonly Color AccentDark = Color.FromArgb(31, 111, 235);
        public static readonly Color Green = Color.FromArgb(63, 185, 80);
        public static readonly Color GreenBg = Color.FromArgb(35, 134, 54);
        public static readonly Color Red = Color.FromArgb(248, 81, 73);
        public static readonly Color Yellow = Color.FromArgb(210, 153, 34);

        public static Font Font(float size, bool bold)
        {
            return new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
        }

        public static Font Font(float size)
        {
            return Font(size, false);
        }

        public static Label MakeLabel(string text, float size, Color color, bool bold)
        {
            var l = new Label();
            l.Text = text;
            l.Font = Font(size, bold);
            l.ForeColor = color;
            l.BackColor = Color.Transparent;
            l.AutoSize = true;
            l.UseMnemonic = false;
            return l;
        }

        public static Button MakeButton(string text, bool primary)
        {
            var b = new Button();
            b.Text = text;
            b.Font = Font(9.5f, primary);
            b.ForeColor = Text;
            b.BackColor = primary ? Accent : Panel2;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = primary ? 0 : 1;
            b.FlatAppearance.BorderColor = Border;
            b.FlatAppearance.MouseOverBackColor = primary ? AccentDark : Color.FromArgb(48, 54, 61);
            b.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(28, 100, 210) : Color.FromArgb(60, 68, 78);
            b.UseVisualStyleBackColor = false;
            b.Cursor = Cursors.Hand;
            b.TabStop = true;
            return b;
        }

        public static TextBox MakeTextBox(bool multiline)
        {
            var t = new TextBox();
            t.BackColor = Panel;
            t.ForeColor = Text;
            t.BorderStyle = BorderStyle.FixedSingle;
            t.Font = Font(9.5f);
            t.Multiline = multiline;
            if (multiline)
            {
                t.ScrollBars = ScrollBars.Vertical;
                t.ReadOnly = true;
            }
            return t;
        }

        public static void StyleGrid(DataGridView g)
        {
            g.BackgroundColor = Bg;
            g.BorderStyle = BorderStyle.None;
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersDefaultCellStyle.BackColor = Panel2;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            g.ColumnHeadersDefaultCellStyle.Font = Font(8.5f, true);
            g.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Panel2;
            g.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            g.ColumnHeadersHeight = 30;
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.DefaultCellStyle.BackColor = Bg;
            g.DefaultCellStyle.ForeColor = Text;
            g.DefaultCellStyle.Font = Font(8.5f);
            g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(28, 43, 68);
            g.DefaultCellStyle.SelectionForeColor = Text;
            g.DefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
            g.RowTemplate.Height = 27;
            g.RowHeadersVisible = false;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.AllowUserToResizeColumns = false;
            g.AllowUserToOrderColumns = false;
            g.ReadOnly = true;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.MultiSelect = false;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.GridColor = Bg;
            g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            g.AdvancedCellBorderStyle.Bottom = DataGridViewAdvancedCellBorderStyle.Single;
            g.AdvancedCellBorderStyle.Top = DataGridViewAdvancedCellBorderStyle.None;
            g.AdvancedCellBorderStyle.Left = DataGridViewAdvancedCellBorderStyle.None;
            g.AdvancedCellBorderStyle.Right = DataGridViewAdvancedCellBorderStyle.None;
        }
    }

    /// <summary>
    /// Manual high-DPI layout scaling. Forms are designed at 96 DPI with AutoScaleMode.None;
    /// this multiplies positions/sizes by the system DPI factor while point-based fonts scale themselves.
    /// </summary>
    public static class UiScale
    {
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        public static float ForForm(Form f)
        {
            uint dpi = 0;
            float gdpi = 0;
            try { dpi = GetDpiForWindow(f.Handle); } catch { }
            try { using (var g = f.CreateGraphics()) gdpi = g.DpiX; } catch { }
            if (dpi >= 96 && dpi <= 480) return dpi / 96f;
            if (gdpi >= 96 && gdpi <= 480) return gdpi / 96f;
            return 1f;
        }

        public static void Apply(Form form)
        {
            float k = ForForm(form);
            if (k <= 1.001f) return;
            form.SuspendLayout();
            try
            {
                ScaleChildren(form, k);
                form.ClientSize = new Size((int)Math.Round(form.ClientSize.Width * k), (int)Math.Round(form.ClientSize.Height * k));
            }
            catch { }
            finally
            {
                form.ResumeLayout();
            }
        }

        /// <summary>Center a form on its owner or on the working area (call after DPI scaling settles).</summary>
        public static void CenterForm(Form f)
        {
            try
            {
                Rectangle area = Screen.FromControl(f).WorkingArea;
                int x, y;
                if (f.Owner != null && f.Owner.Visible)
                {
                    Rectangle or = f.Owner.Bounds;
                    x = or.X + (or.Width - f.Width) / 2;
                    y = or.Y + (or.Height - f.Height) / 2;
                    x = Math.Max(area.X, Math.Min(x, area.Right - f.Width));
                    y = Math.Max(area.Y, Math.Min(y, area.Bottom - f.Height));
                }
                else
                {
                    x = area.X + Math.Max(0, (area.Width - f.Width) / 2);
                    y = area.Y + Math.Max(0, (area.Height - f.Height) / 2);
                }
                f.Location = new Point(x, y);
            }
            catch { }
        }

        private static void ScaleChildren(Control parent, float k)
        {
            foreach (Control c in parent.Controls)
            {
                c.Location = new Point((int)Math.Round(c.Location.X * k), (int)Math.Round(c.Location.Y * k));
                c.Size = new Size((int)Math.Round(c.Width * k), (int)Math.Round(c.Height * k));
                var lbl = c as Label;
                if (lbl != null && lbl.MaximumSize.Width > 0)
                {
                    lbl.MaximumSize = new Size((int)Math.Round(lbl.MaximumSize.Width * k), (int)Math.Round(lbl.MaximumSize.Height * k));
                }
                var grid = c as DataGridView;
                if (grid != null)
                {
                    grid.ColumnHeadersHeight = (int)Math.Round(grid.ColumnHeadersHeight * k);
                    grid.RowTemplate.Height = (int)Math.Round(grid.RowTemplate.Height * k);
                    grid.ColumnHeadersDefaultCellStyle.Padding = new Padding((int)Math.Round(6 * k), 0, 0, 0);
                    grid.DefaultCellStyle.Padding = new Padding((int)Math.Round(6 * k), 0, (int)Math.Round(6 * k), 0);
                }
                ScaleChildren(c, k);
            }
        }
    }

    public static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [DllImport("kernel32.dll")]
        private static extern bool AllocConsole();

        private const int EM_SETCUEBANNER = 0x1501;

        public static void SetCue(TextBox tb, string text)
        {
            try { SendMessage(tb.Handle, EM_SETCUEBANNER, new IntPtr(1), text); } catch { }
        }

        public static void UseDarkTitleBar(Form f)
        {
            try
            {
                int on = 1;
                int hr = DwmSetWindowAttribute(f.Handle, 20, ref on, 4);
                if (hr != 0) DwmSetWindowAttribute(f.Handle, 19, ref on, 4);
            }
            catch { }
        }

        public static void AttachParentConsole()
        {
            try
            {
                if (AttachConsole(-1))
                {
                    Console.SetOut(new System.IO.StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
                    Console.SetError(new System.IO.StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
                }
            }
            catch { }
        }
    }
}
