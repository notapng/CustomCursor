// Cursor-Wechsler: setzt normale Auswahl (Arrow) und Linkauswahl (Hand) über die Windows-Einstellungen.
// Bewusst C# 5 / .NET Framework 4.x, damit build.cmd mit dem in Windows enthaltenen Compiler läuft.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Cursor-Wechsler")]
[assembly: AssemblyProduct("Cursor-Wechsler")]
[assembly: AssemblyVersion("1.0.0.0")]

static class Native
{
    public const uint SPI_SETCURSORS = 0x0057;
    // Undokumentiert: Zeigergröße setzen. Diesen Aufruf nutzt auch die Einstellungen-App.
    public const uint SPI_SETCURSORSIZE = 0x2029;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    public static extern bool SystemParametersInfo(uint action, uint uiParam, IntPtr pvParam, uint winIni);
    [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadImage(IntPtr inst, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    public static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int cx, int cy, uint step, IntPtr brush, uint flags);
    [DllImport("user32.dll")]
    public static extern bool DestroyCursor(IntPtr cursor);
    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    public static extern int SetWindowTheme(IntPtr hwnd, string app, string ids);

    public static IntPtr LoadCursorFile(string path, int size)
    {
        return LoadImage(IntPtr.Zero, path, 2 /*IMAGE_CURSOR*/, size, size, 0x10 /*LR_LOADFROMFILE*/);
    }
}

/// <summary>Wandelt zwei PNGs eines Roblox-Cursor-Packs in .cur-Dateien um.</summary>
static class Converter
{
    const int Native64 = 64;
    static readonly int[] Sizes = { 32, 48, 64, 96, 128 };

    sealed class Img
    {
        public int W, H;
        public byte[] Px; // BGRA, nicht vormultipliziert
    }

    static Img Load(byte[] png)
    {
        using (var ms = new MemoryStream(png))
        using (var src = new Bitmap(ms))
        {
            if (src.Width > 1024 || src.Height > 1024) throw new InvalidDataException("Das Bild ist größer als 1024 x 1024 Pixel.");
            var img = new Img { W = src.Width, H = src.Height, Px = new byte[src.Width * src.Height * 4] };
            using (var bmp = src.Clone(new Rectangle(0, 0, src.Width, src.Height), PixelFormat.Format32bppArgb))
            {
                var d = bmp.LockBits(new Rectangle(0, 0, img.W, img.H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                for (int y = 0; y < img.H; y++)
                    Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), img.Px, y * img.W * 4, img.W * 4);
                bmp.UnlockBits(d);
            }
            return img;
        }
    }

    /// <summary>Sichtbarer Bereich inklusive Klickpunkt.</summary>
    static Rectangle Bounds(Img i, int hx, int hy)
    {
        int l = hx, t = hy, r = hx, b = hy;
        for (int y = 0; y < i.H; y++)
            for (int x = 0; x < i.W; x++)
                if (i.Px[(y * i.W + x) * 4 + 3] != 0)
                {
                    if (x < l) l = x; if (x > r) r = x;
                    if (y < t) t = y; if (y > b) b = y;
                }
        return Rectangle.FromLTRB(l, t, r + 1, b + 1);
    }

    static Img Crop(Img s, int left, int top, int side)
    {
        var o = new Img { W = side, H = side, Px = new byte[side * side * 4] };
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int sx = left + x, sy = top + y;
                if (sx < s.W && sy < s.H) Array.Copy(s.Px, (sy * s.W + sx) * 4, o.Px, (y * side + x) * 4, 4);
            }
        return o;
    }

    static double Lanczos(double x)
    {
        x = Math.Abs(x);
        if (x < 1e-9) return 1;
        if (x >= 3) return 0;
        double p = Math.PI * x;
        return 3 * Math.Sin(p) * Math.Sin(p / 3) / (p * p);
    }

