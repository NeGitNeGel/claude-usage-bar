using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Claude Usage Bar")]
[assembly: AssemblyProduct("Claude Usage Bar")]
[assembly: AssemblyVersion("1.2.0.0")]

static class Os
{
    public static readonly int Build = ReadBuild();
    // Windows 10 (and Server 2022) has the classic taskbar; Windows 11 starts at build 22000.
    public static readonly bool Classic = Build < 22000;
    public const int MinBuild = 17763; // Windows 10 1809

    static int ReadBuild()
    {
        int b;
        int.TryParse(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "0") as string, out b);
        return b;
    }
}

static class Lang
{
    public static bool Tr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr";
    public static string T(string tr, string en) { return Tr ? tr : en; }
    public static string Pct(int n) { return Tr ? "%" + n : n + "%"; }
}

class Limit { public int Used = -1; public DateTime? Reset; }

class Usage
{
    public Limit Session = new Limit(), Week = new Limit();
    public DateTime At;

    // "Current session: 13% used · resets Dec 29, 7:40am (Etc/GMT-3)"
    public static Usage Parse(string text)
    {
        var u = new Usage();
        u.At = DateTime.Now;
        u.Session = Line(text, @"Current session");
        u.Week = Line(text, @"Current week \(all models\)");
        return u.Session.Used < 0 && u.Week.Used < 0 ? null : u;
    }

    static Limit Line(string text, string head)
    {
        var l = new Limit();
        var m = Regex.Match(text, head + @":\s*(\d+)(?:\.\d+)?% used(?:[^\r\n]*?resets ([^\r\n(]+))?");
        if (!m.Success) return l;
        l.Used = Math.Min(100, int.Parse(m.Groups[1].Value));
        if (m.Groups[2].Success) l.Reset = Date(m.Groups[2].Value.Trim());
        return l;
    }

    static DateTime? Date(string s)
    {
        var en = CultureInfo.GetCultureInfo("en-US");
        DateTime d;
        string[] dated = { "MMM d, h:mmtt", "MMM d, htt", "MMM d, yyyy, h:mmtt", "MMM d, yyyy, htt" };
        if (DateTime.TryParseExact(s, dated, en, DateTimeStyles.None, out d)) return d;
        if (DateTime.TryParseExact(s, new[] { "h:mmtt", "htt" }, en, DateTimeStyles.None, out d))
            return d < DateTime.Now ? d.AddDays(1) : d;
        return null;
    }
}

static class Fetcher
{
    public static string Override; // --cli, for testing

    // The desktop app downloads its own copy into ...\Claude\claude-code\<version>\...
    static string FindBundled()
    {
        var roots = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Claude\claude-code") };
        string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        try
        {
            if (Directory.Exists(packages))
                foreach (var p in Directory.GetDirectories(packages, "Claude_*"))
                    roots.Add(Path.Combine(p, @"LocalCache\Roaming\Claude\claude-code"));
            Version best = null;
            string found = null;
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                foreach (var dir in Directory.GetDirectories(root))
                {
                    Version v;
                    if (!Version.TryParse(Path.GetFileName(dir), out v) || (best != null && v <= best)) continue;
                    var exes = Directory.GetFiles(dir, "claude.exe", SearchOption.AllDirectories);
                    if (exes.Length > 0) { best = v; found = exes[0]; }
                }
            }
            return found;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static string FindCli()
    {
        if (Override != null) return Override;
        var dirs = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin") };
        dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
        foreach (var name in new[] { "claude.exe", "claude.cmd" })
            foreach (var dir in dirs)
            {
                string p = dir.Trim().Trim('"');
                if (p.Length == 0 || p.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                p = Path.Combine(p, name);
                if (Path.IsPathRooted(p) && File.Exists(p)) return p;
            }
        return FindBundled();
    }

    static ProcessStartInfo Command(string cli, string cliArgs)
    {
        var si = cli.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            ? new ProcessStartInfo("cmd.exe", "/d /s /c \"\"" + cli + "\" " + cliArgs + "\"")
            : new ProcessStartInfo(cli, cliArgs);
        si.UseShellExecute = false;
        si.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
        // API keys and custom base URLs would make the CLI skip the subscription, so they are not passed on.
        var drop = new List<string>();
        foreach (DictionaryEntry e in si.EnvironmentVariables)
        {
            string k = ((string)e.Key).ToUpperInvariant();
            if (k.StartsWith("ANTHROPIC") || k.StartsWith("CLAUDE")) drop.Add((string)e.Key);
        }
        foreach (var k in drop) si.EnvironmentVariables.Remove(k);
        return si;
    }

    internal static bool? ParseLoggedIn(string json)
    {
        var m = Regex.Match(json ?? "", "\"loggedIn\"\\s*:\\s*(true|false)");
        return m.Success ? m.Groups[1].Value == "true" : (bool?)null;
    }

    // Only asks whether someone is signed in; the credentials stay with the CLI. null = unknown.
    public static bool? LoggedIn(string cli)
    {
        try
        {
            var si = Command(cli, "auth status");
            si.CreateNoWindow = true;
            si.RedirectStandardOutput = true;
            using (var p = Process.Start(si))
            {
                var read = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(30000)) { p.Kill(); return null; }
                return read.Wait(5000) ? ParseLoggedIn(read.Result) : null;
            }
        }
        catch (Exception) { return null; }
    }

    // Opens the browser sign-in in a console window of its own and waits for it to finish.
    public static void Login(string cli)
    {
        try
        {
            using (var p = Process.Start(Command(cli, "auth login --claudeai"))) p.WaitForExit();
        }
        catch (Exception) { } // the next query reports what is still wrong
    }

    public static Usage Run(out string error)
    {
        bool needsLogin;
        return Run(out error, out needsLogin);
    }

    public static Usage Run(out string error, out bool needsLogin)
    {
        error = null;
        needsLogin = false;
        try
        {
            string cli = FindCli();
            if (cli == null)
            {
                error = Lang.T("Claude Code bulunamadı. Kurmak için: https://claude.com/claude-code", "Claude Code not found. Get it at https://claude.com/claude-code");
                return null;
            }
            var si = Command(cli, "-p /usage --output-format json --no-session-persistence --strict-mcp-config --setting-sources project");
            si.CreateNoWindow = true;
            si.RedirectStandardInput = si.RedirectStandardOutput = true;
            si.StandardOutputEncoding = Encoding.UTF8;

            using (var p = Process.Start(si))
            {
                p.StandardInput.Close();
                var read = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(60000)) { p.Kill(); error = Lang.T("Claude yanıt vermedi", "Claude did not respond"); return null; }
                if (!read.Wait(5000)) { error = Lang.T("Claude yanıt vermedi", "Claude did not respond"); return null; }
                var o = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(read.Result);
                object r;
                var u = o != null && o.TryGetValue("result", out r) ? Usage.Parse(r as string ?? "") : null;
                if (u == null)
                {
                    needsLogin = LoggedIn(cli) == false;
                    error = needsLogin
                        ? Lang.T("Claude girişi gerekli. Giriş yapmak için göstergeye tıkla.", "Sign-in needed. Click the gauge to sign in.")
                        : Lang.T("Kullanım bilgisi alınamadı. Claude aboneliğiyle giriş yaptığından emin ol.", "Could not read usage. Make sure you are signed in with a Claude subscription.");
                }
                return u;
            }
        }
        catch (Exception ex) { error = ex.Message; return null; }
    }
}

