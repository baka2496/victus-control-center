using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using VictusQuiet;

sealed class FakeFans : IQuietDevice
{
    public volatile FanSample Sample = new FanSample(54, 47, 10, 8, 18, 18);
    public volatile int Level, Delay;
    public FanSample Read() { if (Delay > 0) Thread.Sleep(Delay); return Sample; }
    public void ApplyLevel(int level) { Level = level; int real = Math.Min(level, 47); Sample = new FanSample(Sample.ZoneC, Sample.GpuC, 10, 8, real, real); }
    public void RestoreAutomatic() { Level = 0; }
    public void Dispose() { }
}
sealed class FakeGuard : IRecoveryGuard
{
    public bool WasRecovered { get { return false; } }
    public void Begin() { } public void Arm(int limitSeconds) { } public void Pulse() { } public void Complete() { } public void Dispose() { }
}

// Opens every page off screen with sample data (never touches fans or screens) and checks what people see:
// everyday words only, readable contrast, nothing cut off and no control hidden behind another.
// Usage: Ui.Tests.exe <source folder> [folder for screenshots, or -] [part/parts, to run several at the same time]
static class UiTests
{
    const double MinimumContrast = 4.5;
    static readonly HashSet<string> problems = new HashSet<string>();
    static int texts, pairs, literals;
    static string scene = "";

    static void Problem(string what) { problems.Add("[" + scene + "] " + what); }
    // The fans never run at 5000 RPM; nothing may promise more than the 4700 they really reach.
    static bool TooFast(string text) { return Regex.IsMatch(text, "(?<!\\d)(4[89]|[5-9]\\d)\\d\\d(?!\\d)"); }
    static void CheckWords(string text)
    {
        if (String.IsNullOrEmpty(text)) return;
        texts++; string word = Words.Jargon(text);
        if (word != null) Problem("engineering word \"" + word + "\" in: " + text);
        if (TooFast(text)) Problem("a speed the fans cannot reach: " + text);
    }
    static void CheckContrast(Color text, Color back, string where)
    {
        pairs++; double ratio = Ui.Contrast(text, back);
        if (ratio < MinimumContrast) Problem("contrast " + ratio.ToString("0.00") + ":1 is below 4.5:1 for " + where);
    }
    static bool IsGlyph(string text) { return text.Length == 1 && text[0] >= '\uE000' && text[0] <= '\uF8FF'; }