    /// <summary>Eine Richtung skalieren und dabei transponieren; zweimal angewendet ergibt das Endbild.</summary>
    static double[] Pass(double[] s, int from, int rows, int to)
    {
        var o = new double[to * rows * 4];
        double scale = (double)from / to, f = Math.Max(1, scale);
        for (int i = 0; i < to; i++)
        {
            double c = (i + 0.5) * scale;
            int a = Math.Max(0, (int)Math.Floor(c - 3 * f)), b = Math.Min(from, (int)Math.Ceiling(c + 3 * f));
            var w = new double[b - a];
            double sum = 0;
            for (int k = a; k < b; k++) sum += w[k - a] = Lanczos((k + 0.5 - c) / f);
            for (int row = 0; row < rows; row++)
                for (int ch = 0; ch < 4; ch++)
                {
                    double v = 0;
                    for (int k = a; k < b; k++) v += s[(row * from + k) * 4 + ch] * w[k - a];
                    o[(i * rows + row) * 4 + ch] = v / sum;
                }
        }
        return o;
    }

    static byte Clamp(double v) { return (byte)Math.Max(0, Math.Min(255, Math.Round(v))); }

    static byte[] Resize(Img s, int size)
    {
        if (s.W == size) return s.Px;
        var p = new double[s.Px.Length]; // vormultipliziert, sonst entstehen farbige Ränder
        for (int i = 0; i < p.Length; i += 4)
        {
            double a = s.Px[i + 3] / 255.0;
            p[i] = s.Px[i] * a; p[i + 1] = s.Px[i + 1] * a; p[i + 2] = s.Px[i + 2] * a; p[i + 3] = s.Px[i + 3];
        }
        p = Pass(Pass(p, s.W, s.W, size), s.W, size, size);
        var o = new byte[size * size * 4];
        for (int i = 0; i < o.Length; i += 4)
        {
            byte a = Clamp(p[i + 3]);
            if (a == 0) continue;
            o[i + 3] = a;
            for (int c = 0; c < 3; c++) o[i + c] = Clamp(p[i + c] * 255.0 / p[i + 3]);
        }
        return o;
    }

    static byte[] Dib(byte[] px, int n)
    {
        int stride = (n + 31) / 32 * 4;
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(n * n * 4 + stride * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            for (int y = n - 1; y >= 0; y--) w.Write(px, y * n * 4, n * 4);
            for (int y = n - 1; y >= 0; y--)
            {
                var m = new byte[stride];
                for (int x = 0; x < n; x++)
                    if (px[(y * n + x) * 4 + 3] == 0) m[x / 8] |= (byte)(0x80 >> (x % 8));
                w.Write(m);
            }
            w.Flush();
            return ms.ToArray();
        }
    }

    static byte[] Build(Img img, Rectangle box, int hx, int hy, int side)
    {
        int left = Math.Max(0, Math.Min(box.Left, img.W - side)), top = Math.Max(0, Math.Min(box.Top, img.H - side));
        var c = Crop(img, left, top, side);
        var data = Sizes.Select(n => Dib(Resize(c, n), n)).ToArray();
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write((short)0); w.Write((short)2); w.Write((short)Sizes.Length);
            int off = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++)
            {
                double f = (double)Sizes[i] / side;
                w.Write((byte)Sizes[i]); w.Write((byte)Sizes[i]); w.Write((short)0);
                w.Write((short)((hx - left + 0.5) * f)); w.Write((short)((hy - top + 0.5) * f));
                w.Write(data[i].Length); w.Write(off);
                off += data[i].Length;
            }
            foreach (var d in data) w.Write(d);
            w.Flush();
            return ms.ToArray();
        }
    }

    public static void Convert(byte[] normalPng, byte[] hoverPng, out byte[] normalCur, out byte[] hoverCur)
    {
        Img a = Load(normalPng), b = Load(hoverPng);
        // Roblox zeichnet den Cursor zentriert: Der Klickpunkt ist die Bildmitte.
        int ax = (a.W - 1) / 2, ay = (a.H - 1) / 2, bx = (b.W - 1) / 2, by = (b.H - 1) / 2;
        Rectangle ra = Bounds(a, ax, ay), rb = Bounds(b, bx, by);
        // Gleicher Ausschnitt für beide, damit die Figur beim Hover nicht springt.
        int side = new[] { Native64, ra.Width, ra.Height, rb.Width, rb.Height }.Max();
        normalCur = Build(a, ra, ax, ay, side);
        hoverCur = Build(b, rb, bx, by, side);
    }
}

sealed class CursorSet
{
    public string Name, Normal, Hover;
}

static class Library
{
    public static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets");

    static string Find(string dir, string stem)
    {
        return new[] { ".cur", ".ani" }.Select(e => Path.Combine(dir, stem + e)).FirstOrDefault(File.Exists);
    }