static class Painter
{
    public const int W = 206, CompactW = 122, H = 48; // compact: for a nearly full taskbar

    static Color C(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

    public static Color Level(int remaining, bool light)
    {
        if (remaining <= 20) return C(light ? 0xC42B1C : 0xFF6B60);
        if (remaining <= 50) return C(light ? 0xB36B00 : 0xFFC83D);
        return C(light ? 0x0F7B0F : 0x6CCB5F);
    }

    public static Bitmap Draw(Usage u, bool failed, bool stale, bool light, bool showUsed, bool hover, float s, bool compact = false, bool signIn = false)
    {
        var b = new Bitmap((int)Math.Round((compact ? CompactW : W) * s), (int)Math.Round(H * s), PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.FromArgb(1, light ? Color.White : Color.Black)); // alpha 1: invisible, but still receives clicks
            if (hover)
                using (var p = Round(0, 4 * s, b.Width - 1, b.Height - 8 * s, 4 * s))
                using (var br = new SolidBrush(Color.FromArgb(light ? 120 : 22, 255, 255, 255))) g.FillPath(br, p);
            if (signIn)
            {
                using (var font = new Font("Segoe UI", 12f * s, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var text = new SolidBrush(light ? Color.FromArgb(27, 27, 27) : Color.White))
                using (var fmt = new StringFormat(StringFormat.GenericTypographic))
                {
                    fmt.Alignment = fmt.LineAlignment = StringAlignment.Center;
                    g.DrawString(compact ? Lang.T("Giriş yap", "Sign in") : Lang.T("Claude girişi gerekli", "Claude sign-in needed"), font, text, new RectangleF(0, 7.5f * s, b.Width, 16 * s), fmt);
                    g.DrawString(compact ? Lang.T("tıkla", "click") : Lang.T("Giriş yapmak için tıkla", "Click to sign in"), font, text, new RectangleF(0, 24.5f * s, b.Width, 16 * s), fmt);
                }
                return b;
            }
            Row(g, compact ? Lang.T("5 sa", "5h") : Lang.T("5 saat limiti", "5-hour limit"), u == null ? -1 : u.Session.Used, 7.5f, failed, stale, light, showUsed, s, compact);
            Row(g, compact ? Lang.T("Hafta", "Week") : Lang.T("Haftalık limit", "Weekly limit"), u == null ? -1 : u.Week.Used, 24.5f, failed, stale, light, showUsed, s, compact);
        }
        return b;
    }

    static void Row(Graphics g, string label, int used, float y, bool failed, bool stale, bool light, bool showUsed, float s, bool compact)
    {
        Color fg = light ? C(0x1B1B1B) : Color.White;
        int remaining = used < 0 ? 0 : 100 - used;
        int shown = showUsed ? Math.Max(used, 0) : remaining;
        using (var font = new Font("Segoe UI", 12f * s, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var text = new SolidBrush(fg))
        using (var fmt = new StringFormat(StringFormat.GenericTypographic))
        {
            fmt.LineAlignment = StringAlignment.Center;
            fmt.FormatFlags |= StringFormatFlags.NoWrap;
            float h = 16 * s, top = y * s;
            g.DrawString(label, font, text, new RectangleF(8 * s, top, (compact ? 36 : 76) * s, h), fmt);

            // Quota bar: fills from the left towards the limit mark.
            float bx = (compact ? 46 : 84) * s, bw = (compact ? 30 : 48) * s, bh = 6 * s, by = top + (h - bh) / 2;
            using (var br = new SolidBrush(Color.FromArgb(light ? 45 : 60, fg)))
            using (var p = Round(bx, by, bw, bh, bh / 2)) g.FillPath(br, p);
            if (used >= 0 && shown > 0)
            {
                Color fill = stale ? Color.FromArgb(150, 150, 150) : Level(remaining, light);
                using (var br = new SolidBrush(fill))
                using (var p = Round(bx, by, Math.Max(bh, bw * shown / 100f), bh, bh / 2)) g.FillPath(br, p);
            }
            using (var br = new SolidBrush(Color.FromArgb(light ? 190 : 210, fg)))
                g.FillRectangle(br, bx + bw + 2 * s, top + 2.5f * s, 1.5f * s, h - 5 * s);
            string t = used < 0 ? (failed ? (compact ? "–" : Lang.T("veri yok", "no data")) : "…") : Lang.Pct(shown) + (compact ? "" : showUsed ? Lang.T(" dolu", " used") : Lang.T(" kaldı", " left"));
            g.DrawString(t, font, text, new RectangleF((compact ? 86 : 142) * s, top, (compact ? 36 : 64) * s, h), fmt);
        }
    }

    static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = Math.Max(0.1f, r * 2);
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

class Bar : Form
{
    const string Adv = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    const string Theme = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    static readonly string SettingFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.txt");

    readonly IntPtr tray;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly ToolTip tip = new ToolTip();
    readonly object gate = new object();
    Rectangle start, lastTask, widgets; // written by background threads (gate)
    int taskEnd = int.MaxValue;         // right end of the free area on the classic taskbar (gate)
    bool warnedVertical;
    bool needsLogin;                    // written by background threads (gate)
    volatile bool signingIn;
    Usage usage; string error;      // written by background threads (gate)
    DateTime nextFetch = DateTime.MinValue;
    volatile bool fetching;
    bool hover, showUsed = true;
    float? leftX, centerX;          // position picked by the user, unscaled; null = automatic
    bool pressed, dragging;
    volatile bool active;           // is a Claude window open
    DateTime nextCheck = DateTime.MinValue;
    readonly AutoResetEvent rescan = new AutoResetEvent(false); // the taskbar may have changed
    readonly Native.WinEventProc onForeground;                  // kept in a field so the GC does not collect it
    bool? wasCentered;
    int grabX, dragX, pressX;
    string drawn = "", tipText = "";
    IntPtr handle;

    public Bar(IntPtr tray)
    {
        this.tray = tray;
        Text = "Claude Usage Bar";
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        LoadSettings();

        var menu = new ContextMenuStrip();
        menu.Opening += delegate { BuildMenu(menu); };
        menu.Items.Add("-");
        ContextMenuStrip = menu;
        MouseEnter += delegate { hover = true; Tick(); };
        MouseLeave += delegate { hover = false; Tick(); };
        MouseDown += delegate(object o, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Native.RECT r; Native.GetWindowRect(handle, out r);
            pressed = true; pressX = Cursor.Position.X; grabX = pressX - r.L;
        };
        MouseMove += delegate
        {
            if (!pressed) return;
            int cx = Cursor.Position.X;
            if (!dragging && Math.Abs(cx - pressX) < 6) return;
            if (!dragging) { dragging = true; tip.Active = false; }
            dragX = cx - grabX;
            Tick();
        };
        MouseUp += delegate(object o, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !pressed) return;
            pressed = false;
            if (!dragging) { bool sign; lock (gate) sign = needsLogin; if (sign) SignIn(); else Fetch(); return; }
            dragging = false; tip.Active = true;
            float px = dragX / (Native.GetDpiForWindow(tray) / 96f);
            if (Centered()) centerX = px; else leftX = px;
            Save(); Tick();
        };
        MouseCaptureChanged += delegate { if (!Capture) { pressed = false; if (dragging) { dragging = false; tip.Active = true; } } };
        tip.ShowAlways = true; tip.InitialDelay = 300; tip.AutoPopDelay = 30000;

        handle = Handle;
        // A window owned by the taskbar always stays above it.
        Native.SetWindowLongPtr(handle, -8, tray);
        var t = new Thread(TrackTaskbar); t.IsBackground = true; t.Start();
        onForeground = delegate { rescan.Set(); Tick(); };
        Native.SetWinEventHook(3, 3, IntPtr.Zero, onForeground, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
        timer.Interval = 1000;
        timer.Tick += delegate { Tick(); };
        timer.Start();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x80000 | 0x80 | 0x8 | 0x8000000; // LAYERED, TOOLWINDOW, TOPMOST, NOACTIVATE
            return p;
        }
    }
    protected override bool ShowWithoutActivation { get { return true; } }

    void BuildMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        bool sign; lock (gate) sign = needsLogin;
        if (sign) menu.Items.Add(Lang.T("Giriş yap", "Sign in"), null, delegate { SignIn(); });
        menu.Items.Add(Lang.T("Şimdi yenile", "Refresh now"), null, delegate { Fetch(); });
        menu.Items.Add(showUsed ? Lang.T("Kalanı göster", "Show remaining") : Lang.T("Kullanılanı göster", "Show used"), null, delegate
        {
            showUsed = !showUsed;
            Save();
            Tick();
        });
        bool centered = Centered();
        var auto = menu.Items.Add(Lang.T("Otomatik konuma dön", "Reset position"), null, delegate
        {
            if (Centered()) centerX = null; else leftX = null;
            Save(); Tick();
        });
        auto.Enabled = (centered ? centerX : leftX) != null;
        if (!Os.Classic) menu.Items.Add(centered ? Lang.T("Görev çubuğunu sola yasla", "Align taskbar left") : Lang.T("Görev çubuğunu ortala", "Center taskbar"), null,
            delegate { Registry.SetValue(Adv, "TaskbarAl", centered ? 0 : 1, RegistryValueKind.DWord); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Lang.T("Kapat", "Exit"), null, delegate { Application.Exit(); });
    }

    void LoadSettings()
    {
        if (!File.Exists(SettingFile)) return;
        foreach (var line in File.ReadAllLines(SettingFile))
        {
            var kv = line.Trim().Split('=');
            float x;
            bool num = float.TryParse(kv[kv.Length - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out x);
            if (line.Trim() == "show=remaining") showUsed = false;
            else if (kv[0] == "left" && num) leftX = x;
            else if (kv[0] == "center" && num) centerX = x;
        }
    }

    void Save()
    {
        var l = new List<string> { "show=" + (showUsed ? "used" : "remaining") };
        if (leftX != null) l.Add("left=" + leftX.Value.ToString(CultureInfo.InvariantCulture));
        if (centerX != null) l.Add("center=" + centerX.Value.ToString(CultureInfo.InvariantCulture));
        File.WriteAllLines(SettingFile, l.ToArray());
    }

    // Finds the free spot closest to the wanted one, never covering the icons, the widgets button or the clock area.
    internal static bool Fits(Rectangle st, Rectangle lt, Rectangle wd, Native.RECT bar, int trayLeft, int w, int gap)
    {
        int x = Place(null, false, st, lt, wd, bar, trayLeft, w, gap);
        int right = Math.Max(lt.Right, st.Right);
        return x >= right || x + w <= st.Left;
    }

    internal static int Place(int? want, bool centered, Rectangle st, Rectangle lt, Rectangle wd, Native.RECT bar, int trayLeft, int w, int gap)
    {
        int right = Math.Max(lt.Right, st.Right), from = bar.L, to = trayLeft;
        if (wd.Width > 0) { if (wd.Left < st.Left) from = wd.Right; else if (wd.Left >= right) to = Math.Min(to, wd.Left); }
        int aMin = from + gap, aMax = st.Left - w - gap;    // left of Start
        int bMin = right + gap, bMax = to - w - gap;        // right of the icons
        bool a = aMax >= aMin, b = bMax >= bMin;
        if (!a && !b) return Math.Max(bar.L, bMax);
        if (want == null) return a && centered ? aMax : b ? bMin : aMax;
        int xa = Math.Max(aMin, Math.Min(aMax, want.Value)), xb = Math.Max(bMin, Math.Min(bMax, want.Value));
        if (!a) return xb;
        if (!b) return xa;
        return Math.Abs(xa - want.Value) <= Math.Abs(xb - want.Value) ? xa : xb;
    }

    static bool Centered() { return !Os.Classic && (Registry.GetValue(Adv, "TaskbarAl", 1) as int? ?? 1) != 0; }

    void TrackTaskbar()
    {
        AutomationElement root = null;
        var isStart = new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton");
        var isTask = new PropertyCondition(AutomationElement.ClassNameProperty, "Taskbar.TaskListButtonAutomationPeer");
        var isWidgets = new PropertyCondition(AutomationElement.AutomationIdProperty, "WidgetsButton");
        var cache = new CacheRequest();
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.AutomationElementMode = AutomationElementMode.None;
        var either = new OrCondition(isStart, isTask, isWidgets);
        Func<bool> scan = delegate
        {
            try
            {
                if (Os.Classic)
                {
                    Rectangle cs, cl;
                    int end;
                    if (!ScanClassic(tray, out cs, out cl, out end)) return false;
                    Publish(cs, cl, Rectangle.Empty, end);
                    return true;
                }
                if (root == null) root = AutomationElement.FromHandle(tray);
                AutomationElementCollection all;
                using (cache.Activate()) all = root.FindAll(TreeScope.Descendants, either);
                Rectangle s = Rectangle.Empty, last = Rectangle.Empty, wd = Rectangle.Empty;
                foreach (AutomationElement e in all)
                {
                    var r = R(e.Cached.BoundingRectangle);
                    if (e.Cached.AutomationId == "StartButton") s = r;
                    else if (e.Cached.AutomationId == "WidgetsButton") wd = r;
                    else if (r.Right > last.Right) last = r;
                }
                if (s.Width == 0) return false;
                Publish(s, last, wd, int.MaxValue);
                return true;
            }
            catch (Exception) { root = null; return false; } // elements vanish briefly while the taskbar redraws
        };
        bool ok = false, everFound = false;
        int misses = 0;
        while (true)
        {
            bool signaled = rescan.WaitOne(ok ? 5000 : 700); // 5 s: fallback for icons that come and go in the background
            if (!active) { ok = true; continue; }
            if (signaled) Thread.Sleep(250);
            ok = scan();
            everFound |= ok;
            if (!everFound && ++misses == 20) BeginInvoke((Action)WarnTaskbar);
            if (signaled) { Thread.Sleep(700); ok = scan(); } // position after the slide animation
        }
    }
    void Publish(Rectangle s, Rectangle last, Rectangle wd, int end)
    {
        bool changed;
        lock (gate)
        {
            changed = s != start || last != lastTask || wd != widgets || end != taskEnd;
            start = s; lastTask = last; widgets = wd; taskEnd = end;
        }
        if (changed) BeginInvoke((Action)Tick);
    }

    // Windows 10: Start is a window of its own; the app buttons are children of the task list window,
    // which spans the whole free area up to the toolbars and the notification area.
    internal static bool ScanClassic(IntPtr tray, out Rectangle start, out Rectangle last, out int end)
    {
        start = last = Rectangle.Empty;
        end = int.MaxValue;
        Native.RECT s, l;
        var startWindow = Native.FindWindowEx(tray, IntPtr.Zero, "Start", null);
        var rebar = Native.FindWindowEx(tray, IntPtr.Zero, "ReBarWindow32", null);
        var switcher = Native.FindWindowEx(rebar, IntPtr.Zero, "MSTaskSwWClass", null);
        var list = Native.FindWindowEx(switcher, IntPtr.Zero, "MSTaskListWClass", null);
        if (startWindow == IntPtr.Zero || list == IntPtr.Zero) return false;
        if (!Native.GetWindowRect(startWindow, out s) || !Native.GetWindowRect(list, out l)) return false;
        start = Rectangle.FromLTRB(s.L, s.T, s.R, s.B);
        // With no buttons the free area begins at the list, after the search box and task view.
        last = new Rectangle(l.L - 1, l.T, 1, l.B - l.T);
        end = l.R;
        var buttons = AutomationElement.FromHandle(list).FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        foreach (AutomationElement e in buttons)
        {
            var r = R(e.Current.BoundingRectangle);
            if (r.Width > 0 && r.Right <= l.R && r.Right > last.Right) last = r;
        }
        return true;
    }

    // The taskbar may have been replaced by another program; say so instead of staying invisible.
    void WarnTaskbar()
    {
        Warn(Lang.T("Görev çubuğu okunamadı. Görev çubuğunu değiştiren programlar desteklenmiyor.",
            "The taskbar could not be read. Programs that replace the taskbar are not supported."));
    }

    static void Warn(string message)
    {
        var icon = new NotifyIcon();
        icon.Icon = SystemIcons.Warning;
        icon.Text = "Claude Usage Bar";
        icon.Visible = true;
        icon.BalloonTipClosed += delegate { icon.Dispose(); };
        icon.ShowBalloonTip(10000, "Claude Usage Bar", message, ToolTipIcon.Warning);
    }

    static Rectangle R(System.Windows.Rect r)
    {
        return r.IsEmpty ? Rectangle.Empty : new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
    }

    void SignIn()
    {
        string cli = Fetcher.FindCli();
        if (signingIn || cli == null) return;
        signingIn = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            Fetcher.Login(cli);
            signingIn = false;
            nextFetch = DateTime.MinValue;
        });
    }

    void Fetch()
    {
        if (fetching) return;
        fetching = true;
        nextFetch = DateTime.Now.AddMinutes(5);
        ThreadPool.QueueUserWorkItem(delegate
        {
            string err;
            bool sign;
            var u = Fetcher.Run(out err, out sign);
            lock (gate)
            {
                error = err;
                needsLogin = sign;
                if (u != null) usage = u; else nextFetch = DateTime.Now.AddMinutes(1);
            }
            fetching = false;
        });
    }

    void Tick()
    {
        // When Explorer restarts, this window is destroyed together with the taskbar: start over.
        if (!Native.IsWindow(tray) || !Native.IsWindow(handle)) { timer.Stop(); Program.Restart(); return; }

        // While Claude is closed only this check runs: no window, no queries, no taskbar tracking.
        if (DateTime.Now >= nextCheck) { bool open = ClaudeWindow.Open(); if (open && !active) rescan.Set(); active = open; nextCheck = DateTime.Now.AddMilliseconds(900); }
        if (!active)
        {
            if (drawn != "") { Native.ShowWindow(handle, 0); drawn = ""; }
            return;
        }

        Usage u; string err; Rectangle st, lt, wd; int end; bool sign;
        lock (gate) { u = usage; err = error; st = start; lt = lastTask; wd = widgets; end = taskEnd; sign = needsLogin; }
        var now = DateTime.Now;
        bool passed = u != null && ((u.Session.Reset ?? now) < now || (u.Week.Reset ?? now) < now) && (now - u.At).TotalMinutes > 1;
        if (now >= nextFetch || passed) Fetch();
        if (st.Width == 0) return;

        Native.RECT tr; Native.GetWindowRect(tray, out tr);
        // Windows 10 bars are 40 px high, or 30 px with small icons: shrink to fit.
        float s = Math.Min(Native.GetDpiForWindow(tray) / 96f, (tr.B - tr.T) / 40f);
        int w = (int)Math.Round(Painter.W * s), h = (int)Math.Round(Painter.H * s), gap = (int)(4 * s);
        Native.RECT nr;
        int trayLeft = Native.GetWindowRect(Native.FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null), out nr) ? nr.L : tr.R;
        bool compact = !Fits(st, lt, wd, tr, Math.Min(trayLeft, end), w, gap);
        if (compact) w = (int)Math.Round(Painter.CompactW * s);
        bool centered = Centered();
        if (wasCentered != centered) { wasCentered = centered; rescan.Set(); }
        float? saved = centered ? centerX : leftX;
        int x = dragging ? Math.Max(tr.L, Math.Min(tr.R - w, dragX))
            : Place(saved == null ? (int?)null : (int)Math.Round(saved.Value * s), centered, st, lt, wd, tr, Math.Min(trayLeft, end), w, gap);
        int y = tr.T + (tr.B - tr.T - h) / 2;
        var screen = Screen.FromHandle(tray).Bounds;
        bool vertical = tr.B - tr.T > tr.R - tr.L;
        if (vertical && !warnedVertical) { warnedVertical = true; Warn(Lang.T("Dikey görev çubuğu desteklenmiyor. Görev çubuğunu alta veya üste taşı.", "A vertical taskbar is not supported. Move the taskbar to the bottom or top.")); }
        bool hide = vertical || y + h / 2 >= screen.Bottom || Fullscreen(screen);

        bool stale = u != null && (now - u.At).TotalMinutes > 20;
        bool light = (Registry.GetValue(Theme, "SystemUsesLightTheme", 0) as int? ?? 0) != 0;
        string key = string.Join("|", x, y, s, compact, sign, hide, stale, light, showUsed, hover, err != null, u == null ? "" : u.Session.Used + "/" + u.Week.Used);
        if (key != drawn)
        {
            drawn = key;
            if (hide) Native.ShowWindow(handle, 0);
            else
            {
                using (var b = Painter.Draw(u, u != null || err != null, stale, light, showUsed, hover, s, compact, sign)) Native.Update(handle, b, x, y);
                Native.ShowWindow(handle, 8);
            }
        }
        string t = sign ? err : Describe(u, err, stale);
        if (t != tipText) { tipText = t; tip.SetToolTip(this, t); }
    }