    static void Walk(Control parent)
    {
        List<Control> shown = new List<Control>();
        foreach (Control control in parent.Controls)
        {
            if (!control.Visible) continue;
            foreach (Control other in shown)
                if (control.Dock == DockStyle.None && other.Dock == DockStyle.None && control is ButtonBase && other is ButtonBase && control.Bounds.IntersectsWith(other.Bounds))
                    Problem("\"" + control.Text + "\" overlaps \"" + other.Text + "\"");
            shown.Add(control);
            Check(control);
            Walk(control);
        }
    }
    static void Check(Control control)
    {
        CheckWords(control.Text); CheckWords(control.AccessibleDescription);
        ModeCard card = control as ModeCard; DashboardButton button = control as DashboardButton; Label label = control as Label;
        if (card != null)
        {
            Color fill, border, name, line; card.Colours(out fill, out border, out name, out line);
            CheckContrast(name, fill, card.Text); CheckContrast(line, fill, card.Text + " caption");
            Rectangle area = card.CaptionArea(card.DeviceDpi / 96f);
            using (Font font = new Font(Ui.TextFont, 10f))
                if (TextRenderer.MeasureText(card.Caption, font, new Size(area.Width, 10000), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height > area.Height)
                    Problem("caption cut off: " + card.Caption);
        }
        else if (button != null)
        {
            Color fill, border, text; button.Colours(out fill, out border, out text);
            CheckContrast(text, fill, "button " + button.Text);
            int glyph = button.Glyph == null ? 0 : (int)(button.Font.Size * 2.1f), left = button.Kind == ButtonKind.Nav ? 16 : button.Kind == ButtonKind.Pill ? 4 : 10;
            if (left + glyph + TextRenderer.MeasureText(button.Text, button.Font, Size.Empty, TextFormatFlags.SingleLine).Width > button.Width)
                Problem("button text cut off: " + button.Text);
        }
        else if (label != null && label.Text.Length > 0)
        {
            CheckContrast(label.ForeColor, label.BackColor, "label " + label.Text);
            if (IsGlyph(label.Text)) return;
            // A label can also be cut by its parent's edge.
            int width = Math.Min(label.Width, label.Parent.ClientSize.Width - label.Left) - label.Padding.Horizontal;
            Size need = TextRenderer.MeasureText(label.Text, label.Font, new Size(width, 10000), TextFormatFlags.WordBreak);
            if (need.Width > width + 2 || need.Height > label.Height - label.Padding.Vertical + 3)
                Problem("label cut off (" + need.Width + "x" + need.Height + " in " + width + "x" + label.Height + "): " + label.Text);
        }
        else if (control is TextBox) CheckContrast(control.ForeColor, control.BackColor, "log");
    }
    static void CheckMenu(ToolStripDropDown menu)
    {
        foreach (ToolStripItem item in menu.Items)
        {
            TrayRow row = item.Tag as TrayRow; if (row == null) continue;
            CheckWords(item.Text); CheckWords(row.Hint); CheckWords(row.Subtitle);
            if (row.Header)
            {
                CheckContrast(row.Tone, Ui.Canvas, "menu header");
                if (TextRenderer.MeasureText(row.Subtitle, TrayMenuRenderer.Small, Size.Empty, TextFormatFlags.NoPadding).Width > item.Width - 64) Problem("menu header cut off: " + row.Subtitle);
            }
            else if (48 + TextRenderer.MeasureText(item.Text, TrayMenuRenderer.Text, Size.Empty, TextFormatFlags.NoPadding).Width + TextRenderer.MeasureText(row.Hint, TrayMenuRenderer.Small, Size.Empty, TextFormatFlags.NoPadding).Width > item.Width - 20)
                Problem("menu row cut off: " + item.Text + " / " + row.Hint);
            ToolStripMenuItem sub = item as ToolStripMenuItem; if (sub != null && sub.HasDropDownItems) CheckMenu(sub.DropDown);
        }
    }
    // Text painted by hand (charts, tooltips, errors) never becomes a control, so read it from the source.
    static void CheckSource(string folder)
    {
        Regex token = new Regex("//[^\\n]*|@\"(?:[^\"]|\"\")*\"|\"(?:\\\\.|[^\"\\\\\\n])*\"|'(?:\\\\.|[^'\\\\])+'");
        foreach (string name in new[] { "QuietDashboard.cs", "QuietCore.cs", "QuietWords.cs", "QuietHardware.cs", "QuietRecovery.cs", "QuietDisplay.cs", "QuietApp.cs" })
        {
            scene = name; bool wholeFile = name == "QuietDashboard.cs" || name == "QuietCore.cs" || name == "QuietWords.cs";
            string source = File.ReadAllText(Path.Combine(folder, name));
            if (name == "QuietWords.cs") source = Regex.Replace(source, "static readonly string\\[\\] banned = [^\\n]*|text\\.Replace\\([^\\n]*", "");
            foreach (Match match in token.Matches(source))
            {
                if (match.Value[0] != '"' && match.Value[0] != '@') continue;
                if (!wholeFile && !Regex.IsMatch(match.Value, "[\\u4e00-\\u9fff]")) continue;
                literals++; string word = Words.Jargon(match.Value);
                if (word != null) Problem("engineering word \"" + word + "\" in " + match.Value);
                if (TooFast(match.Value)) Problem("a speed the fans cannot reach in " + match.Value);
            }
        }
        string readme = Path.Combine(folder, "..\\README.md"); scene = "README.md";
        if (File.Exists(readme)) foreach (Match match in Regex.Matches(File.ReadAllText(readme), "(4[89]|[5-9]\\d)\\d\\d\\s*(RPM|轉)")) Problem("a speed the fans cannot reach: " + match.Value);
    }
    static void CheckPalette()
    {
        scene = "palette";
        Color menuOn = Ui.Mix(Ui.Surface, Ui.AccentDeep, .55f);
        foreach (Color back in new[] { Ui.Canvas, Ui.Sidebar, Ui.Surface, Ui.SurfaceHi })
            foreach (Color text in new[] { Ui.Ink, Ui.Muted, Ui.Faint, Ui.Accent, Ui.Warn, Ui.Hot, Ui.Danger, Ui.Sky })
                CheckContrast(text, back, text + " on " + back);
        CheckContrast(Ui.Accent, menuOn, "active menu row");
        // The rule itself must catch the old grey that was too faint.
        if (Ui.Contrast(Color.FromArgb(88, 104, 126), Ui.Surface) >= MinimumContrast) Problem("the contrast formula no longer rejects the old faint grey");
        if (Words.Jargon("ACPI 熱區 58°C") == null || Words.Jargon("請打開「DDC/CI」") != null) Problem("the jargon rule is broken");
        if (!TooFast("約 5000 轉") || !TooFast("4800") || TooFast("約 4700 轉") || TooFast("1800～4700")) Problem("the top speed rule is broken");
    }

    static T Field<T>(object owner, string name) { return (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner); }
    static void Expect(bool ok, string what) { if (!ok) Problem(what); }
    // Real clicks on the real window, with simulated fans behind it.
    static void Clicks()
    {
        scene = "clicks";
        using (QuietWindow window = new QuietWindow(true, "auto"))
        {
            window.StartPosition = FormStartPosition.Manual; window.Location = new Point(-16000, -16000); window.Show(); Application.DoEvents();
            // DoEvents would otherwise remove the UI context after every call and let continuations run on other threads.
            WindowsFormsSynchronizationContext.AutoInstall = false;
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            FakeFans fans = new FakeFans(); System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            QuietSession session = new QuietSession(fans, new FakeGuard(), () => clock.Elapsed.TotalSeconds) { AutoQuiet = true };
            typeof(QuietWindow).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(window, session);
            ModeCard quiet = Field<ModeCard>(window, "quietCard"), automatic = Field<ModeCard>(window, "autoCard"), boost = Field<ModeCard>(window, "boostCard");
            Label headline = Field<Label>(window, "headline"); MethodInfo run = typeof(QuietWindow).GetMethod("Run", BindingFlags.Instance | BindingFlags.NonPublic);
            Action settle = delegate { DateTime end = DateTime.UtcNow.AddSeconds(5); do { Application.DoEvents(); Thread.Sleep(5); } while ((Field<bool>(window, "busy") || Field<Action>(window, "queued") != null) && DateTime.UtcNow < end); Application.DoEvents(); };
            Action startPoll = delegate { run.Invoke(window, new object[] { (Action)session.Poll, false }); };
            Action poll = delegate { startPoll(); settle(); };

            poll(); poll();
            Expect(quiet.Selected && headline.Text == "現在很安靜，溫度正常", "a cool start must show the quiet sentence, got: " + headline.Text);
            boost.PerformClick(); settle();
            Expect(fans.Level == 50 && boost.Selected && !quiet.Selected, "clicking the strong card must order full speed");
            automatic.PerformClick(); settle(); for (int i = 0; i < 5; i++) poll();
            Expect(fans.Level == 0 && automatic.Selected && !quiet.Selected, "clicking automatic must stay automatic after the next polls");
            fans.Delay = 300; startPoll(); quiet.PerformClick(); fans.Delay = 0; settle();
            Expect(fans.Level == 18 && quiet.Selected, "a click during a temperature reading must not be lost");
            automatic.PerformClick(); settle(); fans.Sample = new FanSample(88, 50, 10, 8, 40, 40); poll();
            Expect(!quiet.Enabled && quiet.Caption.Contains("88°C 太熱"), "when too hot the quiet card must be off and say why, got: " + quiet.Caption);
            Expect(boost.Enabled && automatic.Enabled, "strong cooling and automatic must stay available when hot");
            window.RefreshTrayMenu();
            foreach (ToolStripItem item in window.TrayMenu.Items) if (item.Text == Words.Boost) { item.PerformClick(); settle(); window.RefreshTrayMenu(); Expect(fans.Level == 50 && ((ToolStripMenuItem)item).Checked, "the tray menu must switch the fans and tick the row"); }
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        string pictures = args.Length > 1 && args[1] != "-" ? args[1] : null;
        int part = 1, parts = 1; if (args.Length > 2) { part = Int32.Parse(args[2].Split('/')[0]); parts = Int32.Parse(args[2].Split('/')[1]); }
        CheckPalette(); CheckSource(args[0]);
        string[] scenes = { "quiet", "warm", "cooling", "loud", "auto", "locked", "controls", "curve", "boost", "hot", "protection", "display", "details" };
        if (part == 1) Clicks();
        List<string> mine = new List<string>(); for (int i = 0; i < scenes.Length; i++) if (i % parts == part - 1) mine.Add(scenes[i]);
        foreach (string name in mine)
            using (QuietWindow window = new QuietWindow(true, name))
            {
                scene = name; window.StartPosition = FormStartPosition.Manual; window.Location = new Point(-16000, -16000);
                window.Show(); Application.DoEvents();
                Walk(window);
                if (pictures != null) using (Bitmap picture = new Bitmap(window.Width, window.Height)) { window.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size)); picture.Save(Path.Combine(pictures, name + ".png")); }
                scene = name + ", smallest window"; window.Size = window.MinimumSize; Application.DoEvents(); Walk(window);
                if (name == "quiet") { scene = "tray menu"; window.RefreshTrayMenu(); CheckMenu(window.TrayMenu); }
            }
        foreach (string problem in problems) Console.WriteLine("FAIL: " + problem);
        if (mine.Count == 0 || texts < 30 * mine.Count || pairs < 30 * mine.Count || literals < 200) { Console.WriteLine("FAIL: too little was checked (" + texts + " texts, " + pairs + " colour pairs, " + literals + " literals)"); return 1; }
        if (problems.Count > 0) return 1;
        Console.WriteLine("PASS: " + String.Join(", ", mine.ToArray()) + " at two window sizes" + (mine.Contains("quiet") ? " plus the tray menu" : "") + ": no engineering words, text at least 4.5:1, nothing cut off or covered");
        if (part == 1) Console.WriteLine("PASS: real clicks with simulated fans: every mode switches, automatic stays, a click during a reading is kept, too hot explains itself");
        Console.WriteLine("      checked " + texts + " texts, " + pairs + " colour pairs and " + literals + " strings in the source");
        return 0;
    }
}