    public static List<CursorSet> Load()
    {
        var list = new List<CursorSet>();
        if (!Directory.Exists(Root)) return list;
        foreach (var d in Directory.GetDirectories(Root).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
        {
            var s = new CursorSet { Name = Path.GetFileName(d), Normal = Find(d, "normal"), Hover = Find(d, "hover") };
            if (s.Normal != null && s.Hover != null) list.Add(s);
        }
        return list;
    }

    public static string PrettyName(string file)
    {
        string n = Path.GetFileNameWithoutExtension(file);
        n = Regex.Replace(n, @"\s*\(\d+\)$", "");           // "name (1)"
        n = Regex.Replace(n, @"-[0-9a-f]{10}$", "");         // Kennung von custom-cursor.com
        n = Regex.Replace(n, @"-meme$", "");
        n = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Regex.Replace(n, @"[-_]+", " ").Trim());
        foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c.ToString(), "");
        n = n.Replace(",", "").Trim(' ', '.');
        return n.Length == 0 ? "Cursor" : n;
    }

    static byte[] ReadEntry(ZipArchive zip, string name)
    {
        var e = zip.Entries.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (e == null) throw new InvalidDataException("\"" + name + "\" fehlt.");
        if (e.Length > 5 * 1024 * 1024) throw new InvalidDataException("\"" + name + "\" ist zu groß.");
        using (var s = e.Open())
        using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
    }

    public static string ImportZip(string path)
    {
        byte[] n, h;
        using (var zip = ZipFile.OpenRead(path)) { n = ReadEntry(zip, "ArrowFarCursor.png"); h = ReadEntry(zip, "ArrowCursor.png"); }
        return Save(PrettyName(path), n, h);
    }

    public static string ImportPngs(string normal, string hover, string name)
    {
        return Save(name, File.ReadAllBytes(normal), File.ReadAllBytes(hover));
    }

    static string Save(string name, byte[] normal, byte[] hover)
    {
        byte[] nc, hc;
        try { Converter.Convert(normal, hover, out nc, out hc); }
        catch (ArgumentException) { throw new InvalidDataException("Die PNG-Datei ist beschädigt."); }
        // Gleicher Inhalt: nicht doppelt anlegen. Gleicher Name, anderer Inhalt: nummerieren.
        string free = name;
        for (int i = 2; ; i++)
        {
            string d = Path.Combine(Root, free);
            if (!Directory.Exists(d)) break;
            string en = Path.Combine(d, "normal.cur"), eh = Path.Combine(d, "hover.cur");
            if (File.Exists(en) && File.Exists(eh) && File.ReadAllBytes(en).SequenceEqual(nc) && File.ReadAllBytes(eh).SequenceEqual(hc)) return free;
            free = name + " " + i;
        }
        string dir = Path.Combine(Root, free);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "normal.cur"), nc);
        File.WriteAllBytes(Path.Combine(dir, "hover.cur"), hc);
        return free;
    }
}

/// <summary>Schreibt genau die Werte, die auch die Windows-Mauseinstellungen schreiben.</summary>
static class WindowsCursors
{
    const string Key = @"Control Panel\Cursors";
    const string Suffix = " (Cursor-Wechsler)";
    // Windows liest die Dateien bei jeder Anmeldung neu, deshalb liegt das aktive Set fest im Benutzerprofil.
    static readonly string Store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cursor-Wechsler");

    // Reihenfolge ist durch das Windows-Schemaformat vorgegeben.
    static readonly string[] Roles = { "Arrow", "Help", "AppStarting", "Wait", "Crosshair", "IBeam", "NWPen", "No", "SizeNS",
        "SizeWE", "SizeNWSE", "SizeNESW", "SizeAll", "UpArrow", "Hand", "Pin", "Person" };
    static readonly string[] Defaults = { "aero_arrow.cur", "aero_helpsel.cur", "aero_working.ani", "aero_busy.ani", "", "", "aero_pen.cur",
        "aero_unavail.cur", "aero_ns.cur", "aero_ew.cur", "aero_nwse.cur", "aero_nesw.cur", "aero_move.cur", "aero_up.cur",
        "aero_link.cur", "aero_pin.cur", "aero_person.cur" };