    static bool Fullscreen(Rectangle screen)
    {
        var f = Native.GetForegroundWindow();
        if (f == IntPtr.Zero) return false;
        var cls = new StringBuilder(64); Native.GetClassName(f, cls, 64);
        switch (cls.ToString())
        {
            case "Progman": case "WorkerW": case "Shell_TrayWnd": case "Windows.UI.Core.CoreWindow":
            case "XamlExplorerHostIslandWindow": case "ForegroundStaging": case "MultitaskingViewFrame": return false;
        }
        Native.RECT r; Native.GetWindowRect(f, out r);
        return r.L <= screen.Left && r.T <= screen.Top && r.R >= screen.Right && r.B >= screen.Bottom;
    }

    static string Describe(Usage u, string err, bool stale)
    {
        if (u == null) return err ?? Lang.T("Claude kullanımı okunuyor…", "Reading Claude usage…");
        string t = Lang.T("Claude kullanımı", "Claude usage") + "\n\n" + Describe(Lang.T("5 saatlik", "5-hour"), u.Session) + "\n" + Describe(Lang.T("Haftalık", "Weekly"), u.Week)
            + "\n\n" + Lang.T("Son güncelleme: ", "Updated: ") + u.At.ToString("t") + Lang.T(" (yenilemek için tıkla, taşımak için sürükle)", " (click to refresh, drag to move)");
        return err != null || stale ? t + "\n" + Lang.T("Güncellenemedi: ", "Update failed: ") + (err ?? Lang.T("eski veri", "old data")) : t;
    }

