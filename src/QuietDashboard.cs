using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VictusQuiet
{
    // Persistent user preferences stored in %LOCALAPPDATA%\VictusControlCenter\settings.ini
    public sealed class AppSettings
    {
        public int SelectedLevel = FanLevels.Quiet;
        public CurvePreset Preset = CurvePreset.Balanced;
        public bool AutoQuiet = true;
        public bool CloseToTray = true;
        public bool SyncBrightness = false;
        public bool AutoStartConfigured = false;
        public int HistoryWindowSeconds = 120;

        static string DefaultPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VictusControlCenter", "settings.ini"); }
        }
        public static AppSettings Load() { return Load(DefaultPath); }
        public static AppSettings Load(string path)
        {
            AppSettings s = new AppSettings();
            try
            {
                if (!File.Exists(path)) return s;
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || line.StartsWith("#")) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    int n;
                    if (k == "SelectedLevel" && Int32.TryParse(v, out n) && n >= FanLevels.Minimum && n <= FanLevels.LowCeiling) s.SelectedLevel = n;
                    else if (k == "Preset" && Int32.TryParse(v, out n) && n >= 0 && n <= 2) s.Preset = (CurvePreset)n;
                    else if (k == "AutoQuiet") s.AutoQuiet = v == "1" || String.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
                    else if (k == "CloseToTray") s.CloseToTray = v == "1" || String.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
                    else if (k == "SyncBrightness") s.SyncBrightness = v == "1" || String.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
                    else if (k == "AutoStartConfigured") s.AutoStartConfigured = v == "1" || String.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
                    else if (k == "HistoryWindowSeconds" && Int32.TryParse(v, out n) && (n == 120 || n == 600 || n == 1800)) s.HistoryWindowSeconds = n;
                }
            }
            catch (Exception) { }
            return s;
        }
        public void Save() { Save(DefaultPath); }
        public void Save(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string[] lines = new string[]
                {
                    "SelectedLevel=" + SelectedLevel,
                    "Preset=" + (int)Preset,
                    "AutoQuiet=" + (AutoQuiet ? "1" : "0"),
                    "CloseToTray=" + (CloseToTray ? "1" : "0"),
                    "SyncBrightness=" + (SyncBrightness ? "1" : "0"),
                    "AutoStartConfigured=" + (AutoStartConfigured ? "1" : "0"),
                    "HistoryWindowSeconds=" + HistoryWindowSeconds
                };
                File.WriteAllLines(path, lines, Encoding.UTF8);
            }
            catch (Exception) { }
        }
    }

    // Windows Task Scheduler & Registry Run helper for automatic startup at logon.
    static class AutoStartTask
    {
        const string TaskName = "VictusControlCenter_AutoStart";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = "VictusControlCenter";
        // Windows' own defaults are wrong for a fan controller: low priority, closed after 72 hours,
        // not started on battery and closed when the charger is unplugged. All four are set here.
        public static string Definition(string exePath, string userSid)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
                + "<Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>"
                + "<Principals><Principal id=\"Author\"><UserId>" + SecurityElement.Escape(userSid) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
                + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
                + "<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>"
                + "<Actions Context=\"Author\"><Exec><Command>\"" + SecurityElement.Escape(exePath) + "\"</Command><Arguments>--tray</Arguments></Exec></Actions></Task>";
        }
        // True for a task made by an older version for this same program, which still has those defaults.
        public static bool NeedsRepair(string taskXml, string exePath)
        {
            if (String.IsNullOrEmpty(taskXml) || taskXml.Replace("&apos;", "'").Replace("&amp;", "&").IndexOf(exePath, StringComparison.OrdinalIgnoreCase) < 0) return false;
            foreach (string wanted in new[] { "<Priority>4</Priority>", "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" })
                if (taskXml.IndexOf(wanted, StringComparison.Ordinal) < 0) return true;
            return false;
        }
        public static bool RepairIfOld(string exePath)
        {
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Query /XML /TN \"" + TaskName + "\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            string xml;
            using (Process p = Process.Start(psi)) { xml = p.StandardOutput.ReadToEnd(); p.WaitForExit(5000); if (p.ExitCode != 0) return false; }
            if (!NeedsRepair(xml, exePath)) return false;
            SetEnabled(true, exePath); return true;
        }
        public static bool IsTaskEnabled()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + TaskName + "\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (Process p = Process.Start(psi)) { p.WaitForExit(3000); return p.ExitCode == 0; }
            }
            catch (Exception) { return false; }
        }
        public static bool IsEnabled()
        {
            if (IsTaskEnabled()) return true;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                    return key != null && key.GetValue(RunValue) != null;
            }
            catch (Exception) { return false; }
        }
        public static void SetEnabled(bool enable, string exePath)
        {
            if (enable)
            {
                if (Program.IsAdmin())
                {
                    string file = Path.Combine(Path.GetTempPath(), "VictusControlCenter-" + Guid.NewGuid().ToString("N") + ".xml");
                    try
                    {
                        using (WindowsIdentity me = WindowsIdentity.GetCurrent()) File.WriteAllText(file, Definition(exePath, me.User.Value), Encoding.Unicode);
                        ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Create /F /TN \"" + TaskName + "\" /XML \"" + file + "\"")
                        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                        using (Process p = Process.Start(psi))
                        {
                            string err = p.StandardError.ReadToEnd();
                            p.WaitForExit(5000);
                            if (p.ExitCode != 0) throw new InvalidOperationException("無法設定開機自動啟動：" + err.Trim());
                        }
                    }
                    finally { try { File.Delete(file); } catch (Exception) { } }
                    // Remove HKCU Run fallback so it doesn't launch twice
                    try { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (key != null) key.DeleteValue(RunValue, false); } catch (Exception) { }
                }
                else
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                        if (key != null) key.SetValue(RunValue, "\"" + exePath + "\" --tray");
                }
            }
            else
            {
                try { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (key != null) key.DeleteValue(RunValue, false); } catch (Exception) { }
                if (IsTaskEnabled())
                {
                    ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Delete /F /TN \"" + TaskName + "\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    using (Process p = Process.Start(psi)) p.WaitForExit(5000);
                }
            }
        }
    }

    // Shared look: colours, rounded shapes and icon font.
    static class Ui
    {
        // Muted and Faint keep at least 4.5:1 on every card colour; tests/UiTests.cs checks this.
        public static readonly Color Canvas = Color.FromArgb(11,16,24), Sidebar = Color.FromArgb(15,21,31), Surface = Color.FromArgb(21,29,41),
            SurfaceHi = Color.FromArgb(29,39,54), Border = Color.FromArgb(37,49,66), Muted = Color.FromArgb(164,179,199), Faint = Color.FromArgb(133,150,172),
            Ink = Color.FromArgb(236,241,248), Accent = Color.FromArgb(45,212,191), AccentDeep = Color.FromArgb(20,70,72), Violet = Color.FromArgb(167,139,250),
            Warn = Color.FromArgb(251,191,36), Hot = Color.FromArgb(251,146,60), Danger = Color.FromArgb(248,113,113), Sky = Color.FromArgb(56,189,248);
        static double Channel(int value) { double v = value / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        static double Luminance(Color c) { return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B); }
        // WCAG contrast ratio between two opaque colours.
        public static double Contrast(Color a, Color b)
        { double x = Luminance(a), y = Luminance(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
        public const string TextFont = "Microsoft JhengHei UI";
        static string iconFamily, numberFamily;
        static bool Installed(string name)
        {
            using (InstalledFontCollection fonts = new InstalledFontCollection())
                foreach (FontFamily family in fonts.Families) if (family.Name == name) return true;
            return false;
        }
        public static Font Icons(float size)
        {
            if (iconFamily == null) iconFamily = Installed("Segoe Fluent Icons") ? "Segoe Fluent Icons" : Installed("Segoe MDL2 Assets") ? "Segoe MDL2 Assets" : "";
            return iconFamily.Length == 0 ? null : new Font(iconFamily, size);
        }
        public static Font Numbers(float size)
        {
            if (numberFamily == null) numberFamily = Installed("Segoe UI Variable Display Semib") ? "Segoe UI Variable Display Semib" : "Segoe UI Semibold";
            return new Font(numberFamily, size);
        }
        public static GraphicsPath Round(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90); path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure(); return path;
        }
        public static Color Outer(Control control) { return control.Parent != null ? control.Parent.BackColor : Canvas; }
        public static Color Mix(Color a, Color b, float t)
        { return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t)); }
    }

    // What the tray menu renderer needs to draw one row.
    sealed class TrayRow
    {
        public string Glyph = "", Hint = "", Subtitle = "";
        public Color Tone = Color.Empty;
        public bool Header;
    }

    // Dark, rounded tray menu matching the dashboard: icon column, accent hover, check for the active mode.
    sealed class TrayMenuRenderer : ToolStripRenderer
    {
        public static readonly Font Text = new Font(Ui.TextFont, 10f), Small = new Font(Ui.TextFont, 9f), Bold = new Font(Ui.TextFont, 10.5f, FontStyle.Bold);
        public static Icon AppIcon;
        static Font glyphs, arrows;
        static Font Glyphs { get { if (glyphs == null) glyphs = Ui.Icons(11f) ?? Text; return glyphs; } }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        { using (Brush b = new SolidBrush(Ui.Surface)) e.Graphics.FillRectangle(b, new Rectangle(Point.Empty, e.ToolStrip.Size)); }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e) { }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen p = new Pen(Ui.Border)) e.Graphics.DrawLine(p, 14, y, e.Item.Width - 14, y);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            Rectangle r = new Rectangle(e.Item.Width - 34, 0, 22, e.Item.Height);
            if (arrows == null) arrows = Ui.Icons(8f) ?? Text;
            TextRenderer.DrawText(e.Graphics, "", arrows, r, e.Item.Selected ? Ui.Ink : Ui.Faint, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            Graphics g = e.Graphics; ToolStripItem item = e.Item; TrayRow row = item.Tag as TrayRow;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (row != null && row.Header)
            {
                using (GraphicsPath band = Ui.Round(new RectangleF(6, 2, item.Width - 12, item.Height - 4), 8))
                using (Brush b = new SolidBrush(Ui.Canvas)) g.FillPath(b, band);
                return;
            }
            ToolStripMenuItem menuItem = item as ToolStripMenuItem;
            bool on = menuItem != null && menuItem.Checked;
            if ((!item.Selected || !item.Enabled) && !on) return;
            RectangleF box = new RectangleF(6, 1, item.Width - 12, item.Height - 2);
            Color fill = item.Selected && item.Enabled ? Ui.SurfaceHi : Ui.Mix(Ui.Surface, Ui.AccentDeep, .55f);
            using (GraphicsPath path = Ui.Round(box, 7)) using (Brush b = new SolidBrush(fill)) g.FillPath(b, path);
            if (on) using (GraphicsPath bar = Ui.Round(new RectangleF(9, item.Height * .28f, 3, item.Height * .44f), 1.5f)) using (Brush b = new SolidBrush(Ui.Accent)) g.FillPath(b, bar);
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            Graphics g = e.Graphics; ToolStripItem item = e.Item; TrayRow row = item.Tag as TrayRow ?? new TrayRow();
            TextFormatFlags left = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            if (row.Header)
            {
                if (AppIcon != null) using (Icon icon = new Icon(AppIcon, 32, 32)) using (Bitmap picture = icon.ToBitmap())
                { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(picture, new Rectangle(16, (item.Height - 28) / 2, 28, 28)); }
                TextRenderer.DrawText(g, item.Text, Bold, new Rectangle(54, 8, item.Width - 64, 22), Ui.Ink, left);
                TextRenderer.DrawText(g, row.Subtitle, Small, new Rectangle(54, 30, item.Width - 64, 20), row.Tone.IsEmpty ? Ui.Muted : row.Tone, left);
                return;
            }
            ToolStripMenuItem menuItem = item as ToolStripMenuItem;
            bool on = menuItem != null && menuItem.Checked;
            Color tone = !item.Enabled ? Ui.Faint : on ? Ui.Accent : row.Tone.IsEmpty ? Ui.Ink : row.Tone;
            Color glyphTone = !item.Enabled ? Ui.Faint : on ? Ui.Accent : row.Tone.IsEmpty ? Ui.Muted : row.Tone;
            if (row.Glyph.Length > 0) TextRenderer.DrawText(g, row.Glyph, Glyphs, new Rectangle(18, 0, 22, item.Height), glyphTone, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, item.Text, Text, new Rectangle(48, 0, item.Width - 120, item.Height), tone, left);
            if (on) TextRenderer.DrawText(g, "", Glyphs, new Rectangle(item.Width - 38, 0, 22, item.Height), Ui.Accent, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            else if (row.Hint.Length > 0) TextRenderer.DrawText(g, row.Hint, Small, new Rectangle(item.Width - 120, 0, 104, item.Height), Ui.Faint, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPadding);
        }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        // Windows 11 rounded corners and a border in the dashboard's border colour.
        public static void Style(ToolStripDropDown menu, int width = 300)
        {
            menu.Renderer = new TrayMenuRenderer(); menu.BackColor = Ui.Surface; menu.ForeColor = Ui.Ink; menu.Font = Text;
            menu.Padding = new Padding(0, 6, 0, 6); menu.DropShadowEnabled = true; menu.MinimumSize = new Size(width, 0);
            ToolStripDropDownMenu dropDown = menu as ToolStripDropDownMenu;
            if (dropDown != null) { dropDown.ShowImageMargin = false; dropDown.ShowCheckMargin = false; }
            menu.HandleCreated += delegate
            {
                try
                {
                    int round = 2; DwmSetWindowAttribute(menu.Handle, 33, ref round, 4);
                    int border = Ui.Border.R | (Ui.Border.G << 8) | (Ui.Border.B << 16); DwmSetWindowAttribute(menu.Handle, 34, ref border, 4);
                }
                catch (Exception) { }
            };
        }
        public static ToolStripMenuItem Row(string text, string glyph, EventHandler click, string hint = "", Color tone = default(Color))
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text, null, click) { AutoSize = false, Size = new Size(300, 38), Tag = new TrayRow { Glyph = glyph, Hint = hint, Tone = tone } };
            return item;
        }
        public static ToolStripSeparator Line() { return new ToolStripSeparator { AutoSize = false, Size = new Size(300, 11) }; }
    }

    // Panel painted as a rounded card; BackColor is the card fill so child labels blend in.
    class RoundPanel : Panel
    {
        public int Radius = 12;
        public Color BorderColor = Ui.Border;
        public RoundPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Surface;
        }
        protected override void OnPaintBackground(PaintEventArgs args)
        {
            Graphics g = args.Graphics; g.Clear(Ui.Outer(this)); g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius))
            using (Brush fill = new SolidBrush(BackColor))
            using (Pen border = new Pen(BorderColor))
            { g.FillPath(fill, path); if (BorderColor.A > 0) g.DrawPath(border, path); }
        }
    }

    enum ButtonKind { Primary, Secondary, Nav, Pill }

    sealed class DashboardButton : Button
    {
        bool hovered, pressed, selected;
        public ButtonKind Kind = ButtonKind.Secondary;
        public string Glyph;
        public bool Selected { get { return selected; } set { if (selected == value) return; selected = value; Invalidate(); } }
        public DashboardButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand;
        }
        protected override void OnMouseEnter(EventArgs args) { hovered = true; Invalidate(); base.OnMouseEnter(args); }
        protected override void OnMouseLeave(EventArgs args) { hovered = pressed = false; Invalidate(); base.OnMouseLeave(args); }
        protected override void OnMouseDown(MouseEventArgs args) { pressed = true; Invalidate(); base.OnMouseDown(args); }
        protected override void OnMouseUp(MouseEventArgs args) { pressed = false; Invalidate(); base.OnMouseUp(args); }
        protected override void OnEnabledChanged(EventArgs args) { Invalidate(); base.OnEnabledChanged(args); }
        // Shared by painting and the contrast test.
        public void Colours(out Color fill, out Color border, out Color text)
        {
            Color outer = Ui.Outer(this);
            if (Kind == ButtonKind.Primary)
            {
                fill = Enabled ? Ui.Accent : Color.FromArgb(25,46,52); border = fill;
                text = Enabled ? Color.FromArgb(6,28,30) : Color.FromArgb(146,184,184);
                if (Enabled && hovered) fill = pressed ? Color.FromArgb(32,184,166) : Color.FromArgb(94,234,212);
            }
            else if (Kind == ButtonKind.Secondary)
            {
                fill = Enabled ? (selected ? Color.FromArgb(21,54,60) : Ui.SurfaceHi) : Ui.Mix(Ui.Surface, outer, .4f);
                border = Enabled ? (selected ? Ui.Accent : Color.FromArgb(52,68,90)) : Ui.Border;
                text = Enabled ? (selected ? Ui.Accent : Ui.Ink) : Ui.Faint;
                if (Enabled && hovered && !selected) { fill = pressed ? Color.FromArgb(35,47,65) : Color.FromArgb(40,54,74); border = Color.FromArgb(70,90,116); }
            }
            else if (Kind == ButtonKind.Pill)
            {
                fill = selected ? Color.FromArgb(24,62,68) : hovered ? Ui.SurfaceHi : Color.FromArgb(18,25,36);
                border = selected ? Ui.Accent : Color.FromArgb(44,58,78);
                text = selected ? Ui.Accent : hovered ? Ui.Ink : Ui.Muted;
            }
            else
            {
                fill = selected ? Color.FromArgb(21,48,55) : hovered ? Ui.SurfaceHi : outer; border = fill;
                text = selected ? Ui.Accent : hovered ? Ui.Ink : Ui.Muted;
            }
        }
        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics g = args.Graphics; g.Clear(Ui.Outer(this)); g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill, border, text; Colours(out fill, out border, out text);
            RectangleF box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = Ui.Round(box, Kind == ButtonKind.Pill ? 7 : 9))
            using (Brush brush = new SolidBrush(fill))
            using (Pen pen = new Pen(border))
            { g.FillPath(brush, path); g.DrawPath(pen, path); }
            if (Kind == ButtonKind.Nav && selected)
                using (GraphicsPath bar = Ui.Round(new RectangleF(0, Height * .28f, 3.5f, Height * .44f), 1.5f))
                using (Brush accent = new SolidBrush(Ui.Accent)) g.FillPath(accent, bar);

            int left = Kind == ButtonKind.Nav ? 16 : Kind == ButtonKind.Pill ? 4 : Padding.Left + 10;
            Font icons = Glyph == null ? null : Ui.Icons(Font.Size * 1.05f);
            Size label = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.SingleLine);
            int glyphWidth = icons == null ? 0 : (int)(Font.Size * 2.1f);
            bool centered = TextAlign != ContentAlignment.MiddleLeft;
            int start = centered ? Math.Max(left, (Width - label.Width - glyphWidth) / 2) : left;
            if (icons != null)
            {
                TextRenderer.DrawText(g, Glyph, icons, new Rectangle(start, 0, glyphWidth, Height), text, fill, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
                icons.Dispose();
            }
            Rectangle area = Rectangle.FromLTRB(start + glyphWidth, 0, Width - (Kind == ButtonKind.Pill ? 4 : 8), Height);
            TextRenderer.DrawText(g, Text, Font, area, text, fill, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
            if (Focused && ShowFocusCues)
                using (Pen focus = new Pen(Color.FromArgb(150, Ui.Ink)) { DashStyle = DashStyle.Dot })
                using (GraphicsPath path = Ui.Round(new RectangleF(3, 3, Width - 7, Height - 7), 7)) g.DrawPath(focus, path);
        }
    }

    // Thin rounded bar; used for the quiet-session countdown and temperature headroom.
    sealed class MeterBar : Control
    {
        double value = Double.NaN;
        public double Maximum = 100;
        public bool ThresholdColours;
        public Color FillColor = Ui.Accent;
        public int BarHeight = 6;
        public double Value { get { return value; } set { this.value = value; Invalidate(); } }
        public MeterBar() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }
        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics g = args.Graphics; g.Clear(Ui.Outer(this)); g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF track = new RectangleF(0, (Height - BarHeight) / 2f, Width - 1, BarHeight);
            using (GraphicsPath path = Ui.Round(track, BarHeight / 2f))
            using (Brush brush = new SolidBrush(Color.FromArgb(36,48,65))) g.FillPath(brush, path);
            if (Double.IsNaN(value) || value <= 0 || Maximum <= 0) return;
            double ratio = Math.Min(1, value / Maximum);
            Color colour = FillColor;
            if (ThresholdColours) colour = value >= Maximum ? Ui.Danger : value >= Maximum - 3 ? Ui.Warn : Ui.Accent;
            RectangleF bar = new RectangleF(track.X, track.Y, Math.Max(BarHeight, track.Width * (float)ratio), track.Height);
            using (GraphicsPath path = Ui.Round(bar, BarHeight / 2f))
            using (Brush brush = new LinearGradientBrush(new RectangleF(bar.X - 1, bar.Y, bar.Width + 2, bar.Height), Ui.Mix(colour, Ui.Canvas, .35f), colour, LinearGradientMode.Horizontal))
                g.FillPath(brush, path);
        }
    }

    // One of the three big choices on the home page: icon, name, one plain line and an "in use" mark.
    sealed class ModeCard : Button
    {
        bool hovered, pressed, selected; string caption = "";
        string badge = "使用中";
        public string Glyph = "";
        public Color Tone = Ui.Accent;
        public string Badge { get { return badge; } set { if (badge == value) return; badge = value; Describe(); } }
        public bool Selected { get { return selected; } set { if (selected == value) return; selected = value; Describe(); } }
        public string Caption { get { return caption; } set { if (caption == value) return; caption = value; Describe(); } }
        void Describe() { AccessibleDescription = (selected ? badge + "。" : "") + caption; Invalidate(); }
        public ModeCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; Dock = DockStyle.Fill;
        }
        protected override void OnMouseEnter(EventArgs args) { hovered = true; Invalidate(); base.OnMouseEnter(args); }
        protected override void OnMouseLeave(EventArgs args) { hovered = pressed = false; Invalidate(); base.OnMouseLeave(args); }
        protected override void OnMouseDown(MouseEventArgs args) { pressed = true; Invalidate(); base.OnMouseDown(args); }
        protected override void OnMouseUp(MouseEventArgs args) { pressed = false; Invalidate(); base.OnMouseUp(args); }
        protected override void OnEnabledChanged(EventArgs args) { Invalidate(); base.OnEnabledChanged(args); }
        // Shared by painting and the contrast test.
        public void Colours(out Color fill, out Color border, out Color name, out Color line)
        {
            bool off = !Enabled && !selected;
            fill = selected ? Ui.Mix(Ui.Surface, Tone, .16f) : off ? Ui.Mix(Ui.Surface, Ui.Canvas, .5f) : pressed ? Color.FromArgb(35,47,65) : hovered ? Ui.SurfaceHi : Ui.Surface;
            border = selected ? Tone : off ? Ui.Border : hovered ? Color.FromArgb(70,90,116) : Color.FromArgb(52,68,90);
            name = off ? Ui.Faint : selected ? Tone : Ui.Ink;
            line = off ? Ui.Faint : Ui.Muted;
        }
        public Rectangle CaptionArea(float s) { int pad = (int)(20 * s); return Rectangle.FromLTRB(pad, pad + (int)(46 * s) + (int)(10 * s) + (int)(34 * s) + (int)(4 * s), Width - pad, Height - 6); }
        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics g = args.Graphics; g.Clear(Ui.Outer(this)); g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = g.DpiX / 96f; Color fill, border, name, line; Colours(out fill, out border, out name, out line);
            using (GraphicsPath path = Ui.Round(new RectangleF(1, 1, Width - 3, Height - 3), 14 * s))
            using (Brush brush = new SolidBrush(fill)) using (Pen pen = new Pen(border, selected ? 2f : 1f)) { g.FillPath(brush, path); g.DrawPath(pen, path); }
            int pad = (int)(20 * s), disc = (int)(46 * s);
            Color mark = Enabled || selected ? Tone : Ui.Faint;
            using (Brush halo = new SolidBrush(Color.FromArgb(40, mark))) g.FillEllipse(halo, pad, pad, disc, disc);
            Font icons = Ui.Icons(17);
            if (icons != null) { TextRenderer.DrawText(g, Glyph, icons, new Rectangle(pad, pad, disc, disc), mark, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding); icons.Dispose(); }
            if (selected)
                using (Font small = new Font(Ui.TextFont, 9.5f, FontStyle.Bold))
                    TextRenderer.DrawText(g, "● " + badge, small, new Rectangle(pad + disc, pad, Width - pad * 2 - disc, disc), Tone, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPadding);
            int top = pad + disc + (int)(10 * s), high = (int)(34 * s);
            using (Font big = new Font(Ui.TextFont, 17f, FontStyle.Bold))
                TextRenderer.DrawText(g, Text, big, new Rectangle(pad, top, Width - pad * 2, high), name, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            using (Font small = new Font(Ui.TextFont, 10f))
                TextRenderer.DrawText(g, caption, small, CaptionArea(s), line, TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.NoPadding);
            if (Focused && ShowFocusCues)
                using (Pen focus = new Pen(Color.FromArgb(170, Ui.Ink)) { DashStyle = DashStyle.Dot })
                using (GraphicsPath path = Ui.Round(new RectangleF(5, 5, Width - 11, Height - 11), 11 * s)) g.DrawPath(focus, path);
        }
    }

    // Dual-axis interactive history chart: RPM on left axis, Temperature (°C) on right axis, hover crosshair tooltip, and 2m / 10m / 30m selector.
    sealed class FanHistory : Control
    {
        sealed class PointSample { public DateTime At; public int First, Second; public double Zone, Gpu; }
        readonly List<PointSample> samples = new List<PointSample>();
        readonly DashboardButton[] rangeButtons = new DashboardButton[3];
        int windowSeconds = 120;
        int hoverX = -1;
        public event EventHandler WindowChanged;
        public int WindowSeconds
        {
            get { return windowSeconds; }
            set
            {
                if (value != 120 && value != 600 && value != 1800) value = 120;
                windowSeconds = value;
                for (int i = 0; i < 3; i++) if (rangeButtons[i] != null) rangeButtons[i].Selected = (int)rangeButtons[i].Tag == windowSeconds;
                Invalidate();
            }
        }
        public FanHistory()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            int[] secs = { 120, 600, 1800 };
            string[] labels = { "2 分鐘", "10 分鐘", "30 分鐘" };
            for (int i = 0; i < 3; i++)
            {
                int sec = secs[i];
                DashboardButton btn = new DashboardButton
                {
                    Kind = ButtonKind.Pill, Text = labels[i], Tag = sec, Selected = sec == 120,
                    Font = new Font(Ui.TextFont, 9f), Size = new Size(64, 24)
                };
                btn.Click += delegate { WindowSeconds = sec; if (WindowChanged != null) WindowChanged(this, EventArgs.Empty); };
                rangeButtons[i] = btn;
                Controls.Add(btn);
            }
            LayoutRangeButtons();
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutRangeButtons(); }
        void LayoutRangeButtons()
        {
            int x = 185;
            for (int i = 0; i < 3; i++)
                if (rangeButtons[i] != null) { rangeButtons[i].Location = new Point(x, 26); x += 68; }
        }
        protected override void OnMouseMove(MouseEventArgs e) { hoverX = e.X; Invalidate(); base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hoverX = -1; Invalidate(); base.OnMouseLeave(e); }
        public void Add(DateTime at, int first, int second, double zone = Double.NaN, double gpu = Double.NaN)
        {
            if (samples.Count > 0 && (at - samples[samples.Count - 1].At).TotalSeconds < 0.8) return;
            samples.Add(new PointSample { At = at, First = first, Second = second, Zone = zone, Gpu = gpu });
            while (samples.Count > 0 && (at - samples[0].At).TotalSeconds > 1810) samples.RemoveAt(0);
            Invalidate();
        }
        static void Legend(Graphics g, Font font, string text, Color colour, float right, float y, out float left, bool dashed = false)
        {
            SizeF size = g.MeasureString(text, font);
            left = right - size.Width;
            using (Brush ink = new SolidBrush(Ui.Muted)) g.DrawString(text, font, ink, left, y);
            if (dashed)
            {
                using (Pen p = new Pen(colour, 2f) { DashStyle = DashStyle.Dash })
                    g.DrawLine(p, left - 18, y + size.Height / 2, left - 4, y + size.Height / 2);
                left -= 20;
            }
            else
            {
                using (Brush dot = new SolidBrush(colour)) g.FillEllipse(dot, left - 13, y + size.Height / 2 - 4, 8, 8);
                left -= 13;
            }
        }
        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics g = args.Graphics; g.Clear(Ui.Outer(this)); g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            RectangleF card = new RectangleF(0.5f, 10.5f, Width - 1.5f, Height - 20.5f);
            using (GraphicsPath path = Ui.Round(card, 12))
            using (Brush fill = new SolidBrush(Ui.Surface))
            using (Pen border = new Pen(Ui.Border)) { g.FillPath(fill, path); g.DrawPath(border, path); }

            Rectangle plot = Rectangle.FromLTRB(58, (int)card.Top + 52, Math.Max(90, Width - 52), Math.Max((int)card.Top + 84, (int)card.Bottom - 32));
            DateTime latest = samples.Count > 0 ? samples[samples.Count - 1].At : DateTime.UtcNow;
            List<PointSample> visible = new List<PointSample>();
            foreach (PointSample s in samples) if ((latest - s.At).TotalSeconds <= windowSeconds + 2) visible.Add(s);

            int ceiling = 4000;
            foreach (PointSample sample in visible) ceiling = Math.Max(ceiling, ((Math.Max(sample.First, sample.Second) + 999) / 1000) * 1000);
            const float tempMin = 30f, tempMax = 90f;

            using (Font heading = new Font(Ui.TextFont, 10.5f, FontStyle.Bold))
            using (Font small = new Font(Ui.TextFont, 9f))
            using (Brush ink = new SolidBrush(Ui.Ink))
            using (Brush muted = new SolidBrush(Ui.Muted))
            using (Brush faint = new SolidBrush(Ui.Faint))
            using (Pen grid = new Pen(Color.FromArgb(34,45,61)) { DashStyle = DashStyle.Dash, DashPattern = new float[] { 3, 4 } })
            {
                g.DrawString("轉速與溫度趨勢", heading, ink, 20, card.Top + 17);
                float left;
                Legend(g, small, "顯示卡 °C", Ui.Sky, Width - 20, card.Top + 19, out left, true);
                Legend(g, small, "主機 °C", Ui.Warn, left - 12, card.Top + 19, out left, true);
                Legend(g, small, "風扇 2", Ui.Violet, left - 14, card.Top + 19, out left);
                Legend(g, small, "風扇 1", Ui.Accent, left - 14, card.Top + 19, out left);

                for (int i = 0; i <= 4; i++)
                {
                    float y = plot.Top + plot.Height * i / 4f;
                    g.DrawLine(grid, plot.Left, y, plot.Right, y);
                    string mark = (ceiling * (4 - i) / 4).ToString();
                    SizeF size = g.MeasureString(mark, small);
                    g.DrawString(mark, small, faint, plot.Left - 8 - size.Width, y - size.Height / 2);

                    float tMark = tempMax - (tempMax - tempMin) * i / 4f;
                    string tStr = tMark.ToString("0") + "°";
                    g.DrawString(tStr, small, faint, plot.Right + 6, y - size.Height / 2);
                }
                string agoLabel = (windowSeconds / 60) + " 分鐘前";
                g.DrawString(agoLabel, small, faint, plot.Left - 2, plot.Bottom + 6);
                const string nowLabel = "現在（滑鼠移上去看數值）";
                SizeF now = g.MeasureString(nowLabel, small);
                g.DrawString(nowLabel, small, faint, plot.Right - now.Width + 4, plot.Bottom + 6);

                if (visible.Count < 2)
                {
                    string waiting = "正在收集資料…";
                    SizeF size = g.MeasureString(waiting, small);
                    g.DrawString(waiting, small, muted, plot.Left + (plot.Width - size.Width) / 2, plot.Top + (plot.Height - size.Height) / 2);
                    return;
                }

                PointF[] first = new PointF[visible.Count], second = new PointF[visible.Count];
                List<PointF> zonePts = new List<PointF>(), gpuPts = new List<PointF>();
                for (int i = 0; i < visible.Count; i++)
                {
                    float x = Math.Max(plot.Left, plot.Right - (float)(latest - visible[i].At).TotalSeconds / windowSeconds * plot.Width);
                    first[i] = new PointF(x, plot.Bottom - visible[i].First / (float)ceiling * plot.Height);
                    second[i] = new PointF(x, plot.Bottom - visible[i].Second / (float)ceiling * plot.Height);
                    if (!Double.IsNaN(visible[i].Zone))
                    {
                        float ratio = Math.Max(0f, Math.Min(1f, ((float)visible[i].Zone - tempMin) / (tempMax - tempMin)));
                        zonePts.Add(new PointF(x, plot.Bottom - ratio * plot.Height));
                    }
                    if (!Double.IsNaN(visible[i].Gpu))
                    {
                        float ratio = Math.Max(0f, Math.Min(1f, ((float)visible[i].Gpu - tempMin) / (tempMax - tempMin)));
                        gpuPts.Add(new PointF(x, plot.Bottom - ratio * plot.Height));
                    }
                }
                Series(g, second, Ui.Violet, plot);
                Series(g, first, Ui.Accent, plot);
                if (gpuPts.Count >= 2)
                    using (Pen tp = new Pen(Color.FromArgb(190, Ui.Sky), 1.6f) { DashStyle = DashStyle.Dash }) g.DrawLines(tp, gpuPts.ToArray());
                if (zonePts.Count >= 2)
                    using (Pen tp = new Pen(Color.FromArgb(210, Ui.Warn), 1.8f) { DashStyle = DashStyle.Dash }) g.DrawLines(tp, zonePts.ToArray());

                // Hover crosshair and tooltip
                if (hoverX >= plot.Left && hoverX <= plot.Right)
                {
                    int best = 0; float bestDist = Single.MaxValue;
                    for (int i = 0; i < first.Length; i++)
                    {
                        float d = Math.Abs(first[i].X - hoverX);
                        if (d < bestDist) { bestDist = d; best = i; }
                    }
                    PointSample s = visible[best];
                    float cx = first[best].X;
                    using (Pen cross = new Pen(Color.FromArgb(120, Ui.Ink), 1f) { DashStyle = DashStyle.Dot })
                        g.DrawLine(cross, cx, plot.Top, cx, plot.Bottom);
                    using (Brush d1 = new SolidBrush(Ui.Accent)) g.FillEllipse(d1, cx - 4, first[best].Y - 4, 8, 8);
                    using (Brush d2 = new SolidBrush(Ui.Violet)) g.FillEllipse(d2, cx - 4, second[best].Y - 4, 8, 8);

                    int secAgo = Math.Max(0, (int)Math.Round((latest - s.At).TotalSeconds));
                    string tip = (secAgo == 0 ? "現在" : secAgo + " 秒前") + "　風扇 " + s.First + "／" + s.Second + " 轉"
                        + (Double.IsNaN(s.Zone) ? "" : "　主機 " + s.Zone.ToString("0") + "°C　顯示卡 " + s.Gpu.ToString("0") + "°C");
                    SizeF tipSize = g.MeasureString(tip, small);
                    float boxW = tipSize.Width + 18, boxH = tipSize.Height + 10;
                    float boxX = Math.Max(plot.Left + 4, Math.Min(plot.Right - boxW - 4, cx - boxW / 2));
                    float boxY = plot.Top + 6;
                    RectangleF tipRect = new RectangleF(boxX, boxY, boxW, boxH);
                    using (GraphicsPath tp = Ui.Round(tipRect, 6))
                    using (Brush tf = new SolidBrush(Color.FromArgb(235, 14, 20, 30)))
                    using (Pen tb = new Pen(Ui.Accent, 1f))
                    { g.FillPath(tf, tp); g.DrawPath(tb, tp); }
                    g.DrawString(tip, small, ink, boxX + 9, boxY + 5);
                }
            }
        }
        static void Series(Graphics g, PointF[] points, Color colour, Rectangle plot)
        {
            using (GraphicsPath area = new GraphicsPath())
            {
                area.AddLines(points);
                area.AddLine(points[points.Length-1].X, points[points.Length-1].Y, points[points.Length-1].X, plot.Bottom);
                area.AddLine(points[points.Length-1].X, plot.Bottom, points[0].X, plot.Bottom);
                area.CloseFigure();
                using (Brush shade = new LinearGradientBrush(new RectangleF(plot.Left, plot.Top - 1, plot.Width, plot.Height + 2), Color.FromArgb(46, colour), Color.FromArgb(0, colour), LinearGradientMode.Vertical))
                    g.FillPath(shade, area);
            }
            using (Pen line = new Pen(colour, 2.2f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLines(line, points);
            PointF end = points[points.Length-1];
            using (Brush glow = new SolidBrush(Color.FromArgb(60, colour))) g.FillEllipse(glow, end.X - 7, end.Y - 7, 14, 14);
            using (Brush dot = new SolidBrush(colour)) g.FillEllipse(dot, end.X - 3.5f, end.Y - 3.5f, 7, 7);
        }
    }

    // Visual Quiet Curve control showing the temperature-to-RPM staircase and a glowing live operating dot.
    sealed class QuietCurveChart : Control
    {
        public CurvePreset Preset = CurvePreset.Balanced;
        public int BaseLevel = FanLevels.Quiet;
        public int ActiveLevel = FanLevels.Quiet;
        public double LiveZone = Double.NaN, LiveGpu = Double.NaN;
        public bool IsQuietActive;

        public QuietCurveChart()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics g = args.Graphics; g.Clear(Ui.Outer(this)); g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Rectangle plot = Rectangle.FromLTRB(48, 8, Math.Max(80, Width - 16), Math.Max(34, Height - 22));
            const float minT = 50f, maxT = 86f, minL = 16f, maxL = 35f;
            Func<float, float> tx = t => plot.Left + Math.Max(0f, Math.Min(1f, (t - minT) / (maxT - minT))) * plot.Width;
            Func<float, float> ty = lv => plot.Bottom - Math.Max(0f, Math.Min(1f, (lv - minL) / (maxL - minL))) * plot.Height;

            using (Font small = new Font(Ui.TextFont, 9f))
            using (Brush faint = new SolidBrush(Ui.Faint))
            using (Brush muted = new SolidBrush(Ui.Muted))
            using (Brush ink = new SolidBrush(Ui.Ink))
            using (Pen grid = new Pen(Color.FromArgb(33,44,60)) { DashStyle = DashStyle.Dot })
            {
                int[] yLevels = { 18, 26, 32 };
                foreach (int lv in yLevels)
                {
                    float y = ty(lv);
                    g.DrawLine(grid, plot.Left, y, plot.Right, y);
                    string s = (lv * 100).ToString();
                    SizeF sz = g.MeasureString(s, small);
                    g.DrawString(s, small, faint, plot.Left - 5 - sz.Width, y - sz.Height / 2);
                }
                int[] steps = FanLevels.CurveThresholds(Preset);
                int[] levels = FanLevels.CurveSteps;
                int baseLv = Math.Min(FanLevels.LowCeiling, BaseLevel);

                // Staircase path
                List<PointF> pts = new List<PointF>();
                float curLv = baseLv;
                pts.Add(new PointF(tx(minT), ty(curLv)));
                for (int i = 0; i < 4; i++)
                {
                    float x = tx(steps[i]);
                    pts.Add(new PointF(x, ty(curLv)));
                    curLv = Math.Max(curLv, levels[i]);
                    pts.Add(new PointF(x, ty(curLv)));
                    g.DrawLine(grid, x, plot.Top, x, plot.Bottom);
                    string ts = steps[i] + "°";
                    SizeF tsz = g.MeasureString(ts, small);
                    g.DrawString(ts, small, faint, x - tsz.Width / 2, plot.Bottom + 3);
                }
                float xHand = tx(FanLevels.HandBackZone);
                pts.Add(new PointF(xHand, ty(curLv)));
                using (Pen limitPen = new Pen(Color.FromArgb(180, Ui.Danger), 1.5f) { DashStyle = DashStyle.Dash })
                    g.DrawLine(limitPen, xHand, plot.Top, xHand, plot.Bottom);
                string limit = FanLevels.HandBackZone + "° 交給筆電";
                using (Brush red = new SolidBrush(Ui.Danger)) g.DrawString(limit, small, red, Math.Min(Width - g.MeasureString(limit, small).Width - 2, xHand - 34), plot.Bottom + 3);

                if (pts.Count >= 2)
                {
                    using (Pen curvePen = new Pen(Ui.Accent, 2.2f) { LineJoin = LineJoin.Round })
                        g.DrawLines(curvePen, pts.ToArray());
                }

                // Live temperature marker
                if (!Double.IsNaN(LiveZone) && !Double.IsNaN(LiveGpu))
                {
                    double eff = FanLevels.EffectiveTemp(LiveZone, LiveGpu);
                    int dotLv = IsQuietActive ? Math.Min(FanLevels.LowCeiling, Math.Max(18, ActiveLevel))
                        : Math.Max(baseLv, FanLevels.CurveFloor(LiveZone, LiveGpu, Preset));
                    float dx = tx((float)eff), dy = ty(dotLv);
                    Color dotColor = eff >= FanLevels.HandBackZone ? Ui.Danger : dotLv > baseLv ? Ui.Warn : Ui.Accent;
                    using (Brush glow = new SolidBrush(Color.FromArgb(75, dotColor))) g.FillEllipse(glow, dx - 8, dy - 8, 16, 16);
                    using (Brush dot = new SolidBrush(dotColor)) g.FillEllipse(dot, dx - 4, dy - 4, 8, 8);
                    using (Pen ring = new Pen(Ui.Ink, 1.4f)) g.DrawEllipse(ring, dx - 4, dy - 4, 8, 8);
                    bool tooHot = !IsQuietActive && (LiveZone >= FanLevels.StartZone || LiveGpu >= FanLevels.StartGpu);
                    string badge = tooHot ? "現在太熱，還不能安靜" : (IsQuietActive ? "現在 " : "改用安靜會是 ") + Words.Rpm(dotLv);
                    SizeF bsz = g.MeasureString(badge, small);
                    float bx = Math.Max(plot.Left + 2, Math.Min(plot.Right - bsz.Width - 6, dx - bsz.Width / 2));
                    float by = dy - bsz.Height - 9 >= plot.Top - 4 ? dy - bsz.Height - 9 : dy + 11;
                    using (Brush bf = new SolidBrush(Color.FromArgb(210, 15, 22, 33))) g.FillRectangle(bf, bx - 2, by, bsz.Width + 4, bsz.Height);
                    g.DrawString(badge, small, ink, bx, by);
                }
            }
        }
    }

    // Rounded slider for any integer range; used for brightness (0-100 %) and fan levels (18-50).
    sealed class ValueSlider : Control
    {
        int value, minimum, maximum = 100;
        bool dragging, hovered;
        public int Step = 5;
        public int Marker = -1;
        Color fill = Ui.Warn;
        public event EventHandler ValueChanged;
        public Color FillColor { get { return fill; } set { if (fill == value) return; fill = value; Invalidate(); } }
        public int Minimum { get { return minimum; } set { minimum = value; this.value = Math.Max(minimum, this.value); Invalidate(); } }
        public int Maximum { get { return maximum; } set { maximum = Math.Max(minimum + 1, value); this.value = Math.Min(maximum, this.value); Invalidate(); } }
        public int Value { get { return value; } set { int next = Math.Max(minimum, Math.Min(maximum, value)); if (next == this.value) return; this.value = next; Invalidate(); } }
        public ValueSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true; Cursor = Cursors.Hand; Height = 34;
        }
        RectangleF Track { get { return new RectangleF(10, Height / 2f - 3, Math.Max(1, Width - 20), 6); } }
        float Ratio(int v) { return (v - minimum) / (float)(maximum - minimum); }
        void FromUser(int next) { int old = value; Value = next; if (value != old && ValueChanged != null) ValueChanged(this, EventArgs.Empty); }
        int FromX(int x) { RectangleF track = Track; return minimum + (int)Math.Round((x - track.X) / track.Width * (maximum - minimum)); }
        protected override void OnMouseDown(MouseEventArgs args) { Focus(); dragging = true; FromUser(FromX(args.X)); base.OnMouseDown(args); }
        protected override void OnMouseMove(MouseEventArgs args) { if (dragging) FromUser(FromX(args.X)); base.OnMouseMove(args); }
        protected override void OnMouseUp(MouseEventArgs args) { dragging = false; base.OnMouseUp(args); }
        protected override void OnMouseEnter(EventArgs args) { hovered = true; Invalidate(); base.OnMouseEnter(args); }
        protected override void OnMouseLeave(EventArgs args) { hovered = false; Invalidate(); base.OnMouseLeave(args); }
        protected override void OnMouseWheel(MouseEventArgs args) { FromUser(value + (args.Delta > 0 ? Step : -Step)); base.OnMouseWheel(args); }
        protected override void OnGotFocus(EventArgs args) { Invalidate(); base.OnGotFocus(args); }
        protected override void OnLostFocus(EventArgs args) { Invalidate(); base.OnLostFocus(args); }
        protected override bool IsInputKey(Keys key) { return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(key); }
        protected override void OnKeyDown(KeyEventArgs args)
        {
            if (args.KeyCode == Keys.Left || args.KeyCode == Keys.Down) FromUser(value - Step);
            else if (args.KeyCode == Keys.Right || args.KeyCode == Keys.Up) FromUser(value + Step);
            else if (args.KeyCode == Keys.PageDown) FromUser(value - Step * 2);
            else if (args.KeyCode == Keys.PageUp) FromUser(value + Step * 2);
            else if (args.KeyCode == Keys.Home) FromUser(minimum);
            else if (args.KeyCode == Keys.End) FromUser(maximum);
            base.OnKeyDown(args);
        }
        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics g = args.Graphics; g.Clear(Ui.Outer(this)); g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF track = Track;
            using (GraphicsPath path = Ui.Round(track, 3)) using (Brush brush = new SolidBrush(Color.FromArgb(38,50,68))) g.FillPath(brush, path);
            float x = track.X + track.Width * Ratio(value);
            if (x > track.X + 1)
                using (GraphicsPath path = Ui.Round(new RectangleF(track.X, track.Y, x - track.X, track.Height), 3))
                using (Brush brush = new LinearGradientBrush(new RectangleF(track.X - 1, track.Y, track.Width + 2, track.Height), Ui.Mix(fill, Ui.Canvas, .25f), fill, LinearGradientMode.Horizontal))
                    g.FillPath(brush, path);
            if (Marker > minimum && Marker < maximum)
            {
                float mx = track.X + track.Width * Ratio(Marker);
                using (Pen tick = new Pen(Color.FromArgb(150, Ui.Ink), 2)) g.DrawLine(tick, mx, track.Y - 6, mx, track.Bottom + 6);
            }
            float cy = Height / 2f, radius = hovered || dragging ? 9.5f : 8.5f;
            if (Focused) using (Brush glow = new SolidBrush(Color.FromArgb(60, fill))) g.FillEllipse(glow, x - radius - 5, cy - radius - 5, (radius + 5) * 2, (radius + 5) * 2);
            using (Brush thumb = new SolidBrush(Ui.Ink)) g.FillEllipse(thumb, x - radius, cy - radius, radius * 2, radius * 2);
            using (Pen ring = new Pen(fill, 2.4f)) g.DrawEllipse(ring, x - radius + 1.2f, cy - radius + 1.2f, radius * 2 - 2.4f, radius * 2 - 2.4f);
        }
    }

    // One monitor: name, live percentage, slider and presets. Writes are debounced and run off the UI thread.
    sealed class BrightnessCard : RoundPanel
    {
        readonly DisplayTarget target;
        readonly ValueSlider slider;
        readonly Label value, note;
        readonly System.Windows.Forms.Timer apply = new System.Windows.Forms.Timer { Interval = 150 };
        readonly bool preview;
        int pending = -1;
        bool working;
        public event Action<BrightnessCard, int> UserBrightnessChanged;
        public DisplayTarget Target { get { return target; } }
        public int CurrentPercent { get { return slider.Value; } }
        public BrightnessCard(DisplayTarget target, bool preview)
        {
            this.target = target; this.preview = preview; Padding = new Padding(22,16,22,14);
            note = new Label { Dock = DockStyle.Fill, ForeColor = Ui.Faint, Font = new Font(Ui.TextFont, 9), Text = "", Padding = new Padding(0,6,0,0) };
            TableLayoutPanel presets = new TableLayoutPanel { Dock = DockStyle.Top, Height = 36, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
            int[] levels = { 25, 50, 75, 100 };
            for (int i = 0; i < 4; i++)
            {
                int level = levels[i];
                presets.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
                DashboardButton button = new DashboardButton { Kind = ButtonKind.Secondary, Text = level + "%", Font = new Font(Ui.TextFont, 9.5f), Dock = DockStyle.Fill, Margin = new Padding(i == 0 ? 0 : 4, 0, i == 3 ? 0 : 4, 0) };
                button.Click += delegate { SetFromUser(level, true); };
                presets.Controls.Add(button, i, 0);
            }
            presets.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            slider = new ValueSlider { Dock = DockStyle.Top, Value = target.Percent };
            slider.ValueChanged += delegate { SetFromUser(slider.Value, true); };
            Panel gap = new Panel { Dock = DockStyle.Top, Height = 8 };
            value = new Label { Dock = DockStyle.Top, Height = 50, Text = target.Percent + "%", Font = Ui.Numbers(24), ForeColor = Ui.Ink, TextAlign = ContentAlignment.MiddleLeft };
            Panel head = new Panel { Dock = DockStyle.Top, Height = 28 };
            Font icons = Ui.Icons(13);
            head.Controls.Add(new Label { Text = target.Name, Dock = DockStyle.Fill, Padding = new Padding(0, 0, 6, 0), Font = new Font(Ui.TextFont, 12, FontStyle.Bold), ForeColor = Ui.Ink, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true });
            head.Controls.Add(new Label { Text = target.Kind, Dock = DockStyle.Right, Width = 90, ForeColor = Ui.Muted, Font = new Font(Ui.TextFont, 9), TextAlign = ContentAlignment.MiddleRight });
            if (icons != null) head.Controls.Add(new Label { Text = target.Internal ? "" : "", Font = icons, ForeColor = Ui.Warn, Dock = DockStyle.Left, Width = 30, TextAlign = ContentAlignment.MiddleLeft });
            Controls.Add(note); Controls.Add(presets); Controls.Add(gap); Controls.Add(slider); Controls.Add(value); Controls.Add(head);
            apply.Tick += delegate { apply.Stop(); Push(); };
        }
        public void SetFromUser(int percent, bool notifySync)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            slider.Value = percent;
            Request(percent);
            if (notifySync && UserBrightnessChanged != null) UserBrightnessChanged(this, percent);
        }
        public void SyncExternalValue(int percent)
        {
            if (working || pending >= 0 || apply.Enabled) return;
            percent = Math.Max(0, Math.Min(100, percent));
            if (slider.Value != percent) { slider.Value = percent; value.Text = percent + "%"; }
        }
        void Request(int percent) { pending = percent; value.Text = percent + "%"; apply.Stop(); apply.Start(); }
        async void Push()
        {
            if (working || pending < 0) return;
            int percent = pending; pending = -1; working = true; string failure = null;
            try { if (!preview) await Task.Run(delegate { target.SetPercent(percent); }); }
            catch (Exception error) { failure = error.Message; }
            working = false;
            if (IsDisposed) return;
            note.Text = failure ?? ""; note.ForeColor = failure == null ? Ui.Faint : Ui.Danger;
            if (pending >= 0) Push();
        }
        protected override void Dispose(bool disposing) { if (disposing) { apply.Stop(); apply.Dispose(); } base.Dispose(disposing); }
    }

    // Fixed values for --render-display; never touches real screens.
    sealed class PreviewDisplay : DisplayTarget
    {
        public PreviewDisplay(string name, string kind, bool isInternal, int current) { Name = name; Kind = kind; Internal = isInternal; Minimum = 0; Maximum = 100; Current = current; }
        public override void SetPercent(int percent) { Current = percent; }
    }

    sealed class QuietWindow : Form
    {
        static readonly Color Canvas = Ui.Canvas, Surface = Ui.Surface, Muted = Ui.Muted, Ink = Ui.Ink, Accent = Ui.Accent;
        readonly bool preview, startInTray;
        readonly string previewScene;
        int previewRunning;
        static readonly string logFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VictusControlCenter","紀錄.txt");
        readonly AppSettings settings;
        readonly Panel[] pages = new Panel[5];
        readonly DashboardButton[] navigation = new DashboardButton[5];
        readonly List<DisplayTarget> displays = new List<DisplayTarget>();
        readonly List<BrightnessCard> brightnessCards = new List<BrightnessCard>();
        Panel displayHost;
        Label displayNote;
        DashboardButton rescan, syncToggle, closeToTrayToggle, autoStartToggle;
        bool displaysLoaded, scanning;
        readonly List<Button> autoButtons = new List<Button>();
        // Home page: one sentence, three choices, one line of numbers.
        readonly RoundPanel hero;
        readonly Label headline, detail, homeNumbers;
        readonly ModeCard quietCard, autoCard, boostCard;
        readonly Panel footer;
        Feeling feeling = Feeling.Neutral;
        readonly DashboardButton[] presetButtons = new DashboardButton[3];
        int selectedLevel = FanLevels.Quiet;
        ValueSlider speedSlider; Label speedValue, speedZone, speedNote; DashboardButton applySpeed;
        QuietCurveChart curveChart;
        readonly List<string> events = new List<string>();
        readonly Label title, subtitle, connection, fan1, fan2, zone, gpu, load, controlMode, controlTimer, status, refreshed;
        readonly Button admin;
        readonly MeterBar zoneBar, gpuBar;
        readonly FanHistory history;
        readonly TextBox eventLog;
        readonly System.Windows.Forms.Timer timer;
        readonly NotifyIcon tray;
        public ContextMenuStrip TrayMenu { get; private set; }
        ToolStripMenuItem trayHeader, trayQuiet, trayBalanced, trayBoost, trayAuto;
        Icon dynamicTrayIcon;

        static Color ToneOf(Feeling feeling)
        {
            switch (feeling)
            {
                case Feeling.Calm: return Ui.Accent;
                case Feeling.Warm: case Feeling.Loud: return Ui.Warn;
                case Feeling.Hot: return Ui.Hot;
                case Feeling.Working: return Ui.Sky;
                case Feeling.Problem: return Ui.Danger;
                default: return Ui.Muted;
            }
        }
        static string GlyphOf(Feeling feeling)
        {
            switch (feeling)
            {
                case Feeling.Calm: return "\uE73E";
                case Feeling.Warm: case Feeling.Hot: return "\uE9CA";
                case Feeling.Loud: return "\uE945";
                case Feeling.Working: return "\uE895";
                case Feeling.Problem: return "\uE7BA";
                default: return "\uE946";
            }
        }

        // Header line and check marks follow the live state each time the menu opens.
        public void RefreshTrayMenu()
        {
            bool connected = preview || Program.IsAdmin();
            CoolingMode mode = session == null ? (preview ? CoolingMode.Quiet : CoolingMode.Automatic) : session.Mode;
            int target = session == null ? (preview ? FanLevels.Quiet : 0) : session.TargetLevel;
            int running = session == null ? target : session.Level;
            FanSample data = session == null ? (preview ? new FanSample(58, 47, 12, 8, 18, 18) : null) : session.Latest;
            bool manual = mode == CoolingMode.Quiet, waiting = session != null && session.WaitingToResume;
            PlainStatus plain = PlainStatus.Describe(connected, data, mode, target, running, waiting, "");
            TrayRow head = (TrayRow)trayHeader.Tag;
            head.Subtitle = plain.Headline + (connected && data != null && data.Valid ? " · 主機 " + Words.Degrees(data.ZoneC) : "");
            head.Tone = ToneOf(plain.Feeling);
            trayQuiet.Checked = waiting || (manual && target == FanLevels.Quiet);
            trayBalanced.Checked = manual && target == 25;
            trayBoost.Checked = manual && FanLevels.IsBoost(target);
            trayAuto.Checked = mode == CoolingMode.Automatic && connected && !waiting;
            foreach (ToolStripMenuItem item in new[] { trayQuiet, trayBalanced, trayBoost }) item.Enabled = connected && !acting && mode != CoolingMode.RecoveryFailed;
            trayAuto.Enabled = connected && !acting;
        }
        HpQuietDevice device;
        ProcessRecoveryGuard guard;
        QuietSession session;
        // busy: any hardware call is running, polls included. acting: the user asked for something and it is not done yet.
        bool busy, acting, allowClose, closePending, forceExit, trayHintShown, pollError;
        Action queued;
        DateTime errorAt;
        string error = "", loggedStatus = "";
        int tickCount;

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr window, string app, string list);
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

        const int HOTKEY_QUIET = 9001, HOTKEY_BRIGHT_UP = 9002, HOTKEY_BRIGHT_DOWN = 9003;
        const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_NOREPEAT = 0x4000;
        const int WM_DISPLAYCHANGE = 0x007E, WM_HOTKEY = 0x0312;

        protected override void OnHandleCreated(EventArgs args)
        {
            base.OnHandleCreated(args);
            try
            {
                int on = 1; DwmSetWindowAttribute(Handle, 20, ref on, 4);
                int caption = Ui.Sidebar.R | (Ui.Sidebar.G << 8) | (Ui.Sidebar.B << 16);
                DwmSetWindowAttribute(Handle, 35, ref caption, 4);
            }
            catch (Exception) { }
            if (!preview)
            {
                try
                {
                    RegisterHotKey(Handle, HOTKEY_QUIET, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.Q);
                    RegisterHotKey(Handle, HOTKEY_BRIGHT_UP, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.Up);
                    RegisterHotKey(Handle, HOTKEY_BRIGHT_DOWN, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.Down);
                }
                catch (Exception) { }
            }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (preview) return;
            if (m.Msg == WM_DISPLAYCHANGE && displaysLoaded && !scanning)
            {
                BeginInvoke(new Action(async delegate { await ScanDisplays(); }));
            }
            else if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_QUIET && session != null)
                {
                    BeginInvoke(new Action(async delegate
                    {
                        if (session.Mode == CoolingMode.Quiet) await ChooseAutomatic("已用快捷鍵改成自動。");
                        else await Choose(Math.Max(FanLevels.Minimum, Math.Min(FanLevels.LowCeiling, settings.SelectedLevel)));
                    }));
                }
                else if (id == HOTKEY_BRIGHT_UP || id == HOTKEY_BRIGHT_DOWN)
                {
                    int delta = id == HOTKEY_BRIGHT_UP ? 10 : -10;
                    BeginInvoke(new Action(async delegate { await StepAllBrightness(delta); }));
                }
            }
        }

        public QuietWindow(bool preview, string scene = "quiet", bool startInTray = false)
        {
            this.preview = preview; previewScene = scene; this.startInTray = startInTray;
            settings = preview ? new AppSettings() : AppSettings.Load();
            selectedLevel = settings.SelectedLevel;

            Text = "Victus 控制中心"; Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); ClientSize = new Size(1080,700); MinimumSize = new Size(960,690);
            StartPosition = FormStartPosition.CenterScreen; AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font(Ui.TextFont,10); BackColor = Canvas; ForeColor = Ink;

            // System Tray Icon & Quick Context Menu
            ContextMenuStrip trayMenu = new ContextMenuStrip();
            TrayMenuRenderer.AppIcon = Icon; TrayMenuRenderer.Style(trayMenu);
            trayHeader = new ToolStripMenuItem("Victus 控制中心") { AutoSize = false, Size = new Size(300, 58), Tag = new TrayRow { Header = true } };
            trayHeader.Click += delegate { RestoreFromTray(); };
            trayMenu.Items.Add(trayHeader);
            trayMenu.Items.Add(TrayMenuRenderer.Row("開啟控制中心", "\uE8A7", delegate { RestoreFromTray(); }));
            trayMenu.Items.Add(TrayMenuRenderer.Line());
            trayQuiet = TrayMenuRenderer.Row(Words.Quiet, "\uE708", async delegate { await Choose(FanLevels.Quiet); }, Words.Rpm(FanLevels.Quiet));
            trayBalanced = TrayMenuRenderer.Row("安靜，涼一點", "\uE9E9", async delegate { await Choose(25); }, Words.Rpm(25));
            trayAuto = TrayMenuRenderer.Row(Words.Auto, "\uE72C", async delegate { await ChooseAutomatic("已從右下角選單改成自動。"); }, "筆電決定");
            trayBoost = TrayMenuRenderer.Row(Words.Boost, "\uE945", async delegate { await Choose(FanLevels.Maximum); }, Words.Rpm(FanLevels.Maximum));
            trayMenu.Items.AddRange(new ToolStripItem[] { trayQuiet, trayBalanced, trayAuto, trayBoost, TrayMenuRenderer.Line() });
            ToolStripMenuItem brightMenu = TrayMenuRenderer.Row("全部螢幕亮度", "", null);
            TrayMenuRenderer.Style(brightMenu.DropDown, 170);
            foreach (int pct in new int[] { 25, 50, 75, 100 })
            {
                int targetPct = pct;
                ToolStripMenuItem level = TrayMenuRenderer.Row(targetPct + "%", pct <= 50 ? "" : "", async delegate { await ApplySceneBrightness(targetPct, targetPct); });
                level.Size = new Size(170, 36); brightMenu.DropDownItems.Add(level);
            }
            trayMenu.Items.Add(brightMenu);
            trayMenu.Items.Add(TrayMenuRenderer.Line());
            trayMenu.Items.Add(TrayMenuRenderer.Row("結束程式", "\uE7E8", delegate { forceExit = true; Close(); }, "風扇交回筆電", Ui.Danger));
            trayMenu.Opening += delegate { RefreshTrayMenu(); };
            TrayMenu = trayMenu;

            tray = new NotifyIcon { Icon = Icon, Text = "Victus 控制中心", Visible = !preview, ContextMenuStrip = trayMenu };
            tray.DoubleClick += delegate { RestoreFromTray(); };

            // Sidebar: logo, navigation and device identity.
            Panel side = new Panel { Dock = DockStyle.Left, Width = 196, BackColor = Ui.Sidebar };
            side.Paint += delegate(object sender, PaintEventArgs args)
            {
                using (Pen line = new Pen(Color.FromArgb(28,37,51))) args.Graphics.DrawLine(line, side.Width - 1, 0, side.Width - 1, side.Height);
                args.Graphics.SmoothingMode = SmoothingMode.AntiAlias; args.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                if (Icon != null) using (Icon large = new Icon(Icon, 48, 48)) using (Bitmap picture = large.ToBitmap()) args.Graphics.DrawImage(picture, new Rectangle(19, 25, 42, 42));
            };
            Label brand = LabelAt("VICTUS",70,24,120,28,15,Ink); brand.Font = new Font("Bahnschrift SemiBold", 16); side.Controls.Add(brand);
            side.Controls.Add(LabelAt("控制中心",71,50,120,20,9,Muted));
            string[] names = { "首頁", "調整轉速", "設定與紀錄", "螢幕亮度", "詳細數字" };
            string[] glyphs = { "\uE80F", "\uE9E9", "\uE713", "\uE706", "\uE9D2" };
            int[] order = { 0, 1, 3, 4, 2 };
            for (int i=0; i<order.Length; i++)
            {
                int page = order[i];
                DashboardButton button = new DashboardButton { Kind = ButtonKind.Nav, Text = names[page], Glyph = glyphs[page], Font = new Font(Ui.TextFont, 10.5f), TextAlign = ContentAlignment.MiddleLeft, Location = new Point(12, 104 + i*52), Size = new Size(172, 44) };
                button.Click += delegate { ShowPage(page); }; navigation[page]=button; side.Controls.Add(button);
            }
            RoundPanel identity = new RoundPanel { Dock = DockStyle.Bottom, Height = 104, BackColor = Color.FromArgb(19,27,39), BorderColor = Color.FromArgb(30,40,55), Padding = new Padding(14,10,6,8) };
            identity.Controls.Add(new Label { Text = "安靜／自動\r\nCtrl + Alt + Q\r\n螢幕亮度\r\nCtrl + Alt + ↑ ↓", Dock = DockStyle.Fill, ForeColor = Muted, Font = new Font(Ui.TextFont, 9f) });
            identity.Controls.Add(new Label { Text = "快捷鍵", Dock = DockStyle.Top, Height = 22, ForeColor = Ink, Font = new Font(Ui.TextFont, 9.5f, FontStyle.Bold) });
            Panel identityHost = new Panel { Dock = DockStyle.Bottom, Height = 136, Padding = new Padding(12,0,12,16) };
            identityHost.Controls.Add(identity); identity.Dock = DockStyle.Fill; side.Controls.Add(identityHost);
            Controls.Add(side);

            Panel main = new Panel { Dock = DockStyle.Fill, Padding = new Padding(28,22,28,16) };
            Controls.Add(main); main.BringToFront();
            Panel header = new Panel { Dock = DockStyle.Top, Height = 84 };
            title = LabelAt("首頁",0,0,520,42,21,Ink); title.Font = new Font(Ui.TextFont, 21, FontStyle.Bold);
            subtitle = LabelAt("",2,46,460,26,10,Muted);
            connection = LabelAt("",0,0,260,24,9,Muted); connection.TextAlign = ContentAlignment.MiddleRight;
            admin = new DashboardButton { Kind = ButtonKind.Primary, Text = "允許控制風扇", Glyph = "\uEA18", Font = new Font(Ui.TextFont, 10), Size = new Size(190,38) };
            DashboardButton hideTrayBtn = new DashboardButton { Kind = ButtonKind.Secondary, Text = "縮到右下角", Glyph = "\uE921", Font = new Font(Ui.TextFont, 9.5f), Size = new Size(154, 34) };
            hideTrayBtn.Click += delegate { MinimizeToTray(); };
            header.Controls.AddRange(new Control[] { title,subtitle,connection,admin,hideTrayBtn });
            EventHandler placeHeader = delegate
            {
                connection.Location = new Point(header.Width-264,2);
                admin.Location = new Point(header.Width-190,32);
                hideTrayBtn.Location = new Point(header.Width - (admin.Visible ? 352 : 154), 34);
            };
            header.Resize += placeHeader; admin.VisibleChanged += placeHeader;

            footer = new Panel { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(0,10,0,0) };
            RoundPanel statusCard = new RoundPanel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(17,24,35), BorderColor = Color.FromArgb(30,40,55), Padding = new Padding(44,6,14,4) };
            statusCard.Paint += delegate(object sender, PaintEventArgs args)
            {
                Font icons = Ui.Icons(12); if (icons == null) return;
                TextRenderer.DrawText(args.Graphics, "", icons, new Rectangle(14,0,24,statusCard.Height), Muted, TextFormatFlags.VerticalCenter|TextFormatFlags.Left);
                icons.Dispose();
            };
            status = new Label { Text = "打開這個視窗不會改變風扇。", Dock = DockStyle.Fill, ForeColor = Muted, Font = new Font(Ui.TextFont, 9.5f), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            statusCard.Controls.Add(status); footer.Controls.Add(statusCard);
            Panel host = new Panel { Dock = DockStyle.Fill };
            main.Controls.Add(host); main.Controls.Add(footer); main.Controls.Add(header);
            for(int i=0;i<pages.Length;i++) { pages[i]=new Panel { Dock=DockStyle.Fill }; host.Controls.Add(pages[i]); }
            BuildDisplayPage(pages[3]);

            // Home: is it quiet, is it hot, and the three choices.
            hero=new RoundPanel { Dock=DockStyle.Fill, Radius=16 };
            headline=new Label { Font=new Font(Ui.TextFont,27,FontStyle.Bold), ForeColor=Ink, TextAlign=ContentAlignment.BottomLeft, AutoEllipsis=true };
            detail=new Label { Font=new Font(Ui.TextFont,13), ForeColor=Muted, TextAlign=ContentAlignment.TopLeft };
            hero.Controls.Add(headline); hero.Controls.Add(detail);
            hero.Resize+=delegate
            {
                float s=DeviceDpi/96f; int left=(int)(186*s), width=Math.Max(10,hero.Width-left-(int)(24*s)), middle=hero.Height/2;
                headline.Bounds=new Rectangle(left,middle-(int)(64*s),width,(int)(62*s));
                detail.Bounds=new Rectangle(left+(int)(4*s),middle+(int)(6*s),width,(int)(78*s));
            };
            hero.Paint+=delegate(object sender,PaintEventArgs args)
            {
                Graphics g=args.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias; float s=g.DpiX/96f; Color tone=ToneOf(feeling);
                int size=(int)(116*s), x=(int)(38*s), y=(hero.Height-size)/2;
                using(Brush halo=new SolidBrush(Color.FromArgb(38,tone)))g.FillEllipse(halo,x,y,size,size);
                using(Pen ring=new Pen(Color.FromArgb(150,tone),2f*s))g.DrawEllipse(ring,x,y,size,size);
                Font icons=Ui.Icons(42); if(icons==null)return;
                TextRenderer.DrawText(g,GlyphOf(feeling),icons,new Rectangle(x,y,size,size),tone,TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter|TextFormatFlags.NoPadding);
                icons.Dispose();
            };
            quietCard=new ModeCard { Text=Words.Quiet, Glyph="\uE708", Tone=Ui.Accent, Margin=new Padding(0,0,7,0) };
            quietCard.Click+=async delegate { await Choose(FanLevels.Quiet); };
            autoCard=new ModeCard { Text=Words.Auto, Glyph="\uE72C", Tone=Ui.Sky, Margin=new Padding(7,0,7,0), Caption="筆電自己決定轉速，可能較吵。" };
            autoCard.Click+=async delegate { await ChooseAutomatic("已改成自動，風扇交回筆電。"); };
            boostCard=new ModeCard { Text=Words.Boost, Glyph="\uE945", Tone=Ui.Warn, Margin=new Padding(7,0,0,0), Caption="很熱或玩遊戲時用，聲音比較大。" };
            boostCard.Click+=async delegate { await Choose(FanLevels.Maximum); };
            TableLayoutPanel choices=Grid(3); choices.Dock=DockStyle.Bottom; choices.Height=190; choices.Padding=new Padding(0,14,0,0);
            choices.Controls.Add(quietCard,0,0); choices.Controls.Add(autoCard,1,0); choices.Controls.Add(boostCard,2,0);
            Panel numbersHost=new Panel { Dock=DockStyle.Bottom, Height=72, Padding=new Padding(0,14,0,0) };
            RoundPanel numbers=new RoundPanel { Dock=DockStyle.Fill, Padding=new Padding(22,10,12,10) };
            homeNumbers=new Label { Dock=DockStyle.Fill, Font=new Font(Ui.TextFont,11), ForeColor=Ink, TextAlign=ContentAlignment.MiddleLeft };
            DashboardButton more=new DashboardButton { Kind=ButtonKind.Secondary, Text="看詳細數字", Glyph="\uE9D2", Font=new Font(Ui.TextFont,9.5f), Dock=DockStyle.Right, Width=138 };
            more.Click+=delegate { ShowPage(4); };
            numbers.Controls.Add(homeNumbers); numbers.Controls.Add(more); numbersHost.Controls.Add(numbers);
            pages[0].Controls.Add(hero); pages[0].Controls.Add(choices); pages[0].Controls.Add(numbersHost);

            // Second layer: every number and the history chart.
            TableLayoutPanel cards = Grid(4); cards.Dock=DockStyle.Top; cards.Height=126;
            fan1=Metric(cards,0,"風扇 1","轉／分鐘 · 約略值",Accent,null);
            fan2=Metric(cards,1,"風扇 2","轉／分鐘 · 約略值",Ui.Violet,null);
            zoneBar=new MeterBar { Maximum=FanLevels.HandBackZone, ThresholdColours=true };
            gpuBar=new MeterBar { Maximum=FanLevels.HandBackGpu, ThresholdColours=true };
            zone=Metric(cards,2,"主機溫度","°C · 上限 "+FanLevels.HandBackZone+"°C",Ink,zoneBar);
            gpu=Metric(cards,3,"顯示卡溫度","°C · 上限 "+FanLevels.HandBackGpu+"°C",Ink,gpuBar);
            Panel summary = new Panel { Dock=DockStyle.Top, Height=38 };
            load=LabelAt("",2,10,520,24,10,Muted);
            refreshed=LabelAt("還沒有資料",0,10,240,24,9.5f,Ui.Faint); refreshed.TextAlign=ContentAlignment.MiddleRight;
            summary.Controls.AddRange(new Control[]{load,refreshed}); summary.Resize+=delegate{refreshed.Location=new Point(summary.Width-240,10);};
            Label meaning=new Label { Dock=DockStyle.Bottom, Height=26, ForeColor=Ui.Faint, Font=new Font(Ui.TextFont,9.5f), TextAlign=ContentAlignment.MiddleLeft,
                Text="轉速是約略值。主機溫度來自機身裡的感應器，不是處理器核心的溫度。" };
            history=new FanHistory { Dock=DockStyle.Fill, WindowSeconds = settings.HistoryWindowSeconds };
            history.WindowChanged += delegate { settings.HistoryWindowSeconds = history.WindowSeconds; if (!preview) settings.Save(); };
            pages[4].Controls.Add(history); pages[4].Controls.Add(meaning); pages[4].Controls.Add(summary); pages[4].Controls.Add(cards);

            // Controls: manual speed tile, visual quiet curve chart, and preset selector.
            RoundPanel modeHead=new RoundPanel { Dock=DockStyle.Top,Height=84,Padding=new Padding(22,0,22,14) };
            modeHead.Controls.Add(LabelAt("現在",22,12,300,20,9.5f,Ui.Faint));
            controlMode=LabelAt("",20,32,460,38,16.5f,Ink); controlMode.Font=new Font(Ui.TextFont,16.5f,FontStyle.Bold);
            controlTimer=LabelAt("",0,40,300,24,9.5f,Muted); controlTimer.TextAlign=ContentAlignment.MiddleRight;
            modeHead.Controls.AddRange(new Control[]{controlMode,controlTimer});
            modeHead.Resize+=delegate{controlTimer.Location=new Point(modeHead.Width-322,40);};

            TableLayoutPanel modeTiles=Grid(2); modeTiles.Dock=DockStyle.Top; modeTiles.Height=264; modeTiles.Padding=new Padding(0,12,0,0);
            modeTiles.ColumnStyles[0].Width=60; modeTiles.ColumnStyles[1].Width=40;
            Panel speedTile=SpeedTile(); speedTile.Margin=new Padding(0,0,7,0); modeTiles.Controls.Add(speedTile,0,0);
            Panel autoTile=ModeTile("\uE72C","不想自己選",Words.Auto,"轉速由筆電自己決定。改成自動後會一直維持，直到你再選別的。",Ink,AutoButton());
            autoTile.Margin=new Padding(7,0,0,0); modeTiles.Controls.Add(autoTile,1,0);

            Panel conditionHost=new Panel { Dock=DockStyle.Fill,Padding=new Padding(0,12,0,0) };
            RoundPanel curveCard=new RoundPanel { Dock=DockStyle.Fill,Padding=new Padding(20,12,20,12) };
            Panel curveHead = new Panel { Dock = DockStyle.Top, Height = 30 };
            curveHead.Controls.Add(new Label { Text = "安靜時變熱會怎麼加快", Dock = DockStyle.Fill, ForeColor = Ink, Font = new Font(Ui.TextFont, 10.5f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft });
            CurvePreset[] allPresets = { CurvePreset.Silent, CurvePreset.Balanced, CurvePreset.Cool };
            for (int i = 2; i >= 0; i--)
            {
                CurvePreset p = allPresets[i];
                DashboardButton pb = new DashboardButton
                {
                    Kind = ButtonKind.Pill, Text = FanLevels.PresetName(p), Selected = settings.Preset == p,
                    Font = new Font(Ui.TextFont, 9f), Dock = DockStyle.Right, Width = 78
                };
                int idx = i;
                pb.Click += delegate
                {
                    settings.Preset = p;
                    for (int k = 0; k < 3; k++) presetButtons[k].Selected = k == idx;
                    if (session != null) session.Preset = p;
                    if (!preview) settings.Save();
                    UpdateView(false);
                };
                presetButtons[i] = pb;
                curveHead.Controls.Add(pb);
                if (i > 0) curveHead.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 6 });
            }
            curveChart = new QuietCurveChart { Dock = DockStyle.Fill, Preset = settings.Preset, BaseLevel = selectedLevel };
            curveCard.Controls.Add(curveChart);
            curveCard.Controls.Add(curveHead);
            conditionHost.Controls.Add(curveCard);
            pages[1].Controls.Add(conditionHost); pages[1].Controls.Add(modeTiles); pages[1].Controls.Add(modeHead);

            // When the fans go back to the laptop, startup/background switches, and the activity log.
            TableLayoutPanel protection=Grid(2); protection.Dock=DockStyle.Fill;
            RoundPanel rulesCard=new RoundPanel { Dock=DockStyle.Fill,Margin=new Padding(0,0,7,0),Padding=new Padding(22,16,20,14) };
            Panel toggleBox = new Panel { Dock = DockStyle.Bottom, Height = 84, Padding = new Padding(0, 6, 0, 0) };
            closeToTrayToggle = new DashboardButton
            {
                Kind = ButtonKind.Secondary, Selected = settings.CloseToTray, Dock = DockStyle.Top, Height = 36,
                Glyph = "\uE73F", Font = new Font(Ui.TextFont, 9.5f), TextAlign = ContentAlignment.MiddleLeft,
                Text = KeepRunningText()
            };
            closeToTrayToggle.Click += delegate
            {
                settings.CloseToTray = !settings.CloseToTray;
                closeToTrayToggle.Selected = settings.CloseToTray;
                closeToTrayToggle.Text = KeepRunningText();
                if (!preview) settings.Save();
            };
            bool taskOn = !preview && AutoStartTask.IsEnabled();
            autoStartToggle = new DashboardButton
            {
                Kind = ButtonKind.Secondary, Selected = taskOn, Dock = DockStyle.Bottom, Height = 36,
                Glyph = "\uE7E8", Font = new Font(Ui.TextFont, 9.5f), TextAlign = ContentAlignment.MiddleLeft,
                Text = AutoStartText(taskOn)
            };
            autoStartToggle.Click += delegate
            {
                if (preview) return;
                try
                {
                    bool next = !AutoStartTask.IsEnabled();
                    AutoStartTask.SetEnabled(next, Application.ExecutablePath);
                    settings.AutoStartConfigured = true;
                    settings.Save();
                    bool nowOn = AutoStartTask.IsEnabled();
                    autoStartToggle.Selected = nowOn;
                    autoStartToggle.Text = AutoStartText(nowOn);
                    Log(nowOn ? "已開啟：開機時自動在背景啟動。" : "已關閉：開機時自動在背景啟動。");
                }
                catch (Exception ex) { error = ex.Message; UpdateView(false); }
            };
            toggleBox.Controls.Add(closeToTrayToggle);
            toggleBox.Controls.Add(autoStartToggle);
            rulesCard.Controls.Add(toggleBox);

            string[] restore={"主機達 "+FanLevels.HandBackZone+"°C，或顯示卡達 "+FanLevels.HandBackGpu+"°C","讀不到溫度或風扇資料","每 5 分鐘確認時仍太熱（"+FanLevels.StartZone+"°C／"+FanLevels.StartGpu+"°C）","電腦睡眠前（醒來後會接著用）","你選「自動」，或結束程式"};
            Label backup=new Label { Dock=DockStyle.Top,Height=74,ForeColor=Muted,Text="還沒到上限時，風扇看最近一分半鐘的平均溫度稍微加快（2200～3200 轉），降溫滿一分鐘才慢下來。因為太熱交回筆電後，主機降到 "+FanLevels.ResumeZone+"°C、顯示卡降到 "+FanLevels.ResumeGpu+"°C 以下就會回到安靜。",TextAlign=ContentAlignment.MiddleLeft,Font=new Font(Ui.TextFont,9.5f) };
            rulesCard.Controls.Add(backup);
            for(int i=restore.Length-1;i>=0;i--) rulesCard.Controls.Add(RuleRow(restore[i]));
            rulesCard.Controls.Add(CardTitle("\uEA18","什麼時候會把風扇交回筆電"));

            RoundPanel logs=new RoundPanel { Dock=DockStyle.Fill,Margin=new Padding(7,0,0,0),Padding=new Padding(22,16,14,14) };
            eventLog=new TextBox { Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,BackColor=Surface,ForeColor=Muted,Font=new Font(Ui.TextFont,9.5f) };
            eventLog.HandleCreated+=delegate{try{SetWindowTheme(eventLog.Handle,"DarkMode_Explorer",null);}catch(Exception){}};
            logs.Controls.Add(eventLog); logs.Controls.Add(CardTitle("\uE81C","這次打開後的紀錄"));
            protection.Controls.Add(rulesCard,0,0); protection.Controls.Add(logs,1,0); pages[2].Controls.Add(protection);

            admin.Click+=delegate { if(preview)return; try { ProcessStartInfo start=new ProcessStartInfo(Application.ExecutablePath); start.UseShellExecute=true; start.Verb="runas"; Process.Start(start); allowClose=true; Close(); } catch(Win32Exception failure) { SetError(failure.NativeErrorCode==1223?"你取消了 Windows 的確認，風扇沒有改變。":failure.Message,false); UpdateView(false); } };
            timer=new System.Windows.Forms.Timer { Interval=2000 };
            timer.Tick+=async delegate
            {
                if(!busy && session!=null) await Run(delegate{session.Poll();},false);
                tickCount++;
                if (!preview && displaysLoaded && !scanning && tickCount % 3 == 0) await RefreshExternalBrightness();
            };

            if (!preview) SystemEvents.PowerModeChanged += OnPowerModeChanged;

            Shown+=async delegate
            {
                Rectangle screen=Screen.FromControl(this).WorkingArea;
                if(Width>screen.Width || Height>screen.Height) { Size=new Size(Math.Min(Width,screen.Width),Math.Min(Height,screen.Height)); Location=screen.Location; }
                if(preview) { PaintPreview(); return; }
                TopMost = true; Activate(); TopMost = false;
                Log("控制中心已打開。");
                if(!Program.IsAdmin())
                {
                    if (!settings.AutoStartConfigured) { try { AutoStartTask.SetEnabled(true, Application.ExecutablePath); } catch (Exception) { } }
                    UpdateView(false);
                    if (this.startInTray) BeginInvoke(new Action(MinimizeToTray));
                    return;
                }
                bool repaired = false;
                await Run(delegate
                {
                    // Enable auto-start at logon (UAC-free) by default when running as Administrator for the first time
                    if (!settings.AutoStartConfigured)
                    {
                        try
                        {
                            AutoStartTask.SetEnabled(true, Application.ExecutablePath);
                            settings.AutoStartConfigured = true;
                            settings.Save();
                            bool nowOn = AutoStartTask.IsEnabled();
                            if (autoStartToggle != null && !IsDisposed)
                            {
                                BeginInvoke(new Action(delegate
                                {
                                    autoStartToggle.Selected = nowOn;
                                    autoStartToggle.Text = AutoStartText(nowOn);
                                }));
                            }
                        }
                        catch (Exception) { }
                    }
                    else { try { repaired = AutoStartTask.RepairIfOld(Application.ExecutablePath); } catch (Exception) { } }
                    device=new HpQuietDevice();
                    guard=new ProcessRecoveryGuard();
                    session=new QuietSession(device,guard,()=>HpQuietDevice.Seconds) { AutoQuiet = settings.AutoQuiet, Preset = settings.Preset };
                    session.Poll();
                    int startupLevel = Math.Max(FanLevels.Minimum, Math.Min(FanLevels.LowCeiling, settings.SelectedLevel));
                    if(session.Latest!=null && session.Latest.Valid && FanLevels.LowSpeedBlocker(session.Latest)==null)
                    {
                        try { session.Enable(startupLevel); } catch(Exception) { }
                    }
                });
                if (repaired) Log("已修正開機自動啟動：不再被放到低優先，也不會在三天後或拔掉電源時被關掉。");
                timer.Start();
                if (this.startInTray) BeginInvoke(new Action(MinimizeToTray));
            };
            Resize += delegate
            {
                if (!preview && WindowState == FormWindowState.Minimized && settings.CloseToTray) MinimizeToTray();
            };
            FormClosing+=async delegate(object sender,FormClosingEventArgs args)
            {
                if(allowClose || preview)return;
                // Close-to-tray when user clicks the window X button, unless forceExit was chosen
                if (!forceExit && args.CloseReason == CloseReason.UserClosing && settings.CloseToTray && Program.IsAdmin())
                {
                    args.Cancel = true;
                    MinimizeToTray();
                    return;
                }
                if(busy){args.Cancel=true;closePending=true;return;}
                if(session==null || !session.NeedsRecovery)return;
                args.Cancel=true;timer.Stop();
                await Run(delegate{session.Restore("風扇已交回筆電，可以關閉。");});
                if(!session.NeedsRecovery){allowClose=true;Close();}else timer.Start();
            };
            FormClosed+=delegate
            {
                if (!preview)
                {
                    SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                    try { UnregisterHotKey(Handle, HOTKEY_QUIET); UnregisterHotKey(Handle, HOTKEY_BRIGHT_UP); UnregisterHotKey(Handle, HOTKEY_BRIGHT_DOWN); } catch (Exception) { }
                }
                timer.Stop();timer.Dispose();
                if (tray != null) { tray.Visible = false; tray.Dispose(); }
                if (dynamicTrayIcon != null) { DestroyIcon(dynamicTrayIcon.Handle); dynamicTrayIcon.Dispose(); dynamicTrayIcon = null; }
                if(guard!=null)guard.Dispose();if(device!=null)device.Dispose();
                foreach(DisplayTarget display in displays)display.Dispose();displays.Clear();
            };
            ShowPage(0); UpdateView(false);
        }

        async void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (preview || session == null) return;
            if (e.Mode == PowerModes.Suspend)
            {
                timer.Stop();
                if (session.NeedsRecovery)
                {
                    await Run(delegate { session.Restore("電腦要睡眠了，風扇先交回筆電。", true); });
                }
            }
            else if (e.Mode == PowerModes.Resume)
            {
                Log("電腦醒來了，等溫度讀值穩定後繼續。");
                await Task.Delay(3000);
                if (IsDisposed) return;
                await Run(delegate
                {
                    session.Poll();
                    int resumeLevel = Math.Max(FanLevels.Minimum, Math.Min(FanLevels.LowCeiling, settings.SelectedLevel));
                    if (settings.AutoQuiet && !session.StayAutomatic && session.Latest != null && session.Latest.Valid && FanLevels.LowSpeedBlocker(session.Latest) == null)
                    {
                        try { session.Enable(resumeLevel); } catch (Exception) { }
                    }
                }, false);
                timer.Start();
                if (displaysLoaded) await ScanDisplays();
            }
        }

        void MinimizeToTray()
        {
            Hide();
            ShowInTaskbar = false;
            if (!trayHintShown && tray != null)
            {
                trayHintShown = true;
                tray.ShowBalloonTip(2500, "Victus 控制中心還在右下角", "雙擊圖示可以打開；按右鍵可以換風扇模式、調螢幕亮度。", ToolTipIcon.Info);
            }
        }

        void RestoreFromTray()
        {
            ShowInTaskbar = true;
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        void UpdateTrayBadge(FanSample data, CoolingMode state, int level, int running, string headline)
        {
            if (preview || tray == null) return;
            string tip = data == null ? "Victus 控制中心\r\n" + headline
                : headline + "\r\n主機 " + Words.Degrees(data.ZoneC) + "、顯示卡 " + Words.Degrees(data.GpuC) + "、風扇約 " + Words.Rpm(Math.Max(data.Fan1, data.Fan2));
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            tray.Text = tip;

            if (data == null || Double.IsNaN(data.ZoneC)) return;
            try
            {
                using (Bitmap bmp = new Bitmap(32, 32))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    Color bg = state == CoolingMode.Quiet ? (FanLevels.IsBoost(level) ? Color.FromArgb(140, 75, 12) : running > level ? Color.FromArgb(115, 78, 16) : Color.FromArgb(14, 74, 72)) : Color.FromArgb(28, 38, 54);
                    Color ring = state == CoolingMode.Quiet ? (FanLevels.IsBoost(level) ? Ui.Warn : running > level ? Ui.Warn : Ui.Accent) : Ui.Muted;
                    using (GraphicsPath box = Ui.Round(new RectangleF(1, 1, 30, 30), 7))
                    using (Brush fill = new SolidBrush(bg))
                    using (Pen pen = new Pen(ring, 2f))
                    { g.FillPath(fill, box); g.DrawPath(pen, box); }

                    string num = Math.Min(99, Math.Max(0, (int)Math.Round(data.ZoneC))).ToString("00");
                    using (Font f = new Font("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (Brush b = new SolidBrush(Ui.Ink))
                    {
                        SizeF sz = g.MeasureString(num, f);
                        g.DrawString(num, f, b, (32 - sz.Width) / 2f + 0.5f, 4);
                    }
                    string sub = state == CoolingMode.Quiet ? (running * 100 / 1000.0).ToString("0.0") + "k" : "AUTO";
                    using (Font sf = new Font("Segoe UI", 7.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (Brush sb = new SolidBrush(ring))
                    {
                        SizeF sz = g.MeasureString(sub, sf);
                        g.DrawString(sub, sf, sb, (32 - sz.Width) / 2f, 19);
                    }
                    IntPtr hIcon = bmp.GetHicon();
                    Icon nextIcon = System.Drawing.Icon.FromHandle(hIcon);
                    tray.Icon = nextIcon;
                    if (dynamicTrayIcon != null) { DestroyIcon(dynamicTrayIcon.Handle); dynamicTrayIcon.Dispose(); }
                    dynamicTrayIcon = nextIcon;
                }
            }
            catch (Exception) { }
        }

        Label LabelAt(string text,int x,int y,int width,int height,float size,Color color)
        { return new Label { Text=text,Location=new Point(x,y),Size=new Size(width,height),Font=new Font(Ui.TextFont,size),ForeColor=color }; }
        TableLayoutPanel Grid(int columns)
        {
            TableLayoutPanel table=new TableLayoutPanel{ColumnCount=columns,RowCount=1,Margin=Padding.Empty,Padding=Padding.Empty};
            for(int i=0;i<columns;i++)table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/columns));
            table.RowStyles.Add(new RowStyle(SizeType.Percent,100));return table;
        }
        Label Metric(TableLayoutPanel parent,int column,string name,string unit,Color color,MeterBar bar)
        {
            RoundPanel card=new RoundPanel{Dock=DockStyle.Fill,Margin=new Padding(column==0?0:6,0,column==3?0:6,0),Padding=new Padding(16,13,16,11)};
            Panel head=new Panel{Dock=DockStyle.Top,Height=22};
            head.Controls.Add(new Label{Text=name,Dock=DockStyle.Fill,ForeColor=Muted,Font=new Font(Ui.TextFont,9.5f)});
            card.Controls.Add(head);
            Label value=new Label{Text="—",Dock=DockStyle.Fill,Font=Ui.Numbers(23),ForeColor=color,TextAlign=ContentAlignment.MiddleLeft};
            card.Controls.Add(value);value.BringToFront();
            if(bar!=null){bar.Dock=DockStyle.Bottom;bar.Height=12;card.Controls.Add(bar);}
            else card.Controls.Add(new Panel{Dock=DockStyle.Bottom,Height=12});
            card.Controls.Add(new Label{Text=unit,Dock=DockStyle.Bottom,Height=20,Font=new Font(Ui.TextFont,9f),ForeColor=Ui.Faint});
            parent.Controls.Add(card,column,0);return value;
        }
        Control CardTitle(string glyph,string text)
        {
            Panel row=new Panel{Dock=DockStyle.Top,Height=38};
            Font icons=Ui.Icons(13);
            if(icons!=null)row.Controls.Add(new Label{Text=glyph,Font=icons,ForeColor=Accent,Location=new Point(0,4),Size=new Size(28,28),TextAlign=ContentAlignment.MiddleLeft});
            row.Controls.Add(new Label{Text=text,Font=new Font(Ui.TextFont,12.5f,FontStyle.Bold),ForeColor=Ink,Location=new Point(icons==null?0:30,2),Size=new Size(320,30)});
            return row;
        }
        Control RuleRow(string text)
        {
            Panel row=new Panel{Dock=DockStyle.Top,Height=32};
            row.Paint+=delegate(object sender,PaintEventArgs args)
            {
                args.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                using(Brush dot=new SolidBrush(Ui.AccentDeep))args.Graphics.FillEllipse(dot,0,7,18,18);
                using(Pen tick=new Pen(Accent,1.8f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})
                    args.Graphics.DrawLines(tick,new[]{new PointF(5,16.2f),new PointF(8,19),new PointF(13.2f,13)});
                using(Pen line=new Pen(Color.FromArgb(30,40,55)))args.Graphics.DrawLine(line,30,row.Height-1,row.Width,row.Height-1);
            };
            row.Controls.Add(new Label{Text=text,Location=new Point(30,4),Size=new Size(380,24),ForeColor=Ink,TextAlign=ContentAlignment.MiddleLeft,Font=new Font(Ui.TextFont,9.5f)});
            return row;
        }
        void SaveLowSpeedPreference(int level)
        {
            if (FanLevels.IsBoost(level)) return;
            settings.SelectedLevel = Math.Max(FanLevels.Minimum, Math.Min(FanLevels.LowCeiling, level));
            if (!preview) settings.Save();
        }
        string KeepRunningText() { return "關閉視窗後，留在右下角繼續保護：" + (settings.CloseToTray ? "開" : "關"); }
        static string AutoStartText(bool on) { return "開機時自動在背景啟動：" + (on ? "開" : "關"); }
        // Every "pick a speed" control ends up here, so the home page, tray menu and shortcut behave the same.
        async Task Choose(int level)
        {
            selectedLevel=level;if(speedSlider!=null)speedSlider.Value=level;SaveLowSpeedPreference(level);
            if(session==null || (session.Mode==CoolingMode.Quiet && session.TargetLevel==level)){if(!preview)UpdateView(false);return;}
            await Run(delegate{session.Enable(level);});
        }
        async Task ChooseAutomatic(string reason)
        {
            if(session==null || (session.StayAutomatic && !session.NeedsRecovery))return;
            await Run(delegate{session.ChooseAutomatic(reason);});
        }
        Panel SpeedTile()
        {
            RoundPanel card=new RoundPanel{Dock=DockStyle.Fill,Padding=new Padding(22,16,22,16)};
            Panel head=new Panel{Dock=DockStyle.Top,Height=24};
            Font icons=Ui.Icons(12);
            if(icons!=null)head.Controls.Add(new Label{Text="\uEC4A",Font=icons,ForeColor=Muted,Location=new Point(0,3),Size=new Size(24,22)});
            head.Controls.Add(new Label{Text="自己選轉速（"+FanLevels.Rpm(FanLevels.Minimum)+"～"+FanLevels.Rpm(FanLevels.Maximum)+" 轉）",ForeColor=Muted,Location=new Point(icons==null?0:26,2),Size=new Size(320,22)});
            Panel valueRow=new Panel{Dock=DockStyle.Top,Height=38};
            speedValue=new Label{Dock=DockStyle.Fill,Font=new Font(Ui.TextFont,18,FontStyle.Bold),ForeColor=Accent,TextAlign=ContentAlignment.MiddleLeft};
            speedZone=new Label{Dock=DockStyle.Right,Width=150,Font=new Font(Ui.TextFont,9.5f,FontStyle.Bold),ForeColor=Accent,TextAlign=ContentAlignment.MiddleRight};
            valueRow.Controls.Add(speedValue); valueRow.Controls.Add(speedZone);
            speedSlider=new ValueSlider{Dock=DockStyle.Top,Minimum=FanLevels.Minimum,Maximum=FanLevels.Maximum,Step=1,Marker=FanLevels.BoostFrom,FillColor=Accent};
            speedSlider.Value=selectedLevel;
            speedSlider.ValueChanged+=delegate{selectedLevel=speedSlider.Value;SaveLowSpeedPreference(selectedLevel);UpdateView(false);};
            Panel gap=new Panel{Dock=DockStyle.Top,Height=4};
            TableLayoutPanel presets=Grid(5); presets.Dock=DockStyle.Top; presets.Height=32;
            int[] levels={FanLevels.Quiet,25,FanLevels.BoostFrom,42,FanLevels.Maximum};
            for(int i=0;i<5;i++)
            {
                int level=levels[i];
                DashboardButton preset=new DashboardButton{Kind=ButtonKind.Secondary,Text=FanLevels.Rpm(level).ToString(),Font=new Font(Ui.TextFont,9.5f),Dock=DockStyle.Fill,Margin=new Padding(i==0?0:3,0,i==4?0:3,0)};
                preset.Click+=delegate{speedSlider.Value=level;selectedLevel=level;SaveLowSpeedPreference(level);UpdateView(false);};
                presets.Controls.Add(preset,i,0);
            }
            speedNote=new Label{Dock=DockStyle.Fill,ForeColor=Muted,Font=new Font(Ui.TextFont,9.5f),Padding=new Padding(0,6,0,0)};
            applySpeed=new DashboardButton{Kind=ButtonKind.Primary,Text="套用",Glyph="",Font=new Font(Ui.TextFont,10.5f,FontStyle.Bold),Dock=DockStyle.Bottom,Height=38};
            applySpeed.Click+=async delegate{await Choose(selectedLevel);};
            card.Controls.Add(speedNote);card.Controls.Add(applySpeed);card.Controls.Add(presets);card.Controls.Add(gap);card.Controls.Add(speedSlider);card.Controls.Add(valueRow);card.Controls.Add(head);
            return card;
        }
        Button AutoButton()
        {
            DashboardButton button=new DashboardButton{Kind=ButtonKind.Secondary,Text="改成自動",Glyph="\uE72C",Font=new Font(Ui.TextFont,10.5f),Dock=DockStyle.Fill,Margin=Padding.Empty};autoButtons.Add(button);
            button.Click+=async delegate{await ChooseAutomatic("已改成自動，風扇交回筆電。");};return button;
        }
        Panel ModeTile(string glyph,string heading,string value,string description,Color valueColor,Button button)
        {
            RoundPanel card=new RoundPanel{Dock=DockStyle.Fill,Padding=new Padding(22,16,22,16)};
            Panel head=new Panel{Dock=DockStyle.Top,Height=24};
            Font icons=Ui.Icons(12);
            if(icons!=null)head.Controls.Add(new Label{Text=glyph,Font=icons,ForeColor=Muted,Location=new Point(0,3),Size=new Size(24,22)});
            head.Controls.Add(new Label{Text=heading,ForeColor=Muted,Location=new Point(icons==null?0:26,2),Size=new Size(300,22)});
            Label large=new Label{Text=value,Dock=DockStyle.Top,Height=42,Font=new Font(Ui.TextFont,18,FontStyle.Bold),ForeColor=valueColor};
            Label text=new Label{Text=description,Dock=DockStyle.Fill,ForeColor=Muted,Padding=new Padding(0,4,0,0),Font=new Font(Ui.TextFont,9.5f)};
            button.Dock=DockStyle.Bottom;button.Height=38;
            card.Controls.Add(text);card.Controls.Add(button);card.Controls.Add(large);card.Controls.Add(head);return card;
        }
        void ShowPage(int index)
        {
            string[] titles={"首頁","調整轉速","設定與紀錄","螢幕亮度","詳細數字"};
            string[] descriptions={"看一眼就知道現在吵不吵、熱不熱。","想更安靜或更涼，可以自己選轉速。","決定要不要一直在背景保護，也能看剛才發生什麼事。","一起調整筆電和外接螢幕的亮度。","溫度、轉速和最近的變化。"};
            for(int i=0;i<pages.Length;i++){pages[i].Visible=i==index;navigation[i].Selected=i==index;}
            // The home page already says what is going on, so the message bar is only for the other pages.
            footer.Visible=index!=0;
            pages[index].BringToFront();title.Text=titles[index];subtitle.Text=descriptions[index];
            if(index==3 && !displaysLoaded && !preview) { var ignored=ScanDisplays(); }
        }
        void BuildDisplayPage(Panel page)
        {
            Panel bar=new Panel{Dock=DockStyle.Top,Height=88};
            displayNote=LabelAt("還沒有找螢幕",2,8,520,24,10,Muted);
            rescan=new DashboardButton{Kind=ButtonKind.Secondary,Text="重新偵測",Glyph="",Font=new Font(Ui.TextFont,9.5f),Size=new Size(124,34)};
            rescan.Click+=async delegate{await ScanDisplays();};

            syncToggle = new DashboardButton
            {
                Kind = ButtonKind.Secondary, Selected = settings.SyncBrightness, Text = "同步所有螢幕：" + (settings.SyncBrightness ? "開" : "關"),
                Glyph = "", Font = new Font(Ui.TextFont, 9f), Location = new Point(0, 44), Size = new Size(164, 34)
            };
            syncToggle.Click += delegate
            {
                settings.SyncBrightness = !settings.SyncBrightness;
                syncToggle.Selected = settings.SyncBrightness;
                syncToggle.Text = "同步所有螢幕：" + (settings.SyncBrightness ? "開" : "關");
                if (!preview) settings.Save();
            };

            DashboardButton sceneDay = new DashboardButton { Kind = ButtonKind.Pill, Text = "☀ 日間明亮 (100%)", Font = new Font(Ui.TextFont, 9f), Location = new Point(174, 44), Size = new Size(138, 34) };
            sceneDay.Click += async delegate { await ApplySceneBrightness(100, 100); };
            DashboardButton sceneRead = new DashboardButton { Kind = ButtonKind.Pill, Text = "📖 舒適閱讀 (65%)", Font = new Font(Ui.TextFont, 9f), Location = new Point(320, 44), Size = new Size(138, 34) };
            sceneRead.Click += async delegate { await ApplySceneBrightness(65, 60); };
            DashboardButton sceneNight = new DashboardButton { Kind = ButtonKind.Pill, Text = "🌙 夜間護眼 (30%)", Font = new Font(Ui.TextFont, 9f), Location = new Point(466, 44), Size = new Size(138, 34) };
            sceneNight.Click += async delegate { await ApplySceneBrightness(35, 25); };

            bar.Controls.AddRange(new Control[]{displayNote,rescan,syncToggle,sceneDay,sceneRead,sceneNight});
            bar.Resize+=delegate{rescan.Location=new Point(bar.Width-124,4);};
            displayHost=new Panel{Dock=DockStyle.Fill,AutoScroll=true};
            displayHost.Resize+=delegate{LayoutDisplays();};
            Label hint=new Label{Dock=DockStyle.Bottom,Height=30,ForeColor=Ui.Faint,Font=new Font(Ui.TextFont,9.5f),TextAlign=ContentAlignment.MiddleLeft,
                Text="外接螢幕調不動時，請到螢幕自己的選單打開「DDC/CI」，再按「重新偵測」。"};
            page.Controls.Add(displayHost); page.Controls.Add(hint); page.Controls.Add(bar);
        }
        async Task ApplySceneBrightness(int internalPct, int externalPct)
        {
            if (!displaysLoaded && !preview) await ScanDisplays();
            foreach (BrightnessCard card in brightnessCards)
                card.SetFromUser(card.Target.Internal ? internalPct : externalPct, false);
        }
        async Task StepAllBrightness(int delta)
        {
            if (!displaysLoaded && !preview) await ScanDisplays();
            foreach (BrightnessCard card in brightnessCards)
                card.SetFromUser(card.CurrentPercent + delta, false);
        }
        async Task RefreshExternalBrightness()
        {
            if (brightnessCards.Count == 0) return;
            foreach (BrightnessCard card in brightnessCards.ToArray())
            {
                DisplayTarget t = card.Target;
                if (!t.Internal) continue;
                bool ok = await Task.Run(delegate { return t.Refresh(); });
                if (ok && !IsDisposed) card.SyncExternalValue(t.Percent);
            }
        }
        void ShowDisplays(List<DisplayTarget> found)
        {
            foreach(Control card in new List<Control>(displayHost.Controls.Cast<Control>())){displayHost.Controls.Remove(card);card.Dispose();}
            brightnessCards.Clear();
            foreach(DisplayTarget display in displays)display.Dispose();
            displays.Clear();
            foreach(DisplayTarget display in found)
            {
                displays.Add(display);
                BrightnessCard card = new BrightnessCard(display, preview);
                card.UserBrightnessChanged += delegate(BrightnessCard sender, int pct)
                {
                    if (!settings.SyncBrightness) return;
                    foreach (BrightnessCard other in brightnessCards)
                        if (other != sender) other.SetFromUser(pct, false);
                };
                brightnessCards.Add(card);
                displayHost.Controls.Add(card);
            }
            LayoutDisplays();
        }
        void LayoutDisplays()
        {
            if(displayHost==null)return;
            int gap=14,count=displayHost.Controls.Count,columns=displayHost.ClientSize.Width>=640?2:1;
            int width=(displayHost.ClientSize.Width-gap*(columns-1))/columns;
            for(int i=0;i<count;i++)displayHost.Controls[i].Bounds=new Rectangle((i%columns)*(width+gap),(i/columns)*(206+gap),width,206);
        }
        async Task ScanDisplays()
        {
            if(scanning)return; scanning=true; rescan.Enabled=false; displayNote.Text="正在偵測螢幕…";
            List<DisplayTarget> found=null; string failure=null;
            try{found=await Task.Run(delegate{return DisplayBrightness.Discover();});}catch(Exception error){failure=error.Message;}
            if(IsDisposed){if(found!=null)foreach(DisplayTarget display in found)display.Dispose();return;}
            ShowDisplays(found??new List<DisplayTarget>());
            displayNote.Text=failure!=null?"找螢幕時出錯："+failure:displays.Count==0?"找不到可以調整亮度的螢幕。":"找到 "+displays.Count+" 個螢幕，拖曳滑桿就能調整。";
            scanning=false; rescan.Enabled=true; displaysLoaded=true;
        }
        void Log(string message)
        {
            events.Add(DateTime.Now.ToString("HH:mm:ss")+"   "+message);if(events.Count>120)events.RemoveAt(0);
            if(!preview)try{Directory.CreateDirectory(Path.GetDirectoryName(logFile));FanSample s=session==null?null:session.Latest;
                File.AppendAllText(logFile,DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"  "+message+(s==null?"":"  [主機 "+Value(s.ZoneC)+"°C 顯示卡 "+Value(s.GpuC)+"°C 處理器使用 "+Value(s.CpuLoad)+"% 顯示卡使用 "+Value(s.GpuLoad)+"% 風扇 "+s.Fan1*100+"/"+s.Fan2*100+"]")+Environment.NewLine,Encoding.UTF8);}catch(Exception){}
            eventLog.Text=String.Join(Environment.NewLine+Environment.NewLine,events.ToArray());eventLog.SelectionStart=eventLog.TextLength;eventLog.ScrollToCaret();
        }
        void SetError(string message,bool fromPoll){error=message;pollError=fromPoll;errorAt=DateTime.UtcNow;}
        async Task Run(Action action,bool user=true)
        {
            // A click that lands during the two-second poll waits for it instead of being dropped.
            if(busy){if(user){queued=action;acting=true;UpdateView(false);}return;}
            busy=true;acting=user;if(user)error="";UpdateView(false);
            try{await Task.Run(action);if(!user && pollError)error="";}catch(Exception failure){SetError(failure.Message,!user);}
            finally{busy=false;acting=queued!=null;if(!IsDisposed)UpdateView(true);if(closePending && !IsDisposed){closePending=false;BeginInvoke(new Action(Close));}}
            if(queued!=null && !IsDisposed){Action next=queued;queued=null;await Run(next);}
        }
        static string Value(double value){return Double.IsNaN(value)?"—":value.ToString("0");}
        static string ModeName(CoolingMode state,int level,int running)
        {
            if(state==CoolingMode.RecoveryFailed)return "還沒確認風扇已交回筆電";
            if(state!=CoolingMode.Quiet)return "自動，由筆電決定轉速";
            return (FanLevels.IsBoost(level)?"強力散熱":"安靜模式")+"，目前 "+Words.Rpm(running);
        }
        bool CanApply(int level,FanSample data,CoolingMode state,int current,bool connected)
        {
            return !acting && connected && data!=null && data.Valid && state!=CoolingMode.RecoveryFailed
                && !(state==CoolingMode.Quiet && current==level)
                && (FanLevels.IsBoost(level) || FanLevels.LowSpeedBlocker(data)==null);
        }
        void Fill(FanSample data,CoolingMode state,int level,bool needsRecovery,bool waiting,bool connected)
        {
            fan1.Text=data==null?"—":(data.Fan1*100).ToString();fan2.Text=data==null?"—":(data.Fan2*100).ToString();
            zone.Text=data==null?"—":Value(data.ZoneC);gpu.Text=data==null?"—":Value(data.GpuC);
            zoneBar.Value=data==null?Double.NaN:data.ZoneC;gpuBar.Value=data==null?Double.NaN:data.GpuC;
            load.Text=data==null?"處理器使用 —　　顯示卡使用 —":"處理器使用 "+Value(data.CpuLoad)+"%　　顯示卡使用 "+Value(data.GpuLoad)+"%";
            int running=previewRunning>0?previewRunning:session!=null && session.Mode==CoolingMode.Quiet?session.Level:level;
            bool manual=state==CoolingMode.Quiet,strong=manual && FanLevels.IsBoost(level);

            PlainStatus plain=PlainStatus.Describe(connected,data,state,level,running,waiting,error);
            headline.Text=plain.Headline;detail.Text=plain.Detail;
            if(feeling!=plain.Feeling){feeling=plain.Feeling;hero.Invalidate();}
            homeNumbers.Text=data==null?"主機 —　　顯示卡 —　　風扇 —":"主機 "+Words.Degrees(data.ZoneC)+"　　顯示卡 "+Words.Degrees(data.GpuC)+"　　風扇約 "+Words.Rpm(Math.Max(data.Fan1,data.Fan2));
            string hot=data==null?null:FanLevels.LowSpeedBlocker(data);
            quietCard.Selected=waiting || (manual && !strong);autoCard.Selected=connected && state==CoolingMode.Automatic && !waiting;boostCard.Selected=strong;
            bool ready=connected && !acting && data!=null && data.Valid && state!=CoolingMode.RecoveryFailed;
            quietCard.Enabled=ready && (quietCard.Selected || hot==null);boostCard.Enabled=ready;
            autoCard.Enabled=connected && !acting;
            quietCard.Badge=waiting?"等降溫":"使用中";
            quietCard.Caption=waiting?"降溫後會自動回到安靜。":hot!=null && !quietCard.Selected?hot:"平常用這個，變熱時才稍微加快。";

            controlMode.Text=ModeName(state,level,running);controlMode.ForeColor=state==CoolingMode.RecoveryFailed?Ui.Danger:!manual?Ink:strong?Ui.Warn:Accent;
            controlTimer.Text=strong?"會一直維持，直到你改選別的":manual?(running>level?"降溫後會降回 "+Words.Rpm(level):"變熱時會自己稍微加快"):waiting?"降溫後會自動回到安靜":"選好轉速後按「套用」";
            connection.Text=connected?"●  可以控制風扇":"○  還不能控制風扇";connection.ForeColor=connected?Accent:Muted;admin.Visible=!connected;admin.Enabled=!acting;
            foreach(Button button in autoButtons){button.Enabled=connected && !acting && (needsRecovery || waiting);button.Text=autoCard.Selected?"使用中":"改成自動";}

            bool boost=FanLevels.IsBoost(selectedLevel);
            Color tone=boost?Ui.Warn:Accent;
            speedValue.Text=Words.Rpm(selectedLevel);speedValue.ForeColor=tone;
            speedZone.Text=boost?"強力散熱":"安靜 · "+FanLevels.PresetName(settings.Preset);speedZone.ForeColor=tone;speedSlider.FillColor=tone;
            string blocker=boost?null:FanLevels.LowSpeedBlocker(data);
            speedNote.ForeColor=Muted;
            int[] steps = FanLevels.CurveThresholds(settings.Preset);
            if(!connected)speedNote.Text="先按右上角的「允許控制風扇」，才能改轉速。";
            else if(blocker!=null){speedNote.Text=blocker+"現在可以選 "+FanLevels.Rpm(FanLevels.BoostFrom)+" 轉以上。";speedNote.ForeColor=Ui.Warn;}
            else speedNote.Text=boost?"聲音比較大，會一直維持這個轉速。結束程式時風扇交回筆電。":"平均 "+steps[0]+"°C 起會稍微加快；到 "+FanLevels.HandBackZone+"°C 才先交給筆電散熱，降溫後自己回到安靜。";
            bool active=manual && level==selectedLevel;
            applySpeed.Text=active?"使用中："+Words.Rpm(selectedLevel):"套用 "+Words.Rpm(selectedLevel);
            applySpeed.Enabled=CanApply(selectedLevel,data,state,level,connected);

            if (curveChart != null)
            {
                curveChart.Preset = settings.Preset;
                curveChart.BaseLevel = boost ? FanLevels.Quiet : selectedLevel;
                curveChart.ActiveLevel = state == CoolingMode.Quiet ? running : selectedLevel;
                curveChart.IsQuietActive = state == CoolingMode.Quiet && !boost;
                curveChart.LiveZone = data == null ? Double.NaN : data.ZoneC;
                curveChart.LiveGpu = data == null ? Double.NaN : data.GpuC;
                curveChart.Invalidate();
            }
            UpdateTrayBadge(data, state, level, running, plain.Headline);
        }
        void UpdateView(bool record)
        {
            // A refused click explains itself for a while, then the normal status comes back.
            if(error.Length>0 && !pollError && session!=null && (DateTime.UtcNow-errorAt).TotalSeconds>15)error="";
            FanSample data=session==null?null:session.Latest;
            Fill(data,session==null?CoolingMode.Automatic:session.Mode,session==null?0:session.TargetLevel,session!=null && session.NeedsRecovery,session!=null && session.WaitingToResume,preview || Program.IsAdmin());
            string message=error.Length>0?error:session==null?"按「允許控制風扇」後才會開始讀溫度；現在沒有改變風扇。":session.Status;
            status.Text=acting?"正在處理，請稍等…":message;
            if(record && data!=null){history.Add(DateTime.UtcNow,data.Fan1*100,data.Fan2*100,data.ZoneC,data.GpuC);refreshed.Text="更新於 "+DateTime.Now.ToString("HH:mm:ss");}
            if(record && message!=loggedStatus){loggedStatus=message;Log(message);}
        }
        void PaintPreview()
        {
            // Home: quiet, warm, cooling (waiting to go quiet again), loud, auto, locked. Speed page: controls, curve, boost, hot.
            bool locked=previewScene=="locked",waiting=previewScene=="cooling",automatic=previewScene=="auto"||previewScene=="hot"||waiting,strong=previewScene=="boost"||previewScene=="loud";
            FanSample data=locked?null:new FanSample(54,47,12,8,automatic?27:18,automatic?29:18);
            int level=locked||automatic?0:FanLevels.Quiet;
            if(strong){level=selectedLevel=previewScene=="loud"?FanLevels.Maximum:42;speedSlider.Value=level;data=new FanSample(78,56,38,2,level,level);}
            if(previewScene=="curve"||previewScene=="warm"){data=new FanSample(71,52,14,6,26,26);previewRunning=26;}
            if(previewScene=="hot"){selectedLevel=25;speedSlider.Value=25;data=new FanSample(83,56,38,2,28,31);}
            if(waiting)data=new FanSample(84,60,42,18,38,39);
            Fill(data,locked||automatic?CoolingMode.Automatic:CoolingMode.Quiet,level,!locked&&!automatic,waiting,!locked);
            if(!locked)for(int i=0;i<=60;i++)history.Add(DateTime.UtcNow.AddSeconds(-120+2*i),(int)(i<38?2850+Math.Sin(i*.35)*130:1800+Math.Sin(i)*45),(int)(i<38?3000+Math.Cos(i*.32)*110:1800+Math.Cos(i)*45),i<38?63+Math.Sin(i*.2)*3:54+Math.Sin(i*.25)*1.5,i<38?52+Math.Cos(i*.2)*2:47+Math.Cos(i*.2)*1);
            refreshed.Text=locked?"還沒有資料":"更新於 "+DateTime.Now.ToString("HH:mm:ss");
            status.Text="這是預覽畫面，數字是範例，沒有控制風扇。";
            Log("控制中心已打開。");if(!locked){Log("已開始安靜，風扇會慢慢降到約 1800 轉。");Log("溫度升高（主機 66°C、顯示卡 52°C），風扇稍微加快到約 2200 轉。");Log("已降溫，風扇降回約 1800 轉。");}
            if(previewScene=="controls"||previewScene=="boost"||previewScene=="hot"||previewScene=="curve")ShowPage(1);if(previewScene=="protection")ShowPage(2);if(previewScene=="details")ShowPage(4);
            if(previewScene=="display")
            {
                ShowDisplays(new List<DisplayTarget>{new PreviewDisplay("內建螢幕","筆電螢幕",true,100),new PreviewDisplay("VZ249HG","外接螢幕",false,65)});
                displayNote.Text="這是預覽畫面，沒有調整亮度。"; ShowPage(3);
            }
        }
    }
}