    public static int CurrentSize()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(Key))
        {
            object v = k == null ? null : k.GetValue("CursorBaseSize");
            return v is int ? (int)v : 32;
        }
    }

    public static string ActiveSet()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(Key))
        {
            string p = k == null ? null : k.GetValue("Arrow") as string;
            if (string.IsNullOrEmpty(p) || !p.StartsWith(Store + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            return Path.GetFileName(Path.GetDirectoryName(p));
        }
    }

    /// <returns>false, wenn Windows die gespeicherten Werte erst nach der nächsten Anmeldung übernimmt.</returns>
    public static bool Apply(CursorSet set, int size)
    {
        string dir = Path.Combine(Store, set.Name);
        Directory.CreateDirectory(dir);
        string n = Path.Combine(dir, Path.GetFileName(set.Normal)), h = Path.Combine(dir, Path.GetFileName(set.Hover));
        File.Copy(set.Normal, n, true);
        File.Copy(set.Hover, h, true);

        bool sized = SetSize(size);
        using (var k = Registry.CurrentUser.CreateSubKey(Key))
        {
            string scheme = set.Name + Suffix;
            k.SetValue("Arrow", n, RegistryValueKind.ExpandString);
            k.SetValue("Hand", h, RegistryValueKind.ExpandString);
            var all = Roles.Select(r => (k.GetValue(r, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string) ?? "");
            using (var s = k.CreateSubKey("Schemes")) s.SetValue(scheme, string.Join(",", all), RegistryValueKind.ExpandString);
            k.SetValue("", scheme);
            k.SetValue("Scheme Source", 1, RegistryValueKind.DWord); // 1 = eigenes Schema
        }
        return Reload() && sized;
    }

    public static bool Reset()
    {
        bool sized = SetSize(32);
        using (var k = Registry.CurrentUser.CreateSubKey(Key))
        {
            for (int i = 0; i < Roles.Length; i++)
                k.SetValue(Roles[i], Defaults[i] == "" ? "" : @"%SystemRoot%\cursors\" + Defaults[i], RegistryValueKind.ExpandString);
            using (var s = k.CreateSubKey("Schemes"))
                foreach (var v in s.GetValueNames().Where(x => x.EndsWith(Suffix))) s.DeleteValue(v);
            k.SetValue("", "Windows Default");
            k.SetValue("Scheme Source", 2, RegistryValueKind.DWord); // 2 = Systemschema
        }
        return Reload() && sized;
    }

    static bool SetSize(int size)
    {
        if (CurrentSize() == size) return true;
        bool ok = Native.SystemParametersInfo(Native.SPI_SETCURSORSIZE, 0, new IntPtr(size), 1);
        using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("CursorBaseSize", size, RegistryValueKind.DWord);
        // Stellung des Größenreglers in den Einstellungen: 1 = 32 px, danach je 16 px mehr.
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Accessibility"))
            k.SetValue("CursorSize", size / 16 - 1, RegistryValueKind.DWord);
        return ok;
    }

    static bool Reload()
    {
        return Native.SystemParametersInfo(Native.SPI_SETCURSORS, 0, IntPtr.Zero, 2 /*SPIF_SENDCHANGE*/);
    }
}

static class Theme
{
    public static readonly Color Back = Color.FromArgb(20, 22, 27), Card = Color.FromArgb(31, 34, 41), Line = Color.FromArgb(52, 57, 68),
        Stage = Color.FromArgb(92, 104, 122), Text = Color.FromArgb(236, 238, 242), Muted = Color.FromArgb(165, 172, 184),
        Accent = Color.FromArgb(37, 99, 220), Button = Color.FromArgb(48, 53, 64), Active = Color.FromArgb(64, 190, 120);
    public static float Scale = 1;
    public static int S(double v) { return (int)Math.Round(v * Scale); }

    public static Button MakeButton(string text, Color back)
    {
        var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = Text, UseVisualStyleBackColor = false };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.15f);
        return b;
    }
}

/// <summary>Karte mit beiden Vorschaubildern. Auf der Karte ist der echte Cursor des Sets aktiv, auf dem Knopf der Hover-Cursor.</summary>
sealed class CardView : Panel
{
    public readonly CursorSet Set;
    readonly Button apply;
    readonly Font title;
    IntPtr picNormal, picHover, live, liveHover;
    bool active;