    static string Describe(string name, Limit l)
    {
        if (l.Used < 0) return name + Lang.T(": bilgi yok", ": no data");
        string t = name + ": " + Lang.Pct(l.Used) + Lang.T(" kullanıldı, ", " used, ") + Lang.Pct(100 - l.Used) + Lang.T(" kaldı", " left");
        if (l.Reset == null) return t;
        var left = l.Reset.Value - DateTime.Now;
        if (left < TimeSpan.Zero) return t + "\n   " + Lang.T("Yenileniyor…", "Refreshing…");
        string span = left.TotalDays >= 1 ? (int)left.TotalDays + Lang.T(" gün ", " d ") + left.Hours + Lang.T(" sa", " h")
            : left.TotalHours >= 1 ? left.Hours + Lang.T(" sa ", " h ") + left.Minutes + Lang.T(" dk", " min") : left.Minutes + Lang.T(" dk", " min");
        return t + "\n   " + Lang.T("Sıfırlanma: ", "Resets: ") + l.Reset.Value.ToString("d MMMM dddd ", CultureInfo.CurrentUICulture) + l.Reset.Value.ToString("t") + Lang.T(" (" + span + " sonra)", " (in " + span + ")");
    }
}

static class ClaudeWindow
{
    public static string ExeName = "claude.exe";

