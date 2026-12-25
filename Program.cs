using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using QuotaRadar;

namespace QuotaRadar
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool minimized = false;
            if (args != null)
            {
                foreach (string arg in args)
                {
                    if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase)) minimized = true;
                }
            }
            bool created;
            using (Mutex mutex = new Mutex(true, "QuotaRadar.SingleInstance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("额度雷达已经在运行，请在系统托盘中查看。", "额度雷达", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try
                {
                    Application.Run(new TrayApp(minimized));
                }
                catch (Exception ex)
                {
                    MessageBox.Show("额度雷达启动失败：\n" + ex.Message, "额度雷达", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }

    internal sealed class TrayApp : ApplicationContext
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "QuotaRadar";

        private readonly QuotaCore core;
        private readonly MainForm form;
        private readonly NotifyIcon tray;
        private readonly System.Windows.Forms.Timer refreshTimer;
        private readonly System.Windows.Forms.Timer notificationTimer;
        private readonly Queue<AlertItem> pendingNotifications = new Queue<AlertItem>();
        private readonly ToolStripMenuItem autoStartItem;
        private bool exiting;
        private bool refreshing;
        private bool hiddenNoticeShown;

        public TrayApp(bool minimized)
        {
            core = new QuotaCore();
            form = new MainForm(RefreshNow);
            form.AllowClose = false;
            form.FormClosing += OnFormClosing;
            form.KeyPreview = true;
            form.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.F5)
                {
                    e.Handled = true;
                    RefreshNow();
                }
            };

            Icon icon = null;
            try { icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            if (icon == null) icon = SystemIcons.Application;

            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem openItem = new ToolStripMenuItem("打开额度雷达");
            openItem.Click += delegate { ShowForm(); };
            ToolStripMenuItem refreshItem = new ToolStripMenuItem("立即刷新");
            refreshItem.Click += delegate { RefreshNow(); };
            autoStartItem = new ToolStripMenuItem("开机自启");
            autoStartItem.Click += delegate
            {
                bool enabled = IsAutoStartEnabled();
                try
                {
                    SetAutoStart(!enabled);
                    autoStartItem.Checked = !enabled;
                }
                catch (Exception ex)
                {
                    MessageBox.Show("设置开机自启失败：" + ex.Message, "额度雷达", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { ExitApp(); };
            menu.Items.Add(openItem);
            menu.Items.Add(refreshItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(autoStartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);
            menu.Opening += delegate { autoStartItem.Checked = IsAutoStartEnabled(); };

            tray = new NotifyIcon();
            tray.Icon = icon;
            tray.Text = "额度雷达";
            tray.Visible = true;
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowForm(); };
            tray.BalloonTipClicked += delegate { ShowForm(); };

            refreshTimer = new System.Windows.Forms.Timer();
            refreshTimer.Interval = 60000;
            refreshTimer.Tick += delegate { RefreshNow(); };
            refreshTimer.Start();

            notificationTimer = new System.Windows.Forms.Timer();
            notificationTimer.Interval = 3500;
            notificationTimer.Tick += delegate
            {
                if (pendingNotifications.Count == 0)
                {
                    notificationTimer.Stop();
                    return;
                }
                AlertItem alert = pendingNotifications.Dequeue();
                try
                {
                    ToolTipIcon tipIcon = alert.Priority == "high" ? ToolTipIcon.Warning : ToolTipIcon.Info;
                    tray.ShowBalloonTip(7000, alert.Title, alert.Body, tipIcon);
                }
                catch
                {
                }
                if (pendingNotifications.Count == 0) notificationTimer.Stop();
            };

            if (!minimized) form.Show();
            RefreshNow();
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (exiting || form.AllowClose || e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing)
            {
                return;
            }
            e.Cancel = true;
            form.Hide();
            if (!hiddenNoticeShown)
            {
                hiddenNoticeShown = true;
                try { tray.ShowBalloonTip(5000, "额度雷达仍在后台运行", "双击托盘图标可以再次打开。", ToolTipIcon.Info); } catch { }
            }
        }

        private void ShowForm()
        {
            if (!form.Visible) form.Show();
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            form.Activate();
            form.BringToFront();
            RefreshNow();
        }

        private void RefreshNow()
        {
            if (exiting || refreshing) return;
            refreshing = true;
            form.SetRefreshing(true);
            Task.Run(() =>
            {
                try { return core.Refresh(); }
                catch (Exception ex)
                {
                    core.Log("refresh exception: " + ex);
                    throw;
                }
            }).ContinueWith(delegate(Task<RefreshResult> task)
            {
                if (exiting) return;
                refreshing = false;
                form.SetRefreshing(false);
                if (task.IsFaulted)
                {
                    Exception error = task.Exception == null ? null : task.Exception.GetBaseException();
                    form.SetError("刷新失败：" + (error == null ? "未知错误" : error.Message));
                    return;
                }
                RefreshResult result = task.Result;
                form.UpdateSnapshot(result.Snapshot);
                UpdateTrayText(result.Snapshot);
                if (result.NewAlerts != null && result.NewAlerts.Count > 0)
                {
                    foreach (AlertItem alert in result.NewAlerts) pendingNotifications.Enqueue(alert);
                    if (!notificationTimer.Enabled) notificationTimer.Start();
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void UpdateTrayText(AppSnapshot snapshot)
        {
            try
            {
                string text = "额度雷达";
                if (snapshot != null)
                {
                    if (snapshot.ChatGpt != null && snapshot.ChatGpt.Ok)
                    {
                        QuotaWindow weekly = snapshot.ChatGpt.Windows.FirstOrDefault(w => w.Key == "weekly");
                        if (weekly != null) text += " · 周 " + QuotaCore.FormatPercent(weekly.RemainingPercent);
                    }
                    if (snapshot.OpenCode != null && snapshot.OpenCode.Ok)
                    {
                        QuotaWindow rolling = snapshot.OpenCode.Windows.FirstOrDefault(w => w.WindowKind == "5h") ?? snapshot.OpenCode.Windows.FirstOrDefault();
                        if (rolling != null) text += " · OC " + QuotaCore.FormatPercent(rolling.RemainingPercent);
                    }
                    if (snapshot.Gemini != null && snapshot.Gemini.Ok)
                    {
                        QuotaWindow gemini = snapshot.Gemini.Windows.FirstOrDefault(w => w.WindowKind == "weekly") ?? snapshot.Gemini.Windows.FirstOrDefault();
                        if (gemini != null) text += " · Gemini " + QuotaCore.FormatPercent(gemini.RemainingPercent);
                    }
                }
                if (text.Length > 60) text = text.Substring(0, 60);
                tray.Text = text;
            }
            catch
            {
            }
        }

        private void ExitApp()
        {
            exiting = true;
            refreshTimer.Stop();
            notificationTimer.Stop();
            tray.Visible = false;
            form.AllowClose = true;
            form.Close();
            tray.Dispose();
            ExitThread();
        }

        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                {
                    return key != null && key.GetValue(RunValueName) != null;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void SetAutoStart(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
            {
                if (key == null) throw new InvalidOperationException("无法打开启动项注册表");
                if (enabled)
                {
                    key.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\" --minimized");
                }
                else
                {
                    key.DeleteValue(RunValueName, false);
                }
            }
        }
    }

    internal sealed class MainForm : Form
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private readonly DashboardPanel dashboard;
        private bool allowClose;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public MainForm(Action onRefresh)
        {
            Text = "额度雷达";
            BackColor = Color.FromArgb(16, 17, 22);
            ForeColor = Color.FromArgb(232, 234, 240);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            float dpi = 96f;
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX;
            }
            catch
            {
            }
            float scale = Math.Max(1f, dpi / 96f);
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            int width = Math.Min(area.Width - 40, (int)Math.Round(700 * scale));
            int height = Math.Min(area.Height - 40, (int)Math.Round(800 * scale));
            ClientSize = new Size(Math.Max(600, width), Math.Max(700, height));
            dashboard = new DashboardPanel(scale, onRefresh);
            dashboard.Dock = DockStyle.Fill;
            Controls.Add(dashboard);
        }

        public bool AllowClose
        {
            get { return allowClose; }
            set { allowClose = value; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int enabled = 1;
                int result = DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref enabled, sizeof(int));
                if (result != 0)
                {
                    int oldAttribute = 19;
                    DwmSetWindowAttribute(Handle, oldAttribute, ref enabled, sizeof(int));
                }
            }
            catch
            {
            }
        }

        public void UpdateSnapshot(AppSnapshot snapshot)
        {
            dashboard.SetSnapshot(snapshot);
        }

        public void SetRefreshing(bool refreshing)
        {
            dashboard.SetRefreshing(refreshing);
        }

        public void SetError(string error)
        {
            dashboard.SetError(error);
        }
    }

    internal sealed class HitTarget
    {
        public RectangleF Rect;
        public string Key;
    }

    internal sealed class DashboardPanel : ScrollableControl
    {
        private static readonly Color Bg = Color.FromArgb(16, 17, 22);
        private static readonly Color Card = Color.FromArgb(26, 28, 36);
        private static readonly Color Fg = Color.FromArgb(232, 234, 240);
        private static readonly Color Muted = Color.FromArgb(154, 160, 180);
        private static readonly Color Subtle = Color.FromArgb(106, 112, 132);
        private static readonly Color LineColor = Color.FromArgb(42, 45, 58);
        private static readonly Color Accent = Color.FromArgb(117, 170, 255);
        private static readonly Color Purple = Color.FromArgb(175, 145, 255);
        private static readonly Color Good = Color.FromArgb(76, 195, 104);
        private static readonly Color Warn = Color.FromArgb(224, 170, 60);
        private static readonly Color Bad = Color.FromArgb(248, 101, 94);

        private readonly float scale;
        private readonly Action onRefresh;
        private readonly Font titleFont;
        private readonly Font sectionFont;
        private readonly Font bodyFont;
        private readonly Font boldFont;
        private readonly Font smallFont;
        private readonly Font tinyFont;
        private readonly Font bigFont;
        private readonly Font pillFont;
        private readonly List<HitTarget> hits = new List<HitTarget>();
        private readonly StringFormat wrapFormat;
        private AppSnapshot snapshot;
        private bool refreshing;
        private string error;
        private string hoverKey;

        public DashboardPanel(float scale, Action onRefresh)
        {
            this.scale = scale;
            this.onRefresh = onRefresh;
            titleFont = MakeFont(17f, FontStyle.Bold);
            sectionFont = MakeFont(11.5f, FontStyle.Bold);
            bodyFont = MakeFont(9.5f, FontStyle.Regular);
            boldFont = MakeFont(9.5f, FontStyle.Bold);
            smallFont = MakeFont(8.5f, FontStyle.Regular);
            tinyFont = MakeFont(7.8f, FontStyle.Regular);
            bigFont = MakeFont(20f, FontStyle.Bold);
            pillFont = MakeFont(8f, FontStyle.Regular);
            wrapFormat = new StringFormat();
            wrapFormat.Alignment = StringAlignment.Near;
            wrapFormat.LineAlignment = StringAlignment.Near;
            wrapFormat.Trimming = StringTrimming.Word;
            BackColor = Bg;
            ForeColor = Fg;
            AutoScroll = true;
            TabStop = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        private static Font MakeFont(float size, FontStyle style)
        {
            try
            {
                Font font = new Font("Microsoft YaHei UI", size, style, GraphicsUnit.Point);
                if (string.Equals(font.Name, "Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase)) return font;
                font.Dispose();
            }
            catch
            {
            }
            return new Font("Segoe UI", size, style, GraphicsUnit.Point);
        }

        public void SetSnapshot(AppSnapshot value)
        {
            snapshot = value;
            error = null;
            Invalidate();
        }

        public void SetRefreshing(bool value)
        {
            refreshing = value;
            Invalidate();
        }

        public void SetError(string value)
        {
            error = value;
            Invalidate();
        }

        private int SI(float value)
        {
            return (int)Math.Round(value * scale);
        }

        private float S(float value)
        {
            return value * scale;
        }

        private static GraphicsPath Rounded(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float diameter = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
            if (diameter <= 0)
            {
                path.AddRectangle(rect);
                return path;
            }
            RectangleF arc = new RectangleF(rect.X, rect.Y, diameter, diameter);
            path.AddArc(arc, 180, 90);
            arc.X = rect.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = rect.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = rect.X;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void FillRounded(Graphics g, RectangleF rect, float radius, Color color)
        {
            using (GraphicsPath path = Rounded(rect, radius))
            using (SolidBrush brush = new SolidBrush(color))
            {
                g.FillPath(brush, path);
            }
        }

        private void StrokeRounded(Graphics g, RectangleF rect, float radius, Color color, float width)
        {
            using (GraphicsPath path = Rounded(rect, radius))
            using (Pen pen = new Pen(color, width))
            {
                g.DrawPath(pen, path);
            }
        }

        private void AddHit(RectangleF rect, string key)
        {
            hits.Add(new HitTarget { Rect = rect, Key = key });
        }

        private float DrawText(Graphics g, string text, Font font, Color color, float x, float y, float width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            SizeF size = g.MeasureString(text, font, (int)Math.Ceiling(width), wrapFormat);
            using (SolidBrush brush = new SolidBrush(color))
            {
                g.DrawString(text, font, brush, new RectangleF(x, y, width, size.Height + S(2)), wrapFormat);
            }
            return size.Height;
        }

        private float DrawLine(Graphics g, string text, Font font, Color color, float x, float y, float width, StringAlignment alignment)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat format = new StringFormat())
            {
                format.Alignment = alignment;
                format.LineAlignment = StringAlignment.Near;
                format.Trimming = StringTrimming.EllipsisCharacter;
                SizeF size = g.MeasureString(text, font, (int)Math.Ceiling(width), format);
                g.DrawString(text, font, brush, new RectangleF(x, y, width, size.Height + S(2)), format);
                return size.Height;
            }
        }

        private float DrawPill(Graphics g, string text, Font font, Color foreground, Color background, float x, float y)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            SizeF size = g.MeasureString(text, font);
            float width = size.Width + S(14);
            float height = S(20);
            FillRounded(g, new RectangleF(x, y, width, height), S(10), background);
            using (SolidBrush brush = new SolidBrush(foreground))
            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                g.DrawString(text, font, brush, new RectangleF(x, y, width, height), format);
            }
            return width;
        }

        private float DrawSectionHeader(Graphics g, string title, float x, float y, float width, string pill, Color pillForeground, Color pillBackground)
        {
            using (SolidBrush brush = new SolidBrush(Fg))
            {
                g.DrawString(title, sectionFont, brush, x, y);
            }
            if (!string.IsNullOrEmpty(pill))
            {
                SizeF size = g.MeasureString(pill, pillFont);
                float pillWidth = size.Width + S(14);
                DrawPill(g, pill, pillFont, pillForeground, pillBackground, x + width - pillWidth, y - S(2));
            }
            return y + S(26);
        }

        private float DrawWindow(Graphics g, string title, QuotaWindow window, float x, float y, float width, string missingText)
        {
            if (window == null)
            {
                using (SolidBrush brush = new SolidBrush(Muted))
                {
                    g.DrawString(title, bodyFont, brush, x, y);
                }
                if (!string.IsNullOrEmpty(missingText))
                {
                    using (SolidBrush brush = new SolidBrush(Subtle))
                    using (StringFormat format = new StringFormat())
                    {
                        format.Alignment = StringAlignment.Far;
                        g.DrawString(missingText, smallFont, brush, new RectangleF(x, y + S(1), width, S(22)), format);
                    }
                }
                return y + S(28);
            }
            Color tone = window.RemainingPercent <= 10 ? Bad : window.RemainingPercent <= 30 ? Warn : Good;
            using (SolidBrush labelBrush = new SolidBrush(Muted))
            {
                g.DrawString(title, bodyFont, labelBrush, x, y + S(7));
            }
            string percentText = QuotaCore.FormatPercent(window.RemainingPercent);
            using (SolidBrush toneBrush = new SolidBrush(tone))
            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Far;
                g.DrawString(percentText, bigFont, toneBrush, new RectangleF(x, y - S(2), width, S(36)), format);
            }
            y += S(34);
            float barHeight = S(6);
            FillRounded(g, new RectangleF(x, y, width, barHeight), barHeight / 2f, LineColor);
            float filled = (float)(Math.Max(0, Math.Min(1, window.RemainingPercent / 100.0)) * width);
            if (filled > S(1)) FillRounded(g, new RectangleF(x, y, filled, barHeight), barHeight / 2f, tone);
            y += barHeight + S(6);
            string resetText = window.ResetAt.HasValue
                ? "重置时间：" + QuotaCore.FormatLocal(window.ResetAt) + "   倒计时 " + QuotaCore.FormatDistance(window.ResetAt)
                : "重置时间未知";
            using (SolidBrush brush = new SolidBrush(Muted))
            {
                g.DrawString(resetText, smallFont, brush, x, y);
            }
            y += g.MeasureString(resetText, smallFont).Height + S(2);
            if (window.HasUsedPercent)
            {
                using (SolidBrush brush = new SolidBrush(Subtle))
                {
                    g.DrawString("已用 " + QuotaCore.FormatPercent(window.UsedPercent), tinyFont, brush, x, y);
                }
                y += g.MeasureString("已用 100%", tinyFont).Height + S(2);
            }
            return y + S(8);
        }

        private float DrawLink(Graphics g, string text, float x, float y, string url, Font font)
        {
            SizeF size = g.MeasureString(text, font);
            bool hover = string.Equals(hoverKey, "link:" + url, StringComparison.Ordinal);
            using (SolidBrush brush = new SolidBrush(hover ? Color.FromArgb(190, 215, 255) : Accent))
            {
                g.DrawString(text, font, brush, x, y);
            }
            using (Pen pen = new Pen(hover ? Color.FromArgb(190, 215, 255) : Accent, 1f))
            {
                g.DrawLine(pen, x, y + size.Height - S(1.5f), x + size.Width, y + size.Height - S(1.5f));
            }
            AddHit(new RectangleF(x, y, size.Width, size.Height + S(2)), "link:" + url);
            return size.Height;
        }

        private static string GeminiLabel(QuotaWindow window)
        {
            if (window.WindowKind == "weekly") return "周额度";
            if (window.WindowKind == "5h") return "5 小时额度";
            return string.IsNullOrEmpty(window.Label) ? "Gemini 额度" : window.Label;
        }

        private static string ChatGptLabel(QuotaWindow window)
        {
            if (window.Key == "weekly") return "周额度";
            if (window.Key == "5h") return "5 小时额度";
            return string.IsNullOrEmpty(window.Label) ? "额度" : window.Label + "额度";
        }

        private static string StatusLabel(string status)
        {
            if (status == "confirmed") return "已确认";
            if (status == "announced") return "已宣布";
            if (status == "teased") return "有暗示";
            return "暂无信号";
        }

        private static Color StatusColor(string status)
        {
            if (status == "confirmed") return Good;
            if (status == "announced") return Warn;
            if (status == "teased") return Warn;
            return Muted;
        }

        private static Color StatusBackground(string status)
        {
            if (status == "confirmed") return Color.FromArgb(42, 76, 52);
            if (status == "announced" || status == "teased") return Color.FromArgb(66, 55, 28);
            return Color.FromArgb(37, 39, 48);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Bg);
            g.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);
            hits.Clear();

            int margin = SI(16);
            int width = ClientSize.Width - margin * 2 - SI(18);
            if (width < SI(240)) width = SI(240);
            float x = margin;
            float y = margin;
            float right = x + width;

            // header
            using (SolidBrush brush = new SolidBrush(Fg))
            {
                g.DrawString("额度雷达", titleFont, brush, x, y - SI(2));
            }
            RectangleF refreshRect = new RectangleF(right - SI(76), y + SI(2), SI(76), SI(28));
            bool hoverRefresh = string.Equals(hoverKey, "refresh", StringComparison.Ordinal);
            FillRounded(g, refreshRect, SI(8), hoverRefresh ? Color.FromArgb(44, 48, 62) : Card);
            StrokeRounded(g, refreshRect, SI(8), LineColor, 1f);
            using (SolidBrush brush = new SolidBrush(refreshing ? Subtle : Fg))
            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                g.DrawString(refreshing ? "刷新中…" : "刷新", smallFont, brush, refreshRect, format);
            }
            if (!refreshing) AddHit(refreshRect, "refresh");
            y += SI(34);

            string subtitle = "ChatGPT / Codex · Tibo 重置 · Gemini（Antigravity）";
            using (SolidBrush brush = new SolidBrush(Muted))
            {
                g.DrawString(subtitle, smallFont, brush, x, y);
            }
            y += SI(22);

            string summary = "等待数据";
            if (snapshot != null)
            {
                List<string> parts = new List<string>();
                if (snapshot.ChatGpt != null && snapshot.ChatGpt.Ok)
                {
                    QuotaWindow weekly = snapshot.ChatGpt.Windows.FirstOrDefault(w => w.Key == "weekly");
                    if (weekly != null) parts.Add("ChatGPT " + QuotaCore.FormatPercent(weekly.RemainingPercent));
                }
                if (snapshot.OpenCode != null && snapshot.OpenCode.Ok)
                {
                    QuotaWindow rolling = snapshot.OpenCode.Windows.FirstOrDefault(w => w.WindowKind == "5h") ?? snapshot.OpenCode.Windows.FirstOrDefault();
                    if (rolling != null) parts.Add("OpenCode " + QuotaCore.FormatPercent(rolling.RemainingPercent));
                }
                if (snapshot.Gemini != null && snapshot.Gemini.Ok)
                {
                    QuotaWindow gemini = snapshot.Gemini.Windows.FirstOrDefault(w => w.WindowKind == "weekly") ?? snapshot.Gemini.Windows.FirstOrDefault();
                    if (gemini != null) parts.Add("Gemini " + QuotaCore.FormatPercent(gemini.RemainingPercent));
                }
                if (snapshot.Tibo != null && snapshot.Tibo.Ok)
                {
                    parts.Add("Tibo " + StatusLabel(snapshot.Tibo.Status));
                }
                if (parts.Count > 0) summary = string.Join(" · ", parts.ToArray());
                else summary = "等待数据";
            }
            using (SolidBrush brush = new SolidBrush(Fg))
            {
                g.DrawString(summary, boldFont, brush, x, y);
            }
            string updated = "更新于 " + (snapshot == null ? "—" : snapshot.UpdatedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)) + " · 本地时间";
            using (SolidBrush brush = new SolidBrush(Subtle))
            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Far;
                g.DrawString(updated, tinyFont, brush, new RectangleF(x, y + SI(3), width, SI(20)), format);
            }
            y += SI(24);
            using (Pen pen = new Pen(LineColor, 1f)) g.DrawLine(pen, x, y, right, y);
            y += SI(12);

            if (!string.IsNullOrEmpty(error))
            {
                float errorHeight = DrawText(g, error, smallFont, Bad, x, y, width);
                y += errorHeight + SI(10);
            }

            if (snapshot == null)
            {
                y += DrawText(g, "正在读取额度…首次读取需要一点时间。", bodyFont, Muted, x, y, width) + SI(10);
            }
            else
            {
                // ChatGPT / Codex
                ChatGptState chatgpt = snapshot.ChatGpt;
                string planPill = chatgpt != null && chatgpt.Ok ? (chatgpt.PlanLabel ?? "") : "";
                y = DrawSectionHeader(g, "ChatGPT / Codex", x, y, width, planPill, Fg, Color.FromArgb(40, 44, 58));
                if (chatgpt == null)
                {
                    y += DrawText(g, "读取中…", bodyFont, Muted, x, y, width) + SI(8);
                }
                else
                {
                    if (!chatgpt.Ok)
                    {
                        y += DrawText(g, chatgpt.Error ?? "读取失败", bodyFont, Bad, x, y, width) + SI(8);
                    }
                    else
                    {
                        if (chatgpt.Stale)
                        {
                            y += DrawText(g, "暂未更新，显示上次成功结果：" + (chatgpt.Error ?? "网络异常"), smallFont, Warn, x, y, width) + SI(6);
                        }
                        QuotaWindow five = chatgpt.Windows.FirstOrDefault(w => w.Key == "5h");
                        QuotaWindow weekly = chatgpt.Windows.FirstOrDefault(w => w.Key == "weekly");
                        string missing = "当前套餐未提供";
                        y = DrawWindow(g, "5 小时额度", five, x, y, width, missing);
                        y = DrawWindow(g, "周额度", weekly, x, y, width, missing);
                        foreach (QuotaWindow extra in chatgpt.Windows.Where(w => w.Key != "5h" && w.Key != "weekly"))
                        {
                            y = DrawWindow(g, ChatGptLabel(extra), extra, x, y, width, missing);
                        }
                        // reset cards
                        using (SolidBrush brush = new SolidBrush(Muted))
                        {
                            g.DrawString("重置卡（充值卡）", bodyFont, brush, x, y + SI(1));
                        }
                        string cardsText;
                        if (chatgpt.ResetCards == null || chatgpt.ResetCards.Count <= 0)
                        {
                            cardsText = "无可用重置卡";
                        }
                        else if (chatgpt.ResetCards.Nearest != null)
                        {
                            cardsText = chatgpt.ResetCards.Count + " 张 · 最近到期 " + QuotaCore.FormatLocal(chatgpt.ResetCards.Nearest.ExpiresAt);
                        }
                        else
                        {
                            cardsText = chatgpt.ResetCards.Count + " 张可用";
                        }
                        using (SolidBrush brush = new SolidBrush(chatgpt.ResetCards != null && chatgpt.ResetCards.Count > 0 ? Fg : Subtle))
                        using (StringFormat format = new StringFormat())
                        {
                            format.Alignment = StringAlignment.Far;
                            g.DrawString(cardsText, bodyFont, brush, new RectangleF(x, y, width, SI(24)), format);
                        }
                        y += SI(28);
                        if (chatgpt.ResetCards != null && !string.IsNullOrEmpty(chatgpt.ResetCards.Error))
                        {
                            y += DrawText(g, "重置卡明细读取失败：" + chatgpt.ResetCards.Error, tinyFont, Subtle, x, y, width) + SI(4);
                        }
                        y += DrawLink(g, "打开 ChatGPT 用量页 ↗", x, y, QuotaLinks.ChatGptUsagePage, smallFont) + SI(8);
                    }
                }
                using (Pen pen = new Pen(LineColor, 1f)) g.DrawLine(pen, x, y, right, y);
                y += SI(12);

                // OpenCode Go
                OpenCodeState opencode = snapshot.OpenCode;
                y = DrawSectionHeader(g, "OpenCode Go", x, y, width, "Zen Go Plan", Muted, Color.FromArgb(37, 39, 48));
                if (opencode == null)
                {
                    y += DrawText(g, "读取中…", bodyFont, Muted, x, y, width) + SI(8);
                }
                else
                {
                    if (!opencode.Ok)
                    {
                        y += DrawText(g, opencode.Error ?? "读取失败", bodyFont, Bad, x, y, width) + SI(6);
                    }
                    else
                    {
                        if (opencode.Stale)
                        {
                            y += DrawText(g, "暂未更新，显示上次成功结果：" + (opencode.Error ?? "网络异常"), smallFont, Warn, x, y, width) + SI(6);
                        }
                        foreach (QuotaWindow window in opencode.Windows)
                        {
                            string label = window.WindowKind == "5h" ? "5 小时滚动额度" : window.WindowKind == "weekly" ? "周额度" : window.WindowKind == "monthly" ? "月额度" : (window.Label ?? "额度");
                            y = DrawWindow(g, label, window, x, y, width, "");
                        }
                        y += DrawText(g, "来自 OpenCode Go 官方 usage 接口，百分比按已用额度折算为剩余额度。", tinyFont, Subtle, x, y, width) + SI(4);
                        y += DrawLink(g, "打开 OpenCode ↗", x, y, QuotaLinks.OpenCodeHome, tinyFont) + SI(4);
                    }
                }
                using (Pen pen = new Pen(LineColor, 1f)) g.DrawLine(pen, x, y, right, y);
                y += SI(12);

                // Tibo
                TiboState tibo = snapshot.Tibo;
                string status = tibo != null ? tibo.Status : "idle";
                y = DrawSectionHeader(g, "Tibo 重置", x, y, width, StatusLabel(status), StatusColor(status), StatusBackground(status));
                if (tibo == null)
                {
                    y += DrawText(g, "读取中…", bodyFont, Muted, x, y, width) + SI(8);
                }
                else
                {
                    if (tibo.Ok == false)
                    {
                        y += DrawText(g, tibo.Error ?? "读取失败", bodyFont, Bad, x, y, width) + SI(6);
                    }
                    else if (tibo.Stale)
                    {
                        y += DrawText(g, "暂未更新，显示上次成功结果：" + (tibo.Error ?? "网络异常"), smallFont, Warn, x, y, width) + SI(6);
                    }
                    string nextTitle = "下次重置";
                    string nextValue;
                    string nextSub;
                    if (tibo.NextResetAt.HasValue)
                    {
                        nextTitle = "下次重置（Tibo 公告）";
                        nextValue = QuotaCore.FormatLocal(tibo.NextResetAt);
                        nextSub = "倒计时 " + QuotaCore.FormatDistance(tibo.NextResetAt);
                        if (tibo.Official != null && !string.IsNullOrEmpty(tibo.Official.WindowLabel)) nextSub += " · 公告窗口 " + tibo.Official.WindowLabel;
                    }
                    else if (tibo.ScheduledResetAt.HasValue)
                    {
                        nextTitle = tibo.Official != null && tibo.Official.Confirmed ? "已确认重置" : "公告窗口";
                        nextValue = QuotaCore.FormatLocal(tibo.ScheduledResetAt);
                        nextSub = QuotaCore.FormatDistance(tibo.ScheduledResetAt);
                    }
                    else
                    {
                        nextValue = "暂无官方时间";
                        nextSub = "等待 Tibo 公告或暗示";
                    }
                    using (SolidBrush brush = new SolidBrush(Muted))
                    {
                        g.DrawString(nextTitle, smallFont, brush, x, y);
                    }
                    y += SI(18);
                    using (SolidBrush brush = new SolidBrush(Fg))
                    {
                        g.DrawString(nextValue, bigFont, brush, x, y - SI(2));
                    }
                    y += SI(34);
                    using (SolidBrush brush = new SolidBrush(Muted))
                    {
                        g.DrawString(nextSub, smallFont, brush, x, y);
                    }
                    y += SI(22);
                    string lastReset = tibo.LastResetAt.HasValue
                        ? "上次重置：" + QuotaCore.FormatLocal(tibo.LastResetAt) + "（" + QuotaCore.FormatAgo(tibo.LastResetAt) + "）"
                        : "上次重置时间未知";
                    using (SolidBrush brush = new SolidBrush(Subtle))
                    {
                        g.DrawString(lastReset, smallFont, brush, x, y);
                    }
                    y += SI(18);
                    if (tibo.H24.HasValue || tibo.H48.HasValue)
                    {
                        string prob = "第三方预测：24h " + (tibo.H24.HasValue ? tibo.H24.Value + "%" : "—") + " · 48h " + (tibo.H48.HasValue ? tibo.H48.Value + "%" : "—");
                        if (!string.IsNullOrEmpty(tibo.TimeWindowLabel))
                        {
                            prob += " · 常见时段 " + tibo.TimeWindowLabel + " " + (tibo.TimeWindowTimezone ?? "UTC");
                        }
                        using (SolidBrush brush = new SolidBrush(Muted))
                        {
                            g.DrawString(prob, smallFont, brush, x, y);
                        }
                        y += SI(20);
                    }
                    if (!string.IsNullOrEmpty(tibo.TeaseQuote) && tibo.Official == null)
                    {
                        float quoteHeight = 0;
                        using (SolidBrush brush = new SolidBrush(Color.FromArgb(196, 202, 220)))
                        {
                            SizeF size = g.MeasureString("Tibo 最新暗示：" + tibo.TeaseQuote, smallFont, (int)Math.Ceiling((double)(width - SI(14))), wrapFormat);
                            quoteHeight = size.Height;
                        }
                        FillRounded(g, new RectangleF(x, y, width, quoteHeight + SI(18)), SI(8), Card);
                        using (Pen pen = new Pen(Accent, S(2f))) g.DrawLine(pen, x + SI(8), y + SI(7), x + SI(8), y + quoteHeight + SI(10));
                        DrawText(g, "Tibo 最新暗示：" + tibo.TeaseQuote, smallFont, Color.FromArgb(196, 202, 220), x + SI(16), y + SI(7), width - SI(26));
                        y += quoteHeight + SI(22);
                        if (!string.IsNullOrEmpty(tibo.TeaseUrl))
                        {
                            y += DrawLink(g, "查看原帖 ↗", x, y, tibo.TeaseUrl, smallFont) + SI(6);
                        }
                    }
                    if (tibo.Official != null && !string.IsNullOrEmpty(tibo.Official.Summary))
                    {
                        y += DrawText(g, "Tibo 公告：" + tibo.Official.Summary, smallFont, Color.FromArgb(210, 214, 228), x, y, width) + SI(4);
                        if (!string.IsNullOrEmpty(tibo.Official.Url))
                        {
                            y += DrawLink(g, "查看原帖 ↗", x, y, tibo.Official.Url, smallFont) + SI(6);
                        }
                    }
                    if (tibo.Posts != null && tibo.Posts.Count > 0)
                    {
                        using (SolidBrush brush = new SolidBrush(Subtle))
                        {
                            g.DrawString("Tibo 最近动态", tinyFont, brush, x, y);
                        }
                        y += SI(18);
                        int shown = 0;
                        foreach (TiboPost post in tibo.Posts)
                        {
                            if (shown >= 3) break;
                            shown++;
                            string time = QuotaCore.FormatShort(post.At);
                            float timeWidth = g.MeasureString(time, tinyFont).Width;
                            using (SolidBrush brush = new SolidBrush(Subtle))
                            {
                                g.DrawString(time, tinyFont, brush, x, y + SI(4));
                            }
                            float pillX = x + timeWidth + SI(8);
                            if (post.ResetRelated)
                            {
                                pillX += DrawPill(g, "重置相关", tinyFont, Warn, Color.FromArgb(62, 52, 28), pillX, y) + SI(5);
                            }
                            if (post.IsReply)
                            {
                                DrawPill(g, "回复", tinyFont, Muted, Card, pillX, y);
                            }
                            y += SI(22);
                            string postText = string.IsNullOrEmpty(post.Text) ? post.OriginalText : post.Text;
                            y += DrawText(g, postText, bodyFont, Color.FromArgb(220, 223, 232), x, y, width) + SI(2);
                            if (!string.IsNullOrEmpty(post.Url))
                            {
                                y += DrawLink(g, "查看原帖 ↗", x, y, post.Url, tinyFont) + SI(4);
                            }
                            y += SI(8);
                        }
                    }
                    y += DrawText(g, "来自 codex-reset.com 的公开信号；Tibo 的公告不等于你的账号已到账。", tinyFont, Subtle, x, y, width) + SI(6);
                }
                using (Pen pen = new Pen(LineColor, 1f)) g.DrawLine(pen, x, y, right, y);
                y += SI(12);

                // Gemini
                GeminiState gemini = snapshot.Gemini;
                y = DrawSectionHeader(g, "Gemini（Antigravity）", x, y, width, gemini != null && gemini.Ok ? "Antigravity" : "", Muted, Color.FromArgb(37, 39, 48));
                if (gemini == null)
                {
                    y += DrawText(g, "读取中…", bodyFont, Muted, x, y, width) + SI(8);
                }
                else
                {
                    if (gemini.Ok == false)
                    {
                        y += DrawText(g, gemini.Error ?? "读取失败", bodyFont, Bad, x, y, width) + SI(4);
                        y += DrawText(g, "提示：在终端运行 `agy` 登录 Antigravity 后，点击右上角刷新。", smallFont, Subtle, x, y, width) + SI(8);
                    }
                    else
                    {
                        if (gemini.Stale)
                        {
                            y += DrawText(g, "暂未更新，显示上次成功结果：" + (gemini.Error ?? "网络异常"), smallFont, Warn, x, y, width) + SI(6);
                        }
                        foreach (QuotaWindow window in gemini.Windows)
                        {
                            y = DrawWindow(g, GeminiLabel(window), window, x, y, width, "");
                        }
                        y += DrawText(g, "这里显示的是 Antigravity / Gemini 额度池，不是 Gemini 网页版用量页。", tinyFont, Subtle, x, y, width) + SI(4);
                    }
                }
            }

            y += SI(10);
            using (Pen pen = new Pen(LineColor, 1f)) g.DrawLine(pen, x, y, right, y);
            y += SI(10);
            using (SolidBrush brush = new SolidBrush(Subtle))
            {
                g.DrawString("数据仅在本机读取 · 非官方工具 · 每 60 秒刷新", tinyFont, brush, x, y);
            }
            y += SI(24);

            int contentHeight = (int)Math.Ceiling(y);
            if (AutoScrollMinSize.Height != contentHeight)
            {
                AutoScrollMinSize = new Size(0, contentHeight);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point content = new Point(e.X - AutoScrollPosition.X, e.Y - AutoScrollPosition.Y);
            string next = null;
            foreach (HitTarget hit in hits)
            {
                if (hit.Rect.Contains(content))
                {
                    next = hit.Key;
                    break;
                }
            }
            if (!string.Equals(next, hoverKey, StringComparison.Ordinal))
            {
                hoverKey = next;
                Invalidate();
            }
            Cursor = next == null ? Cursors.Default : Cursors.Hand;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverKey != null)
            {
                hoverKey = null;
                Invalidate();
            }
            Cursor = Cursors.Default;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            Point content = new Point(e.X - AutoScrollPosition.X, e.Y - AutoScrollPosition.Y);
            foreach (HitTarget hit in hits)
            {
                if (!hit.Rect.Contains(content)) continue;
                if (hit.Key == "refresh")
                {
                    if (onRefresh != null) onRefresh();
                }
                else if (hit.Key.StartsWith("link:", StringComparison.Ordinal))
                {
                    OpenUrl(hit.Key.Substring(5));
                }
                return;
            }
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }
    }
}