    public CardView(CursorSet set, Action<CursorSet> onApply)
    {
        Set = set;
        DoubleBuffered = true;
        BackColor = Theme.Card;
        Size = new Size(Theme.S(264), Theme.S(222));
        Margin = new Padding(Theme.S(8));
        title = new Font("Segoe UI Semibold", 10.5f);
        int m = Theme.S(12);
        apply = Theme.MakeButton("Anwenden", Theme.Accent);
        apply.SetBounds(m, Height - m - Theme.S(34), Width - 2 * m, Theme.S(34));
        apply.AccessibleName = set.Name + " anwenden";
        apply.Click += delegate { onApply(Set); };
        Controls.Add(apply);
        picNormal = Native.LoadCursorFile(set.Normal, Theme.S(96));
        picHover = Native.LoadCursorFile(set.Hover, Theme.S(96));
    }

    public void SetPreviewSize(int size)
    {
        IntPtr a = live, b = liveHover;
        live = Native.LoadCursorFile(Set.Normal, Theme.S(size));
        liveHover = Native.LoadCursorFile(Set.Hover, Theme.S(size));
        Cursor = live == IntPtr.Zero ? Cursors.Default : new Cursor(live);
        apply.Cursor = liveHover == IntPtr.Zero ? Cursors.Hand : new Cursor(liveHover);
        Free(a); Free(b);
    }

    public bool Active
    {
        set
        {
            active = value;
            apply.Text = value ? "Aktiv" : "Anwenden";
            apply.BackColor = value ? Theme.Button : Theme.Accent;
            apply.FlatAppearance.MouseOverBackColor = ControlPaint.Light(apply.BackColor, 0.15f);
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int m = Theme.S(12), top = Theme.S(40), w = (Width - 3 * m) / 2, h = Theme.S(122), pic = Theme.S(96);
        var left = new Rectangle(m, top, w, h);
        var right = new Rectangle(2 * m + w, top, w, h);
        TextRenderer.DrawText(e.Graphics, Set.Name, title, new Rectangle(m, Theme.S(8), Width - 2 * m, Theme.S(26)), Theme.Text,
            TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        using (var b = new SolidBrush(Theme.Stage)) { e.Graphics.FillRectangle(b, left); e.Graphics.FillRectangle(b, right); }
        foreach (var p in new[] { Tuple.Create(left, "Normal"), Tuple.Create(right, "Hover") })
            TextRenderer.DrawText(e.Graphics, p.Item2, Font, new Rectangle(p.Item1.X, p.Item1.Bottom - Theme.S(22), w, Theme.S(20)), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        IntPtr dc = e.Graphics.GetHdc();
        Native.DrawIconEx(dc, left.X + (w - pic) / 2, top + Theme.S(4), picNormal, pic, pic, 0, IntPtr.Zero, 3);
        Native.DrawIconEx(dc, right.X + (w - pic) / 2, top + Theme.S(4), picHover, pic, pic, 0, IntPtr.Zero, 3);
        e.Graphics.ReleaseHdc(dc);
        int t = active ? Theme.S(2) : 1;
        using (var pen = new Pen(active ? Theme.Active : Theme.Line, t) { Alignment = PenAlignment.Inset })
            e.Graphics.DrawRectangle(pen, 0, 0, Width - (t == 1 ? 1 : 0), Height - (t == 1 ? 1 : 0));
    }

    static void Free(IntPtr h) { if (h != IntPtr.Zero) Native.DestroyCursor(h); }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Cursor = Cursors.Default;
            title.Dispose();
            Free(picNormal); Free(picHover); Free(live); Free(liveHover);
            picNormal = picHover = live = liveHover = IntPtr.Zero;
        }
        base.Dispose(disposing);
    }
}

sealed class MainForm : Form
{
    static readonly int[] SizeValues = { 32, 48, 64, 96, 128 };
    readonly FlowLayoutPanel flow = new FlowLayoutPanel();
    readonly ComboBox sizes = new ComboBox();
    readonly Label status = new Label();
    string fingerprint;
    bool ready;