    static IntPtr known; // last window found; while it stays visible the others are not enumerated

    // Does the desktop app have an open (possibly minimized) window? Closing it to the tray hides the window.
    public static bool Open()
    {
        if (known != IntPtr.Zero && Native.IsWindowVisible(known) && IsClaude(known)) return true;
        known = IntPtr.Zero;
        Native.EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (!Native.IsWindowVisible(h) || Native.GetWindow(h, 4) != IntPtr.Zero || Native.GetWindowTextLength(h) == 0) return true;
            if ((Native.GetWindowLong(h, -20) & 0x80) != 0) return true; // tool window
            if (IsClaude(h)) known = h;
            return known == IntPtr.Zero;
        }, IntPtr.Zero);
        return known != IntPtr.Zero;
    }

    static bool IsClaude(IntPtr h)
    {
        uint pid; Native.GetWindowThreadProcessId(h, out pid);
        IntPtr p = Native.OpenProcess(0x1000, false, pid);
        if (p == IntPtr.Zero) return false;
        var sb = new StringBuilder(1024); int n = sb.Capacity;
        bool match = Native.QueryFullProcessImageName(p, 0, sb, ref n)
            && Path.GetFileName(sb.ToString()).Equals(ExeName, StringComparison.OrdinalIgnoreCase);
        Native.CloseHandle(p);
        return match;
    }
}
static class Program
{
    static Mutex mutex;

    [STAThread]
    static void Main(string[] args)
    {
        Native.SetProcessDpiAwarenessContext((IntPtr)(-4));
        if (args.Length == 1 && args[0] == "--test") { Environment.Exit(Tests.Run()); }
        if (args.Length == 4 && args[0] == "--preview")
        {
            Lang.Tr = args[2] == "tr";
            Preview(args[1], float.Parse(args[3], CultureInfo.InvariantCulture));
            return;
        }
        for (int i = 0; i + 1 < args.Length; i++) // for testing without closing Claude or signing out
        {
            if (args[i] == "--watch") ClaudeWindow.ExeName = args[i + 1];
            if (args[i] == "--cli") Fetcher.Override = args[i + 1];
        }
        // Used by install.cmd. Exit code: 0 signed in, 1 not signed in, 2 Claude Code not found.
        if (args.Length > 0 && args[0] == "--login")
        {
            string cli = Fetcher.FindCli();
            if (cli == null) Environment.Exit(2);
            if (Fetcher.LoggedIn(cli) == false) Fetcher.Login(cli);
            Environment.Exit(Fetcher.LoggedIn(cli) == false ? 1 : 0);
        }
        bool mine;
        mutex = new Mutex(true, "ClaudeUsageBar", out mine);
        if (!mine) return;
        if (Os.Build < Os.MinBuild)
        {
            MessageBox.Show(Lang.T("Bu program Windows 10 (1809) veya Windows 11 gerektirir.", "This program requires Windows 10 (1809) or Windows 11."), "Claude Usage Bar");
            return;
        }
        Application.EnableVisualStyles();
        IntPtr tray;
        while ((tray = Native.FindWindow("Shell_TrayWnd", null)) == IntPtr.Zero) Thread.Sleep(1000);
        var bar = new Bar(tray);
        Application.Run();
        GC.KeepAlive(bar);
    }