    public MainForm()
    {
        Text = "Cursor-Wechsler";
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.CenterScreen;
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        ClientSize = new Size(Math.Min(Theme.S(1150), wa.Width - Theme.S(40)), Math.Min(Theme.S(590), wa.Height - Theme.S(60)));
        MinimumSize = new Size(Theme.S(640), Theme.S(400));
        AllowDrop = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Theme.S(56), WrapContents = false, Padding = new Padding(Theme.S(14), Theme.S(11), 0, 0) };
        var lbl = new Label { Text = "Größe", AutoSize = true, Margin = new Padding(Theme.S(2), Theme.S(8), Theme.S(6), 0) };
        sizes.DropDownStyle = ComboBoxStyle.DropDownList;
        sizes.FlatStyle = FlatStyle.Flat;
        sizes.BackColor = Theme.Button;
        sizes.ForeColor = Theme.Text;
        sizes.Width = Theme.S(170);
        sizes.Margin = new Padding(0, Theme.S(5), Theme.S(14), 0);
        sizes.Items.AddRange(new object[] { "32 px (Standard)", "48 px", "64 px (Original)", "96 px", "128 px" });
        bar.Controls.Add(lbl);
        bar.Controls.Add(sizes);
        AddBar(bar, "Importieren...", 118, delegate { PickFiles(); });
        AddBar(bar, "Ordner öffnen", 118, delegate { Try(delegate { Directory.CreateDirectory(Library.Root); Process.Start("explorer.exe", "\"" + Library.Root + "\""); }); });
        AddBar(bar, "Windows-Standard", 140, delegate { Reset(); });

        status.Dock = DockStyle.Bottom;
        status.Height = Theme.S(34);
        status.Padding = new Padding(Theme.S(16), 0, Theme.S(16), 0);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.ForeColor = Theme.Muted;
        status.AutoEllipsis = true;
        status.UseMnemonic = false;

        flow.Dock = DockStyle.Fill;
        flow.AutoScroll = true;
        flow.Padding = new Padding(Theme.S(8), 0, 0, Theme.S(8));
        Controls.Add(flow);
        Controls.Add(bar);
        Controls.Add(status);

        // Läuft schon ein Set, gilt dessen Größe; sonst die Originalgröße der Bilder.
        int idx = Array.IndexOf(SizeValues, WindowsCursors.ActiveSet() != null ? WindowsCursors.CurrentSize() : 64);
        sizes.SelectedIndex = idx < 0 ? 2 : idx;
        sizes.SelectedIndexChanged += delegate { SizeChangedByUser(); };
        DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        DragDrop += (s, e) => Import((string[])e.Data.GetData(DataFormats.FileDrop));
        Rebuild();
        Say("Zum Testen mit der Maus über eine Karte fahren, auf dem Knopf siehst du den Hover-Cursor.");
        ready = true;
    }

    static void AddBar(Control bar, string text, int width, EventHandler click)
    {
        var b = Theme.MakeButton(text, Theme.Button);
        b.Size = new Size(Theme.S(width), Theme.S(34));
        b.Margin = new Padding(0, 0, Theme.S(8), 0);
        b.Click += click;
        bar.Controls.Add(b);
    }

    int SelectedSize { get { return SizeValues[sizes.SelectedIndex]; } }
    void Say(string text) { status.ForeColor = Theme.Muted; status.Text = text; }