    public static void Restart()
    {
        mutex.ReleaseMutex(); mutex.Dispose();
        Process.Start(Application.ExecutablePath);
        Environment.Exit(0);
    }

    // Draws every color state into one picture, on a dark and a light taskbar.
    static void Preview(string path, float s)
    {
        int[,] v = { { 13, 21 }, { 55, 78 }, { 80, 49 }, { 100, 0 }, { 13, 85 }, { -1, -1 } };
        int n = v.GetLength(0), w = (int)Math.Round(Painter.W * s), h = (int)Math.Round(Painter.H * s);
        using (var b = new Bitmap(w * n, h * 2))
        using (var g = Graphics.FromImage(b))
        {
            for (int l = 0; l < 2; l++)
                for (int i = 0; i < n; i++)
                {
                    var u = new Usage(); u.Session.Used = v[i, 0]; u.Week.Used = v[i, 1];
                    var r = new Rectangle(i * w, l * h, w, h);
                    using (var br = new SolidBrush(l == 1 ? Color.FromArgb(238, 238, 238) : Color.FromArgb(28, 28, 28))) g.FillRectangle(br, r);
                    using (var p = Painter.Draw(u, true, i == 4, l == 1, i != 3, i == 1, s)) g.DrawImage(p, r);
                }
            b.Save(path, ImageFormat.Png);
        }
    }
}

static class Tests
{
    static int failed;

    static void Check(string name, object actual, object expected)
    {
        bool ok = Equals(actual, expected);
        if (!ok) failed++;
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + name + (ok ? "" : ": got " + actual + ", expected " + expected));
    }

    public static int Run()
    {
        int y = DateTime.Now.Year;
        var u = Usage.Parse("Current session: 13% used · resets Dec 29, 7:40am (Etc/GMT-3)\n"
            + "Current week (all models): 21% used · resets Jan 4, 2027, 3pm (Etc/GMT-3)\n\nLast 24h\n  93%  Start fresh");
        Check("session percent", u.Session.Used, 13);
        Check("session reset", u.Session.Reset, (DateTime?)new DateTime(y, 12, 29, 7, 40, 0));
        Check("week percent", u.Week.Used, 21);
        Check("week reset", u.Week.Reset, (DateTime?)new DateTime(2027, 1, 4, 15, 0, 0));

        u = Usage.Parse("Current session: 0% used\nCurrent week (all models): 100% used · resets 3pm (UTC)");
        Check("no reset time", u.Session.Reset, null);
        Check("reset does not leak from the next line", u.Session.Used, 0);
        Check("full week", u.Week.Used, 100);
        Check("time without a date is in the future", u.Week.Reset > DateTime.Now, true);
        Check("unknown text", Usage.Parse("Please run /login"), null);
        u = Usage.Parse("Current session: 3% used · 3h 17m of 5h · resets Dec 29, 9pm (Etc/GMT-3)\nCurrent week (all models): 24% used · day 2 of 7 · resets Jan 4, 2027, 3pm (Etc/GMT-3)");
        Check("newer text: session", u.Session.Used, 3);
        Check("newer text: session reset", u.Session.Reset, (DateTime?)new DateTime(y, 12, 29, 21, 0, 0));
        Check("newer text: week reset", u.Week.Reset, (DateTime?)new DateTime(2027, 1, 4, 15, 0, 0));
        Check("signed out", Fetcher.ParseLoggedIn("{ \"loggedIn\": false }"), (bool?)false);
        Check("signed in", Fetcher.ParseLoggedIn("{\"loggedIn\":true}"), (bool?)true);
        Check("no status", Fetcher.ParseLoggedIn("error"), null);

        var bar = new Native.RECT { L = 0, T = 1020, R = 1920, B = 1080 };
        Rectangle none = Rectangle.Empty, start = new Rectangle(0, 1020, 69, 60), last = new Rectangle(454, 1020, 55, 60);
        Rectangle cStart = new Rectangle(705, 1020, 69, 60), cLast = new Rectangle(1159, 1020, 55, 60);
        Check("left: after the icons", Bar.Place(null, false, start, last, none, bar, 1590, 252, 5), 514);
        Check("left: keeps a free spot", Bar.Place(1000, false, start, last, none, bar, 1590, 252, 5), 1000);
        Check("left: pushed off the icons", Bar.Place(200, false, start, last, none, bar, 1590, 252, 5), 514);
        Check("left: pushed off the clock", Bar.Place(1800, false, start, last, none, bar, 1590, 252, 5), 1333);
        Check("center: next to Start", Bar.Place(null, true, cStart, cLast, none, bar, 1590, 252, 5), 448);
        Check("center: either side", Bar.Place(1300, true, cStart, cLast, none, bar, 1590, 252, 5), 1300);
        Check("center: avoids widgets", Bar.Place(0, true, cStart, cLast, new Rectangle(0, 1020, 150, 60), bar, 1590, 252, 5), 155);
        Check("left: avoids widgets", Bar.Place(1500, false, start, last, new Rectangle(1440, 1020, 150, 60), bar, 1590, 252, 5), 1183);

        // Windows 10: the free area ends where the task list ends.
        Rectangle wStart = new Rectangle(0, 1040, 48, 40), wLast = new Rectangle(400, 1040, 48, 40);
        var wBar = new Native.RECT { L = 0, T = 1040, R = 1920, B = 1080 };
        Check("classic: after the icons", Bar.Place(null, false, wStart, wLast, none, wBar, 1700, 206, 4), 452);
        Check("classic: stops at the toolbars", Bar.Place(1600, false, wStart, wLast, none, wBar, 1500, 206, 4), 1290);
        Check("classic: full taskbar stays left of the clock", Bar.Place(null, false, wStart, new Rectangle(1600, 1040, 48, 40), none, wBar, 1700, 206, 4), 1490);

        Check("narrow taskbar: full gauge does not fit", Bar.Fits(wStart, new Rectangle(615, 1040, 48, 40), none, wBar, 835, 206, 4), false);
        Check("narrow taskbar: compact gauge fits", Bar.Fits(wStart, new Rectangle(615, 1040, 48, 40), none, wBar, 835, 122, 4), true);
        Check("wide taskbar: full gauge fits", Bar.Fits(wStart, wLast, none, wBar, 1700, 206, 4), true);

        Console.WriteLine(failed == 0 ? "all passed" : failed + " failed");
        return failed;
    }
}
static class Native
{
    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc p, uint pid, uint thread, uint flags);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint a, bool i, uint pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr p, int f, StringBuilder s, ref int n);
    public struct RECT { public int L, T, R, B; }
    struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }

    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string n);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref PT p, ref PT size, IntPtr src, ref PT sp, int key, ref BLEND b, int f);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

    public static void Update(IntPtr h, Bitmap b, int x, int y)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bmp = b.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, bmp);
        var p = new PT { X = x, Y = y }; var size = new PT { X = b.Width, Y = b.Height }; var zero = new PT();
        var blend = new BLEND { Alpha = 255, Format = 1 };
        UpdateLayeredWindow(h, screen, ref p, ref size, mem, ref zero, 0, ref blend, 2);
        SelectObject(mem, old); DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
    }
}