    void Try(Action a)
    {
        try { a(); }
        catch (Exception ex) { status.ForeColor = Color.FromArgb(255, 140, 130); status.Text = "Fehler: " + ex.Message; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int on = 1;
            Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); // dunkle Titelleiste
            Native.SetWindowTheme(flow.Handle, "DarkMode_Explorer", null);
        }
        catch (Exception) { } // nur Optik
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (ready && Fingerprint(Library.Load()) != fingerprint) Rebuild(); // im Explorer geändert
        else MarkActive();
    }

    static string Fingerprint(List<CursorSet> l)
    {
        return string.Join("|", l.Select(s => s.Name + File.GetLastWriteTimeUtc(s.Normal).Ticks + File.GetLastWriteTimeUtc(s.Hover).Ticks));
    }

    void Rebuild()
    {
        var sets = Library.Load();
        fingerprint = Fingerprint(sets);
        flow.SuspendLayout();
        var old = flow.Controls.Cast<Control>().ToArray();
        flow.Controls.Clear();
        foreach (var c in old) c.Dispose();
        foreach (var s in sets)
        {
            var card = new CardView(s, ApplySet);
            card.SetPreviewSize(SelectedSize);
            flow.Controls.Add(card);
        }
        if (sets.Count == 0)
            flow.Controls.Add(new Label { AutoSize = true, Margin = new Padding(Theme.S(12)), ForeColor = Theme.Muted,
                Text = "Keine Cursor gefunden. Falls du das Programm direkt aus der ZIP gestartet hast: bitte zuerst alles entpacken." });
        flow.ResumeLayout();
        MarkActive();
    }

    IEnumerable<CardView> Cards { get { return flow.Controls.OfType<CardView>(); } }

    void MarkActive()
    {
        string a = WindowsCursors.ActiveSet();
        foreach (var c in Cards) c.Active = string.Equals(c.Set.Name, a, StringComparison.OrdinalIgnoreCase);
    }

    void ApplySet(CursorSet set)
    {
        Try(delegate
        {
            bool live = WindowsCursors.Apply(set, SelectedSize);
            MarkActive();
            Say("\"" + set.Name + "\" ist eingestellt." + (live ? " Du kannst das Programm schließen." : " Vollständig sichtbar wird es nach dem nächsten Anmelden."));
        });
    }

    void SizeChangedByUser()
    {
        foreach (var c in Cards) c.SetPreviewSize(SelectedSize);
        string a = WindowsCursors.ActiveSet();
        var card = Cards.FirstOrDefault(c => string.Equals(c.Set.Name, a, StringComparison.OrdinalIgnoreCase));
        if (card != null) ApplySet(card.Set);
    }

    void Reset()
    {
        if (MessageBox.Show(this, "Alle Mauszeiger und die Größe auf den Windows-Standard zurücksetzen?", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        Try(delegate
        {
            bool live = WindowsCursors.Reset();
            MarkActive();
            Say("Windows-Standard ist wieder eingestellt." + (live ? "" : " Vollständig sichtbar wird es nach dem nächsten Anmelden."));
        });
    }

    void PickFiles()
    {
        using (var d = new OpenFileDialog { Multiselect = true, Title = "Cursor-Packs importieren", Filter = "Cursor-Pack (ZIP oder beide PNGs)|*.zip;*.png" })
            if (d.ShowDialog(this) == DialogResult.OK) Import(d.FileNames);
    }

    void Import(string[] files)
    {
        var done = new List<string>();
        var errors = new List<string>();
        var jobs = files.Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).Select(f => Tuple.Create(f, (Func<string>)(() => Library.ImportZip(f)))).ToList();
        // Einzelne PNGs: zusammen gehört, was im selben Ordner liegt.
        foreach (var g in files.Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).GroupBy(f => Path.GetDirectoryName(f)))
        {
            string n = g.FirstOrDefault(f => Path.GetFileName(f).Equals("ArrowFarCursor.png", StringComparison.OrdinalIgnoreCase));
            string h = g.FirstOrDefault(f => Path.GetFileName(f).Equals("ArrowCursor.png", StringComparison.OrdinalIgnoreCase));
            string dir = g.Key;
            jobs.Add(Tuple.Create(dir, (Func<string>)(() =>
            {
                if (n == null || h == null) throw new InvalidDataException("Bitte ArrowFarCursor.png und ArrowCursor.png zusammen auswählen.");
                return Library.ImportPngs(n, h, Library.PrettyName(Path.GetFileName(dir) + ".png"));
            })));
        }
        foreach (var j in jobs)
        {
            try { done.Add(j.Item2()); }
            catch (Exception ex) { errors.Add(Path.GetFileName(j.Item1) + ": " + ex.Message); }
        }
        Rebuild();
        if (jobs.Count == 0) errors.Add("Nur ZIP- oder PNG-Dateien werden unterstützt.");
        if (done.Count > 0) Say("Importiert: " + string.Join(", ", done));
        if (errors.Count > 0) MessageBox.Show(this, string.Join("\n", errors), "Import nicht möglich", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Ohne Fenster: --import a.zip ... | --apply "Name" [Größe] | --reset
        if (args.Length > 0)
        {
            try
            {
                if (args[0] == "--import") { foreach (var f in args.Skip(1)) Library.ImportZip(f); return 0; }
                if (args[0] == "--reset") { WindowsCursors.Reset(); return 0; }
                if (args[0] == "--apply" && args.Length > 1)
                {
                    var set = Library.Load().FirstOrDefault(s => s.Name.Equals(args[1], StringComparison.OrdinalIgnoreCase));
                    int size = args.Length > 2 ? int.Parse(args[2]) : 64;
                    if (set == null || size < 32 || size > 256 || size % 16 != 0) return 2;
                    WindowsCursors.Apply(set, size);
                    return 0;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            return 2;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;
        Application.Run(new MainForm());
        return 0;
    }
}
