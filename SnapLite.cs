//------------------------------------------------------------------------------
// SnapLite.cs — fast, ultra-lightweight, modern Windows screenshot utility
//
//   • Native-resolution, 32-bit captures (Per-Monitor DPI Aware V2 — no blur)
//   • Zero-delay background hotkey capture + dirty-region overlay rendering
//   • Custom global shortcut recorder (persisted) + silent tray startup mode
//   • Clipboard = zero disk writes; lossless PNG when saving
//
// BUILD (Windows 10/11, zero external dependencies):
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /optimize+ /win32icon:SnapLite.ico /out:SnapLite.exe SnapLite.cs
//   (Omit /win32icon:SnapLite.ico if compiling standalone — vector icon is built in)
//
// CLI FLAGS:
//   --background   Start hidden in the system tray (ideal for Windows startup)
//   --capture      Trigger a region capture immediately (or in running instance)
//------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);

    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string cls, string title);

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    public const int WM_APP_SHOW = 0x8001;
    public const int WM_APP_CAPTURE = 0x8002;
    public const string IpcWindowTitle = "SnapLite_IPC_Window_v2";

    [STAThread]
    static void Main(string[] args)
    {
        bool startHidden = false;
        bool captureNow = false;

        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--background" || a == "/background" || a == "--tray" || a == "/tray" || a == "--silent" || a == "/silent")
                    startHidden = true;
                else if (a == "--capture" || a == "/capture" || a == "--region" || a == "/region")
                    captureNow = true;
            }
        }

        bool createdNew;
        using (Mutex mutex = new Mutex(true, "Local\\SnapLite_SingleInstance_v2", out createdNew))
        {
            if (!createdNew)
            {
                IntPtr existing = FindWindowEx(new IntPtr(-3), IntPtr.Zero, null, IpcWindowTitle);
                if (existing != IntPtr.Zero)
                {
                    if (captureNow)
                        PostMessage(existing, WM_APP_CAPTURE, IntPtr.Zero, IntPtr.Zero);
                    else if (!startHidden)
                        PostMessage(existing, WM_APP_SHOW, IntPtr.Zero, IntPtr.Zero);
                }
                return;
            }

            try
            {
                SetProcessDpiAwarenessContext(new IntPtr(-4)); // PER_MONITOR_AWARE_V2
            }
            catch
            {
                try { SetProcessDPIAware(); }
                catch { }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SnapLiteApp(startHidden, captureNow));
        }
    }
}

enum DestMode { Clipboard = 0, File = 1, Ask = 2 }
enum CaptureMode { Region = 0, Full = 1, Window = 2 }

//------------------------------------------------------------------------------
// Persistent Settings & Windows Startup Integration
//------------------------------------------------------------------------------
static class AppSettings
{
    const string RegAppKey = @"Software\SnapLite";
    const string RegRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValueName = "SnapLite";

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    public static DestMode Dest = DestMode.Clipboard;
    public static CaptureMode HotkeyMode = CaptureMode.Region;
    public static bool HideDuringCapture = true;
    public static uint HotkeyModifiers = MOD_CONTROL | MOD_SHIFT;
    public static Keys HotkeyKey = Keys.S;

    public static void Load()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegAppKey, false))
            {
                if (k == null) return;

                object d = k.GetValue("Dest");
                if (d is int && (int)d >= 0 && (int)d <= 2)
                    Dest = (DestMode)(int)d;

                object m = k.GetValue("HotkeyMode");
                if (m is int && (int)m >= 0 && (int)m <= 2)
                    HotkeyMode = (CaptureMode)(int)m;

                object h = k.GetValue("HideDuringCapture");
                if (h is int)
                    HideDuringCapture = ((int)h) != 0;

                object hm = k.GetValue("HotkeyModifiers");
                object hk = k.GetValue("HotkeyKey");
                if (hm is int && hk is int)
                {
                    uint mods = (uint)(int)hm & 0x000F;
                    Keys key = (Keys)(int)hk;
                    if (IsValidShortcut(mods, key))
                    {
                        HotkeyModifiers = mods;
                        HotkeyKey = key;
                    }
                }
            }
        }
        catch { }
    }

    public static void Save()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RegAppKey))
            {
                if (k == null) return;
                k.SetValue("Dest", (int)Dest, RegistryValueKind.DWord);
                k.SetValue("HotkeyMode", (int)HotkeyMode, RegistryValueKind.DWord);
                k.SetValue("HideDuringCapture", HideDuringCapture ? 1 : 0, RegistryValueKind.DWord);
                k.SetValue("HotkeyModifiers", (int)(HotkeyModifiers & 0x000F), RegistryValueKind.DWord);
                k.SetValue("HotkeyKey", (int)HotkeyKey, RegistryValueKind.DWord);
            }
        }
        catch { }
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegRunKey, false))
            {
                if (k == null) return false;
                object v = k.GetValue(RunValueName);
                return v != null && v.ToString().Trim().Length > 0;
            }
        }
        catch { return false; }
    }

    public static bool SetAutoStart(bool enabled)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RegRunKey))
            {
                if (k == null) return false;
                if (enabled)
                    k.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\" --background", RegistryValueKind.String);
                else
                    k.DeleteValue(RunValueName, false);
                return true;
            }
        }
        catch { return false; }
    }

    public static bool IsValidShortcut(uint mods, Keys key)
    {
        if (key == Keys.None || key == Keys.Escape) return false;
        if (key == Keys.ControlKey || key == Keys.LControlKey || key == Keys.RControlKey) return false;
        if (key == Keys.ShiftKey || key == Keys.LShiftKey || key == Keys.RShiftKey) return false;
        if (key == Keys.Menu || key == Keys.LMenu || key == Keys.RMenu) return false;
        if (key == Keys.LWin || key == Keys.RWin) return false;

        bool standaloneAllowed = (key >= Keys.F1 && key <= Keys.F24) || key == Keys.Snapshot || key == Keys.Pause;
        return standaloneAllowed || (mods & 0x000F) != 0;
    }

    public static string[] GetShortcutTokens(uint mods, Keys key)
    {
        List<string> parts = new List<string>(5);
        if ((mods & MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((mods & MOD_SHIFT) != 0) parts.Add("Shift");
        if ((mods & MOD_ALT) != 0) parts.Add("Alt");
        if ((mods & MOD_WIN) != 0) parts.Add("Win");
        parts.Add(FormatKeyName(key));
        return parts.ToArray();
    }

    public static string FormatShortcut(uint mods, Keys key)
    {
        return string.Join(" + ", GetShortcutTokens(mods, key));
    }

    static string FormatKeyName(Keys k)
    {
        if (k >= Keys.D0 && k <= Keys.D9) return ((char)('0' + (k - Keys.D0))).ToString();
        if (k >= Keys.NumPad0 && k <= Keys.NumPad9) return "Num" + (k - Keys.NumPad0);
        switch (k)
        {
            case Keys.Snapshot: return "PrtSc";
            case Keys.Oemtilde: return "`";
            case Keys.OemMinus: return "-";
            case Keys.Oemplus: return "=";
            case Keys.OemOpenBrackets: return "[";
            case Keys.OemCloseBrackets: return "]";
            case Keys.OemPipe: return "\\";
            case Keys.OemSemicolon: return ";";
            case Keys.OemQuotes: return "'";
            case Keys.Oemcomma: return ",";
            case Keys.OemPeriod: return ".";
            case Keys.OemQuestion: return "/";
            case Keys.Back: return "Backspace";
            case Keys.Return: return "Enter";
            case Keys.Prior: return "PgUp";
            case Keys.Next: return "PgDn";
            case Keys.Space: return "Space";
            case Keys.Delete: return "Del";
            case Keys.Insert: return "Ins";
            default: return k.ToString();
        }
    }
}

//------------------------------------------------------------------------------
// Theme, Graphics & Memory Helpers
//------------------------------------------------------------------------------
static class Theme
{
    public static readonly Color Bg = Color.FromArgb(18, 20, 27);
    public static readonly Color WindowBorder = Color.FromArgb(44, 49, 64);
    public static readonly Color Card = Color.FromArgb(25, 28, 38);
    public static readonly Color CardBorder = Color.FromArgb(39, 44, 59);
    public static readonly Color Surface = Color.FromArgb(34, 38, 51);
    public static readonly Color SurfaceHover = Color.FromArgb(44, 50, 66);
    public static readonly Color SurfacePress = Color.FromArgb(29, 33, 45);
    public static readonly Color SurfaceBorder = Color.FromArgb(52, 59, 78);

    public static readonly Color Accent = Color.FromArgb(56, 189, 248);
    public static readonly Color AccentHover = Color.FromArgb(92, 204, 255);
    public static readonly Color AccentPress = Color.FromArgb(35, 168, 228);
    public static readonly Color AccentDim = Color.FromArgb(20, 50, 72);
    public static readonly Color AccentText = Color.FromArgb(125, 211, 252);
    public static readonly Color AccentInk = Color.FromArgb(9, 15, 26);

    public static readonly Color Text = Color.FromArgb(241, 245, 249);
    public static readonly Color TextDim = Color.FromArgb(148, 163, 184);
    public static readonly Color TextMuted = Color.FromArgb(100, 116, 139);
    public static readonly Color Success = Color.FromArgb(52, 211, 153);
    public static readonly Color Warning = Color.FromArgb(251, 191, 36);
    public static readonly Color DangerHover = Color.FromArgb(63, 29, 38);
    public static readonly Color DangerText = Color.FromArgb(248, 113, 113);
}

static class Gfx
{
    static string _uiFont;
    static string _displayFont;

    public static string UiFont
    {
        get
        {
            if (_uiFont == null) DetectFonts();
            return _uiFont;
        }
    }

    public static string DisplayFont
    {
        get
        {
            if (_displayFont == null) DetectFonts();
            return _displayFont;
        }
    }

    static void DetectFonts()
    {
        bool hasVarText = false;
        bool hasVarDisp = false;
        try
        {
            using (InstalledFontCollection ifc = new InstalledFontCollection())
            {
                FontFamily[] fams = ifc.Families;
                for (int i = 0; i < fams.Length; i++)
                {
                    string n = fams[i].Name;
                    if (n == "Segoe UI Variable Text") hasVarText = true;
                    else if (n == "Segoe UI Variable Display") hasVarDisp = true;
                }
            }
        }
        catch { }
        _uiFont = hasVarText ? "Segoe UI Variable Text" : "Segoe UI";
        _displayFont = hasVarDisp ? "Segoe UI Variable Display" : "Segoe UI Semibold";
    }

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern void ReleaseCapture();

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    [DllImport("kernel32.dll")]
    static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

    public static float GetDpiScale(Control c)
    {
        try
        {
            if (c != null && c.IsHandleCreated)
            {
                uint dpi = GetDpiForWindow(c.Handle);
                if (dpi >= 96 && dpi <= 480) return dpi / 96f;
            }
        }
        catch { }
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
        {
            return g.DpiX / 96f;
        }
    }

    public static int S(float px, float scale)
    {
        return (int)Math.Round(px * scale);
    }

    public static void TrimMemory()
    {
        try
        {
            BufferedGraphicsManager.Current.Invalidate();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, false);
            using (Process p = Process.GetCurrentProcess())
            {
                SetProcessWorkingSetSize(p.Handle, (IntPtr)(-1), (IntPtr)(-1));
            }
        }
        catch { }
    }

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        GraphicsPath p = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        if (d <= 0.5f)
        {
            p.AddRectangle(r);
            return p;
        }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void BeginDrag(Control c)
    {
        c.MouseDown += delegate(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Form f = c.FindForm();
            if (f == null) return;
            ReleaseCapture();
            SendMessage(f.Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
        };
    }
}

//------------------------------------------------------------------------------
// Vector Logo & Icon Renderer
//------------------------------------------------------------------------------
static class LogoArt
{
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);

    public static void DrawLogo(Graphics g, RectangleF bounds)
    {
        float size = Math.Min(bounds.Width, bounds.Height);
        float ox = bounds.X + (bounds.Width - size) * 0.5f;
        float oy = bounds.Y + (bounds.Height - size) * 0.5f;

        GraphicsState st = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TranslateTransform(ox, oy);

        float pad = Math.Max(0.5f, size * 0.04f);
        RectangleF card = new RectangleF(pad, pad, size - pad * 2f, size - pad * 2f);
        float rad = size * 0.24f;

        using (GraphicsPath bgPath = Gfx.RoundedRect(card, rad))
        {
            using (LinearGradientBrush bgBrush = new LinearGradientBrush(
                new PointF(card.X, card.Y),
                new PointF(card.Right, card.Bottom),
                Color.FromArgb(16, 24, 42),
                Color.FromArgb(11, 16, 29)))
            {
                g.FillPath(bgBrush, bgPath);
            }

            using (GraphicsPath clip = (GraphicsPath)bgPath.Clone())
            {
                g.SetClip(clip, CombineMode.Intersect);
                using (GraphicsPath glowPath = new GraphicsPath())
                {
                    glowPath.AddEllipse(-size * 0.1f, -size * 0.1f, size * 1.2f, size * 1.2f);
                    using (PathGradientBrush pgb = new PathGradientBrush(glowPath))
                    {
                        pgb.CenterColor = Color.FromArgb(42, 56, 189, 248);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, 56, 189, 248) };
                        g.FillPath(pgb, glowPath);
                    }
                }
                g.Restore(st);
                st = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TranslateTransform(ox, oy);
            }

            float borderW = size < 32 ? Math.Max(1.0f, size * 0.045f) : Math.Max(1.3f, size * 0.032f);
            RectangleF bCard = new RectangleF(
                card.X + borderW * 0.5f, card.Y + borderW * 0.5f,
                card.Width - borderW, card.Height - borderW);
            using (GraphicsPath bPath = Gfx.RoundedRect(bCard, Math.Max(1f, rad - borderW * 0.5f)))
            using (LinearGradientBrush rim = new LinearGradientBrush(
                new PointF(0, 0), new PointF(size, size),
                Color.FromArgb(225, 56, 189, 248),
                Color.FromArgb(110, 14, 165, 233)))
            using (Pen borderPen = new Pen(rim, borderW))
            {
                g.DrawPath(borderPen, bPath);
            }
        }

        float inset = size * 0.245f;
        float arm = size * 0.16f;
        float stroke = size <= 24 ? Math.Max(1.5f, size * 0.09f) : Math.Max(1.8f, size * 0.072f);
        float left = inset;
        float top = inset;
        float right = size - inset;
        float bottom = size - inset;

        using (Pen cornerPen = new Pen(Color.FromArgb(245, 248, 255), stroke))
        {
            cornerPen.StartCap = LineCap.Round;
            cornerPen.EndCap = LineCap.Round;
            cornerPen.LineJoin = LineJoin.Round;

            g.DrawLines(cornerPen, new PointF[] { new PointF(left, top + arm), new PointF(left, top), new PointF(left + arm, top) });
            g.DrawLines(cornerPen, new PointF[] { new PointF(right - arm, top), new PointF(right, top), new PointF(right, top + arm) });
            g.DrawLines(cornerPen, new PointF[] { new PointF(left, bottom - arm), new PointF(left, bottom), new PointF(left + arm, bottom) });
            g.DrawLines(cornerPen, new PointF[] { new PointF(right - arm, bottom), new PointF(right, bottom), new PointF(right, bottom - arm) });
        }

        float cx = size * 0.5f;
        float cy = size * 0.5f;
        float outerR = size * 0.138f;

        using (GraphicsPath haloPath = new GraphicsPath())
        {
            float hr = outerR * 1.85f;
            haloPath.AddEllipse(cx - hr, cy - hr, hr * 2f, hr * 2f);
            using (PathGradientBrush hBrush = new PathGradientBrush(haloPath))
            {
                hBrush.CenterColor = Color.FromArgb(95, 56, 189, 248);
                hBrush.SurroundColors = new Color[] { Color.FromArgb(0, 56, 189, 248) };
                g.FillPath(hBrush, haloPath);
            }
        }

        using (LinearGradientBrush core = new LinearGradientBrush(
            new PointF(cx - outerR, cy - outerR),
            new PointF(cx + outerR, cy + outerR),
            Color.FromArgb(145, 222, 255),
            Color.FromArgb(14, 165, 233)))
        {
            g.FillEllipse(core, cx - outerR, cy - outerR, outerR * 2f, outerR * 2f);
        }

        if (size >= 22)
        {
            float glintR = outerR * 0.30f;
            using (SolidBrush glint = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
            {
                g.FillEllipse(glint, cx - outerR * 0.44f, cy - outerR * 0.48f, glintR * 2f, glintR * 2f);
            }
        }

        g.Restore(st);
    }

    public static Icon CreateIcon(int size)
    {
        using (Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                DrawLogo(g, new RectangleF(0, 0, size, size));
            }
            IntPtr hIcon = bmp.GetHicon();
            try
            {
                using (Icon temp = Icon.FromHandle(hIcon))
                {
                    return (Icon)temp.Clone();
                }
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
    }
}

//------------------------------------------------------------------------------
// Base Window: Dark Chrome + Win11 Rounded Corners + Optional Instant Hide
//------------------------------------------------------------------------------
class ChromeForm : Form
{
    [DllImport("dwmapi.dll")]
    protected static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

    [DllImport("dwmapi.dll")]
    protected static extern int DwmFlush();

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        int round = 2;
        int noAnim = 1;
        int borderColor = ColorTranslator.ToWin32(Theme.WindowBorder);
        try
        {
            DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            DwmSetWindowAttribute(Handle, 33, ref round, 4);
            DwmSetWindowAttribute(Handle, 34, ref borderColor, 4);
            DwmSetWindowAttribute(Handle, 3, ref noAnim, 4); // Disable slow DWM fade transitions
        }
        catch { }
    }
}

//------------------------------------------------------------------------------
// Modern Owner-Drawn Controls (zero extra dependencies, low overhead)
//------------------------------------------------------------------------------
enum GlyphKind { None, Region, FullScreen, ActiveWindow, Minimize, Close, Copy, Save, Retake, Reset }
enum ButtonStyleKind { Primary, Secondary, Ghost, DangerGhost }

sealed class ModernButton : Control
{
    readonly ButtonStyleKind _style;
    readonly GlyphKind _glyph;
    readonly float _scale;
    bool _hover;
    bool _down;
    string _badgeText;
    Font _badgeFont;

    public string BadgeText
    {
        get { return _badgeText; }
        set { _badgeText = value; Invalidate(); }
    }

    public ModernButton(string text, float scale, ButtonStyleKind style, GlyphKind glyph)
    {
        _style = style;
        _glyph = glyph;
        _scale = scale;
        Text = text;
        Cursor = Cursors.Hand;
        TabStop = true;

        float fontSize = (style == ButtonStyleKind.Primary && glyph == GlyphKind.Region) ? 10.2f : 9.2f;
        Font = new Font(Gfx.UiFont, fontSize, style == ButtonStyleKind.Primary ? FontStyle.Bold : FontStyle.Regular);
        if (style == ButtonStyleKind.Primary && glyph == GlyphKind.Region)
            _badgeFont = new Font(Gfx.UiFont, 8.2f, FontStyle.Bold);

        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (Font != null) Font.Dispose();
            if (_badgeFont != null) _badgeFont.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float rad = Gfx.S(8f, _scale);

        Color fill = Color.Transparent;
        Color border = Color.Transparent;
        Color fg = Theme.Text;

        if (_style == ButtonStyleKind.Primary)
        {
            fill = _down ? Theme.AccentPress : (_hover ? Theme.AccentHover : Theme.Accent);
            border = Color.FromArgb(80, 255, 255, 255);
            fg = Theme.AccentInk;
        }
        else if (_style == ButtonStyleKind.Secondary)
        {
            fill = _down ? Theme.SurfacePress : (_hover ? Theme.SurfaceHover : Theme.Surface);
            border = _hover ? Color.FromArgb(72, 82, 108) : Theme.SurfaceBorder;
            fg = Theme.Text;
        }
        else if (_style == ButtonStyleKind.DangerGhost)
        {
            fill = _hover ? Theme.DangerHover : Color.Transparent;
            fg = _hover ? Theme.DangerText : Theme.TextDim;
        }
        else
        {
            fill = _hover ? Theme.Surface : Color.Transparent;
            fg = _hover ? Theme.Text : Theme.TextDim;
        }

        using (GraphicsPath gp = Gfx.RoundedRect(r, rad))
        {
            if (fill != Color.Transparent)
            {
                using (SolidBrush br = new SolidBrush(fill))
                    g.FillPath(br, gp);
            }
            if (border != Color.Transparent)
            {
                using (Pen pen = new Pen(border, 1f))
                    g.DrawPath(pen, gp);
            }
        }

        if (_glyph != GlyphKind.None && string.IsNullOrEmpty(Text))
        {
            float gs = Gfx.S(12f, _scale);
            DrawGlyph(g, _glyph, new RectangleF((Width - gs) * 0.5f, (Height - gs) * 0.5f, gs, gs), fg);
            return;
        }

        float padX = Gfx.S(14f, _scale);
        float glyphSize = _glyph == GlyphKind.None ? 0f : Gfx.S(14f, _scale);
        float gap = _glyph == GlyphKind.None ? 0f : Gfx.S(8f, _scale);

        Size textSz = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding);

        if (!string.IsNullOrEmpty(_badgeText) && _badgeFont != null)
        {
            float leftX = padX;
            if (_glyph != GlyphKind.None)
            {
                DrawGlyph(g, _glyph, new RectangleF(leftX, (Height - glyphSize) * 0.5f, glyphSize, glyphSize), fg);
                leftX += glyphSize + gap;
            }
            TextRenderer.DrawText(g, Text, Font, new Point((int)leftX, (Height - textSz.Height) / 2), fg, TextFormatFlags.NoPadding);

            Size bSz = TextRenderer.MeasureText(g, _badgeText, _badgeFont, Size.Empty, TextFormatFlags.NoPadding);
            int bw = bSz.Width + Gfx.S(14f, _scale);
            int bh = Gfx.S(22f, _scale);
            RectangleF br = new RectangleF(Width - padX - bw, (Height - bh) * 0.5f, bw, bh);
            using (GraphicsPath bp = Gfx.RoundedRect(br, Gfx.S(5f, _scale)))
            using (SolidBrush bFill = new SolidBrush(Color.FromArgb(46, 8, 16, 30)))
            {
                g.FillPath(bFill, bp);
            }
            TextRenderer.DrawText(g, _badgeText, _badgeFont,
                new Rectangle((int)br.X, (int)br.Y, (int)br.Width, (int)br.Height),
                fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        else
        {
            float totalW = glyphSize + gap + textSz.Width;
            float startX = (Width - totalW) * 0.5f;
            if (_glyph != GlyphKind.None)
            {
                DrawGlyph(g, _glyph, new RectangleF(startX, (Height - glyphSize) * 0.5f, glyphSize, glyphSize), fg);
                startX += glyphSize + gap;
            }
            TextRenderer.DrawText(g, Text, Font, new Point((int)Math.Round(startX), (Height - textSz.Height) / 2), fg, TextFormatFlags.NoPadding);
        }
    }

    static void DrawGlyph(Graphics g, GlyphKind kind, RectangleF b, Color color)
    {
        float stroke = Math.Max(1.4f, b.Width * 0.12f);
        using (Pen p = new Pen(color, stroke))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;

            if (kind == GlyphKind.Region)
            {
                float arm = b.Width * 0.28f;
                g.DrawLines(p, new PointF[] { new PointF(b.X, b.Y + arm), new PointF(b.X, b.Y), new PointF(b.X + arm, b.Y) });
                g.DrawLines(p, new PointF[] { new PointF(b.Right - arm, b.Y), new PointF(b.Right, b.Y), new PointF(b.Right, b.Y + arm) });
                g.DrawLines(p, new PointF[] { new PointF(b.X, b.Bottom - arm), new PointF(b.X, b.Bottom), new PointF(b.X + arm, b.Bottom) });
                g.DrawLines(p, new PointF[] { new PointF(b.Right - arm, b.Bottom), new PointF(b.Right, b.Bottom), new PointF(b.Right, b.Bottom - arm) });
                float c = b.Width * 0.18f;
                g.DrawLine(p, b.X + b.Width * 0.5f - c, b.Y + b.Height * 0.5f, b.X + b.Width * 0.5f + c, b.Y + b.Height * 0.5f);
                g.DrawLine(p, b.X + b.Width * 0.5f, b.Y + b.Height * 0.5f - c, b.X + b.Width * 0.5f, b.Y + b.Height * 0.5f + c);
            }
            else if (kind == GlyphKind.FullScreen)
            {
                RectangleF mon = new RectangleF(b.X, b.Y + b.Height * 0.08f, b.Width, b.Height * 0.68f);
                using (GraphicsPath gp = Gfx.RoundedRect(mon, b.Width * 0.12f))
                    g.DrawPath(p, gp);
                float mid = b.X + b.Width * 0.5f;
                g.DrawLine(p, mid, mon.Bottom, mid, b.Bottom - b.Height * 0.06f);
                g.DrawLine(p, mid - b.Width * 0.22f, b.Bottom - b.Height * 0.06f, mid + b.Width * 0.22f, b.Bottom - b.Height * 0.06f);
            }
            else if (kind == GlyphKind.ActiveWindow)
            {
                RectangleF win = new RectangleF(b.X, b.Y + b.Height * 0.08f, b.Width, b.Height * 0.84f);
                using (GraphicsPath gp = Gfx.RoundedRect(win, b.Width * 0.14f))
                    g.DrawPath(p, gp);
                g.DrawLine(p, win.X, win.Y + win.Height * 0.30f, win.Right, win.Y + win.Height * 0.30f);
            }
            else if (kind == GlyphKind.Minimize)
            {
                float y = b.Y + b.Height * 0.55f;
                g.DrawLine(p, b.X + b.Width * 0.12f, y, b.Right - b.Width * 0.12f, y);
            }
            else if (kind == GlyphKind.Close)
            {
                float m = b.Width * 0.16f;
                g.DrawLine(p, b.X + m, b.Y + m, b.Right - m, b.Bottom - m);
                g.DrawLine(p, b.Right - m, b.Y + m, b.X + m, b.Bottom - m);
            }
            else if (kind == GlyphKind.Copy)
            {
                float w = b.Width * 0.62f;
                RectangleF back = new RectangleF(b.X + b.Width * 0.05f, b.Y + b.Height * 0.05f, w, w);
                RectangleF front = new RectangleF(b.Right - w - b.Width * 0.05f, b.Bottom - w - b.Height * 0.05f, w, w);
                using (GraphicsPath gp1 = Gfx.RoundedRect(front, b.Width * 0.10f))
                    g.DrawPath(p, gp1);
                g.DrawLine(p, back.X, back.Y + w * 0.7f, back.X, back.Y);
                g.DrawLine(p, back.X, back.Y, back.X + w * 0.7f, back.Y);
            }
            else if (kind == GlyphKind.Save)
            {
                float mid = b.X + b.Width * 0.5f;
                g.DrawLine(p, mid, b.Y + b.Height * 0.10f, mid, b.Y + b.Height * 0.66f);
                g.DrawLine(p, mid - b.Width * 0.22f, b.Y + b.Height * 0.44f, mid, b.Y + b.Height * 0.68f);
                g.DrawLine(p, mid + b.Width * 0.22f, b.Y + b.Height * 0.44f, mid, b.Y + b.Height * 0.68f);
                g.DrawLines(p, new PointF[] {
                    new PointF(b.X + b.Width * 0.10f, b.Y + b.Height * 0.72f),
                    new PointF(b.X + b.Width * 0.10f, b.Bottom - b.Height * 0.08f),
                    new PointF(b.Right - b.Width * 0.10f, b.Bottom - b.Height * 0.08f),
                    new PointF(b.Right - b.Width * 0.10f, b.Y + b.Height * 0.72f)
                });
            }
            else if (kind == GlyphKind.Retake || kind == GlyphKind.Reset)
            {
                RectangleF arc = new RectangleF(b.X + b.Width * 0.10f, b.Y + b.Height * 0.10f, b.Width * 0.80f, b.Height * 0.80f);
                g.DrawArc(p, arc, 40, 270);
                g.DrawLine(p, b.Right - b.Width * 0.12f, b.Y + b.Height * 0.14f, b.Right - b.Width * 0.12f, b.Y + b.Height * 0.40f);
                g.DrawLine(p, b.Right - b.Width * 0.36f, b.Y + b.Height * 0.34f, b.Right - b.Width * 0.12f, b.Y + b.Height * 0.40f);
            }
        }
    }
}

sealed class SegmentedControl : Control
{
    readonly string[] _items;
    readonly float _scale;
    int _selectedIndex;
    int _hoverIndex = -1;

    public event EventHandler SelectedIndexChanged;

    public int SelectedIndex
    {
        get { return _selectedIndex; }
        set
        {
            if (value >= 0 && value < _items.Length && _selectedIndex != value)
            {
                _selectedIndex = value;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }
    }

    public SegmentedControl(string[] items, int selected, float scale)
    {
        _items = items;
        _selectedIndex = selected;
        _scale = scale;
        Cursor = Cursors.Hand;
        Font = new Font(Gfx.UiFont, 8.8f);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Font != null) Font.Dispose();
        base.Dispose(disposing);
    }

    int HitTest(int x)
    {
        int pad = Gfx.S(3, _scale);
        float w = (Width - pad * 2f) / _items.Length;
        int idx = (int)((x - pad) / w);
        return (idx >= 0 && idx < _items.Length) ? idx : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int idx = HitTest(e.X);
        if (idx != _hoverIndex) { _hoverIndex = idx; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoverIndex != -1) { _hoverIndex = -1; Invalidate(); }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            int idx = HitTest(e.X);
            if (idx >= 0) SelectedIndex = idx;
        }
        base.OnMouseDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        RectangleF outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (GraphicsPath gp = Gfx.RoundedRect(outer, Gfx.S(9f, _scale)))
        using (SolidBrush bg = new SolidBrush(Theme.Bg))
        using (Pen pen = new Pen(Theme.CardBorder, 1f))
        {
            g.FillPath(bg, gp);
            g.DrawPath(pen, gp);
        }

        float pad = Gfx.S(3f, _scale);
        float segW = (Width - pad * 2f) / _items.Length;
        float segH = Height - pad * 2f;

        for (int i = 0; i < _items.Length; i++)
        {
            RectangleF r = new RectangleF(pad + i * segW, pad, segW, segH);
            bool sel = i == _selectedIndex;
            bool hov = i == _hoverIndex;

            if (sel || hov)
            {
                RectangleF pill = new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
                using (GraphicsPath pp = Gfx.RoundedRect(pill, Gfx.S(6.5f, _scale)))
                using (SolidBrush fill = new SolidBrush(sel ? Theme.AccentDim : Theme.Surface))
                {
                    g.FillPath(fill, pp);
                    if (sel)
                    {
                        using (Pen ap = new Pen(Color.FromArgb(145, Theme.Accent), 1f))
                            g.DrawPath(ap, pp);
                    }
                }
            }

            Color tc = sel ? Theme.AccentText : (hov ? Theme.Text : Theme.TextDim);
            TextRenderer.DrawText(g, _items[i], Font,
                new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height),
                tc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }
}

sealed class ToggleSwitch : Control
{
    readonly float _scale;
    bool _checked;
    bool _hover;

    public event EventHandler CheckedChanged;

    public bool Checked
    {
        get { return _checked; }
        set
        {
            if (_checked != value)
            {
                _checked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }
    }

    public ToggleSwitch(string text, bool isChecked, float scale)
    {
        Text = text;
        _checked = isChecked;
        _scale = scale;
        Cursor = Cursors.Hand;
        Font = new Font(Gfx.UiFont, 9f);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Font != null) Font.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Checked = !Checked; base.OnMouseClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float sw = Gfx.S(34f, _scale);
        float sh = Gfx.S(18f, _scale);
        float sx = Width - sw - 1f;
        float sy = (Height - sh) * 0.5f;

        Color labelCol = _hover ? Theme.Text : Theme.TextDim;
        TextRenderer.DrawText(g, Text, Font,
            new Rectangle(0, 0, (int)sx - Gfx.S(8, _scale), Height),
            labelCol, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        RectangleF track = new RectangleF(sx, sy, sw, sh);
        using (GraphicsPath tp = Gfx.RoundedRect(track, sh * 0.5f))
        using (SolidBrush tb = new SolidBrush(_checked ? Theme.Accent : (_hover ? Theme.SurfaceHover : Theme.Surface)))
        {
            g.FillPath(tb, tp);
            if (!_checked)
            {
                using (Pen bp = new Pen(Theme.SurfaceBorder, 1f))
                    g.DrawPath(bp, tp);
            }
        }

        float pad = Gfx.S(2.6f, _scale);
        float knobD = sh - pad * 2f;
        float knobX = _checked ? (track.Right - pad - knobD) : (track.X + pad);
        using (SolidBrush kb = new SolidBrush(_checked ? Theme.AccentInk : Theme.Text))
        {
            g.FillEllipse(kb, knobX, sy + pad, knobD, knobD);
        }
    }
}

sealed class HotkeyRecorderBox : Control
{
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    readonly float _scale;
    readonly Font _keyFont;
    readonly Font _hintFont;
    uint _mods;
    Keys _key;
    bool _recording;
    bool _hover;

    public event EventHandler RecordingStarted;
    public event EventHandler RecordingCancelled;
    public event Action<uint, Keys> ShortcutCaptured;

    public HotkeyRecorderBox(uint mods, Keys key, float scale)
    {
        _mods = mods;
        _key = key;
        _scale = scale;
        _keyFont = new Font(Gfx.UiFont, 8.3f, FontStyle.Bold);
        _hintFont = new Font(Gfx.UiFont, 8.6f);
        Cursor = Cursors.Hand;
        TabStop = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _keyFont.Dispose();
            _hintFont.Dispose();
        }
        base.Dispose(disposing);
    }

    public void SetShortcut(uint mods, Keys key)
    {
        _mods = mods;
        _key = key;
        _recording = false;
        Invalidate();
    }

    public void StopRecording()
    {
        if (_recording)
        {
            _recording = false;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        if (!_recording)
        {
            _recording = true;
            Invalidate();
            if (RecordingStarted != null) RecordingStarted(this, EventArgs.Empty);
        }
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        if (_recording)
        {
            _recording = false;
            Invalidate();
            if (RecordingCancelled != null) RecordingCancelled(this, EventArgs.Empty);
        }
    }

    protected override bool IsInputKey(Keys keyData)
    {
        return _recording || base.IsInputKey(keyData);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_recording)
        {
            HandleCapturedKey(keyData);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (_recording && e.KeyCode == Keys.Snapshot)
        {
            HandleCapturedKey(e.KeyData);
            e.Handled = true;
            return;
        }
        base.OnKeyUp(e);
    }

    void HandleCapturedKey(Keys keyData)
    {
        Keys key = keyData & Keys.KeyCode;
        if (key == Keys.Escape)
        {
            _recording = false;
            Invalidate();
            if (RecordingCancelled != null) RecordingCancelled(this, EventArgs.Empty);
            return;
        }

        uint mods = 0;
        if ((keyData & Keys.Control) != 0) mods |= AppSettings.MOD_CONTROL;
        if ((keyData & Keys.Shift) != 0) mods |= AppSettings.MOD_SHIFT;
        if ((keyData & Keys.Alt) != 0) mods |= AppSettings.MOD_ALT;
        if ((GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0)
            mods |= AppSettings.MOD_WIN;

        if (!AppSettings.IsValidShortcut(mods, key))
            return;

        _recording = false;
        Invalidate();
        if (ShortcutCaptured != null) ShortcutCaptured(mods, key);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        RectangleF box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (GraphicsPath gp = Gfx.RoundedRect(box, Gfx.S(8f, _scale)))
        using (SolidBrush bg = new SolidBrush(_recording ? Theme.AccentDim : (_hover ? Theme.SurfaceHover : Theme.Bg)))
        using (Pen bp = new Pen(_recording ? Theme.Accent : (_hover ? Theme.SurfaceBorder : Theme.CardBorder), _recording ? 1.4f : 1f))
        {
            g.FillPath(bg, gp);
            g.DrawPath(bp, gp);
        }

        if (_recording)
        {
            TextRenderer.DrawText(g, "Press keys… (Esc cancel)", _hintFont,
                new Rectangle(0, 0, Width, Height), Theme.AccentText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return;
        }

        string[] tokens = AppSettings.GetShortcutTokens(_mods, _key);
        int capPadX = Gfx.S(7, _scale);
        int capH = Gfx.S(20, _scale);
        int plusW = Gfx.S(11, _scale);
        int totalW = 0;

        int[] widths = new int[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            Size sz = TextRenderer.MeasureText(g, tokens[i], _keyFont, Size.Empty, TextFormatFlags.NoPadding);
            widths[i] = Math.Max(Gfx.S(22, _scale), sz.Width + capPadX * 2);
            totalW += widths[i];
            if (i < tokens.Length - 1) totalW += plusW;
        }

        float x = (Width - totalW) * 0.5f;
        float y = (Height - capH) * 0.5f;

        for (int i = 0; i < tokens.Length; i++)
        {
            RectangleF cap = new RectangleF(x, y, widths[i], capH);
            using (GraphicsPath cp = Gfx.RoundedRect(cap, Gfx.S(5f, _scale)))
            using (SolidBrush cbg = new SolidBrush(Theme.Surface))
            using (Pen cbd = new Pen(Theme.SurfaceBorder, 1f))
            {
                g.FillPath(cbg, cp);
                g.DrawPath(cbd, cp);
            }
            TextRenderer.DrawText(g, tokens[i], _keyFont,
                new Rectangle((int)cap.X, (int)cap.Y, (int)cap.Width, (int)cap.Height),
                Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            x += widths[i];
            if (i < tokens.Length - 1)
            {
                TextRenderer.DrawText(g, "+", _hintFont,
                    new Rectangle((int)x, (int)y, plusW, capH),
                    Theme.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                x += plusW;
            }
        }
    }
}

sealed class DarkColorTable : ProfessionalColorTable
{
    public override Color MenuBorder { get { return Theme.WindowBorder; } }
    public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
    public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
    public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
    public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
    public override Color MenuItemSelected { get { return Theme.SurfaceHover; } }
    public override Color MenuItemSelectedGradientBegin { get { return Theme.SurfaceHover; } }
    public override Color MenuItemSelectedGradientEnd { get { return Theme.SurfaceHover; } }
    public override Color MenuItemBorder { get { return Theme.SurfaceBorder; } }
    public override Color SeparatorDark { get { return Theme.CardBorder; } }
    public override Color SeparatorLight { get { return Theme.CardBorder; } }
}

//------------------------------------------------------------------------------
// Capture Engine
//------------------------------------------------------------------------------
static class CaptureTools
{
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr h, out RECT r);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int size);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    public static Bitmap CaptureVirtualScreen()
    {
        Rectangle vs = SystemInformation.VirtualScreen;
        Bitmap bmp = new Bitmap(Math.Max(vs.Width, 1), Math.Max(vs.Height, 1), PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(vs.X, vs.Y, 0, 0, new Size(vs.Width, vs.Height), CopyPixelOperation.SourceCopy);
        }
        return bmp;
    }

    public static Bitmap CaptureActiveWindow(out string error)
    {
        error = null;
        IntPtr h = GetForegroundWindow();
        if (h == IntPtr.Zero)
        {
            error = "No active window found.";
            return null;
        }

        RECT r = new RECT();
        if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(RECT))) != 0)
        {
            if (!GetWindowRect(h, out r))
            {
                error = "Could not read window bounds.";
                return null;
            }
        }

        int w = r.Right - r.Left;
        int hh = r.Bottom - r.Top;
        if (r.Left < -30000 || w <= 0 || hh <= 0)
        {
            error = "That window is minimized — restore it first.";
            return null;
        }

        Bitmap bmp = new Bitmap(w, hh, PixelFormat.Format32bppRgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(r.Left, r.Top, 0, 0, new Size(w, hh), CopyPixelOperation.SourceCopy);
        }
        return bmp;
    }

    public static void CopyToClipboard(Bitmap bmp)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                DataObject data = new DataObject();
                data.SetImage(bmp);
                using (MemoryStream ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    ms.Position = 0;
                    data.SetData("PNG", ms);
                    Clipboard.SetDataObject(data, true);
                }
                return;
            }
            catch (ExternalException)
            {
                if (attempt >= 5) throw;
                Thread.Sleep(80);
            }
        }
    }

    public static bool SaveAsPng(Bitmap bmp, IWin32Window owner)
    {
        using (SaveFileDialog dlg = new SaveFileDialog())
        {
            dlg.Title = "Save screenshot";
            dlg.Filter = "PNG image (lossless)|*.png";
            dlg.FileName = "Snap " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss") + ".png";
            if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
            bmp.Save(dlg.FileName, ImageFormat.Png);
            return true;
        }
    }
}

//------------------------------------------------------------------------------
// Fast Dirty-Region Overlay
//------------------------------------------------------------------------------
sealed class RegionOverlay : Form
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

    readonly Bitmap _shot;
    readonly Font _hintFont;
    readonly Font _badgeFont;
    readonly SolidBrush _dimBrush;
    readonly SolidBrush _pillBgBrush;
    readonly SolidBrush _textBrush;
    readonly Pen _pillBorderPen;
    readonly Pen _accentPen;
    readonly Pen _cornerPen;

    Point _start;
    Point _end;
    bool _dragging;
    bool _hasDragged;
    bool _dimInitialized;
    Rectangle _prevSelection;
    Rectangle _prevBadgeRect;
    Rectangle _hintBounds;

    public Bitmap Result;

    public RegionOverlay(Bitmap shot)
    {
        _shot = shot;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = SystemInformation.VirtualScreen;
        BackColor = Color.Black;
        Cursor = Cursors.Cross;
        TopMost = true;
        ShowInTaskbar = false;
        KeyPreview = true;

        _hintFont = new Font(Gfx.UiFont, 11.5f);
        _badgeFont = new Font(Gfx.UiFont, 9.2f, FontStyle.Bold);
        _dimBrush = new SolidBrush(Color.FromArgb(118, 6, 8, 14));
        _pillBgBrush = new SolidBrush(Color.FromArgb(228, 16, 20, 30));
        _textBrush = new SolidBrush(Theme.Text);
        _pillBorderPen = new Pen(Color.FromArgb(170, Theme.Accent), 1.2f);
        _accentPen = new Pen(Theme.Accent, 1f);
        _cornerPen = new Pen(Color.FromArgb(245, 250, 255), 2.5f);
        _cornerPen.StartCap = LineCap.Round;
        _cornerPen.EndCap = LineCap.Round;
        _cornerPen.LineJoin = LineJoin.Round;

        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        UpdateStyles();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hintFont.Dispose();
            _badgeFont.Dispose();
            _dimBrush.Dispose();
            _pillBgBrush.Dispose();
            _textBrush.Dispose();
            _pillBorderPen.Dispose();
            _accentPen.Dispose();
            _cornerPen.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int noRound = 1;
        int noAnim = 1;
        try
        {
            DwmSetWindowAttribute(Handle, 33, ref noRound, 4);
            DwmSetWindowAttribute(Handle, 3, ref noAnim, 4);
        }
        catch { }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Finish(null);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    Rectangle Selection
    {
        get
        {
            int x = Math.Min(_start.X, _end.X);
            int y = Math.Min(_start.Y, _end.Y);
            return new Rectangle(x, y, Math.Abs(_start.X - _end.X), Math.Abs(_start.Y - _end.Y));
        }
    }

    Rectangle ComputeBadgeRect(Rectangle r)
    {
        string label = r.Width + " × " + r.Height;
        Size ts = TextRenderer.MeasureText(label, _badgeFont, Size.Empty, TextFormatFlags.NoPadding);
        int w = ts.Width + 18;
        int h = ts.Height + 10;
        int lx = r.X;
        int ly = r.Y - h - 8;
        if (ly < 4) ly = r.Bottom + 8;
        if (lx + w + 4 > Width) lx = Width - w - 4;
        if (lx < 4) lx = 4;
        return new Rectangle(lx, ly, w, h);
    }

    void Finish(Bitmap result)
    {
        Result = result;
        DialogResult = result != null ? DialogResult.OK : DialogResult.Cancel;
        Close();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            bool firstDrag = !_hasDragged;
            _start = e.Location;
            _end = e.Location;
            _dragging = true;
            _hasDragged = true;
            _dimInitialized = false;
            _prevSelection = Rectangle.Empty;
            _prevBadgeRect = Rectangle.Empty;

            if (firstDrag && !_hintBounds.IsEmpty)
                Invalidate(_hintBounds);
        }
        else if (e.Button == MouseButtons.Right)
        {
            Finish(null);
        }
    }

    static void AddBorderStrips(Region rgn, Rectangle r, int pad)
    {
        if (r.IsEmpty) return;
        int x1 = r.X - pad;
        int y1 = r.Y - pad;
        int x2 = r.Right + pad;
        int y2 = r.Bottom + pad;
        int t = pad * 2;
        rgn.Union(new Rectangle(x1, y1, x2 - x1, t));         // top edge
        rgn.Union(new Rectangle(x1, r.Bottom - pad, x2 - x1, t)); // bottom edge
        rgn.Union(new Rectangle(x1, y1, t, y2 - y1));         // left edge
        rgn.Union(new Rectangle(r.Right - pad, y1, t, y2 - y1));  // right edge
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;

        _end = e.Location;
        Rectangle cur = Selection;
        Rectangle curBadge = (cur.Width > 0 && cur.Height > 0) ? ComputeBadgeRect(cur) : Rectangle.Empty;

        if (!_dimInitialized && cur.Width > 0 && cur.Height > 0)
        {
            _dimInitialized = true;
            _prevSelection = cur;
            _prevBadgeRect = curBadge;
            Invalidate();
            return;
        }

        using (Region dirty = new Region())
        {
            dirty.MakeEmpty();

            if (!_prevSelection.IsEmpty && !cur.IsEmpty)
            {
                dirty.Union(_prevSelection);
                dirty.Xor(cur);
                AddBorderStrips(dirty, _prevSelection, 6);
                AddBorderStrips(dirty, cur, 6);
            }
            else
            {
                if (!_prevSelection.IsEmpty) dirty.Union(Rectangle.Inflate(_prevSelection, 6, 6));
                if (!cur.IsEmpty) dirty.Union(Rectangle.Inflate(cur, 6, 6));
            }

            if (!_prevBadgeRect.IsEmpty) dirty.Union(Rectangle.Inflate(_prevBadgeRect, 4, 4));
            if (!curBadge.IsEmpty) dirty.Union(Rectangle.Inflate(curBadge, 4, 4));

            Invalidate(dirty);
        }

        _prevSelection = cur;
        _prevBadgeRect = curBadge;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging || e.Button != MouseButtons.Left) return;

        _dragging = false;
        _end = e.Location;
        Rectangle r = Selection;

        if (r.Width < 3 || r.Height < 3)
        {
            Finish(null);
            return;
        }

        Bitmap crop = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
        using (Graphics g = Graphics.FromImage(crop))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(_shot, new Rectangle(0, 0, r.Width, r.Height), r, GraphicsUnit.Pixel);
        }
        Finish(crop);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(_shot, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
        g.CompositingMode = CompositingMode.SourceOver;

        if (!_hasDragged)
        {
            string hint = "Drag to select a region   ·   Right-click or Esc to cancel";
            Size ts = TextRenderer.MeasureText(g, hint, _hintFont, Size.Empty, TextFormatFlags.NoPadding);
            int pw = ts.Width + 36;
            int ph = ts.Height + 20;
            Screen primary = Screen.PrimaryScreen;
            Rectangle pBounds = primary != null ? primary.Bounds : Bounds;
            int hx = (pBounds.X - Bounds.X) + (pBounds.Width - pw) / 2;
            int hy = (pBounds.Y - Bounds.Y) + (int)(pBounds.Height * 0.08f);
            Rectangle pill = new Rectangle(hx, hy, pw, ph);
            _hintBounds = Rectangle.Inflate(pill, 4, 4);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (GraphicsPath gp = Gfx.RoundedRect(pill, ph * 0.5f))
            {
                g.FillPath(_pillBgBrush, gp);
                g.DrawPath(_pillBorderPen, gp);
            }
            TextRenderer.DrawText(g, hint, _hintFont, pill, Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return;
        }

        if (_dragging)
        {
            Rectangle r = Selection;
            if (r.Width > 0 && r.Height > 0)
            {
                g.FillRectangle(_dimBrush, 0, 0, Width, r.Top);
                g.FillRectangle(_dimBrush, 0, r.Bottom, Width, Height - r.Bottom);
                g.FillRectangle(_dimBrush, 0, r.Top, r.Left, r.Height);
                g.FillRectangle(_dimBrush, r.Right, r.Top, Width - r.Right, r.Height);

                g.DrawRectangle(_accentPen, r.X, r.Y, r.Width - 1, r.Height - 1);

                // Crisp L-shaped corner handles
                int arm = Math.Min(12, Math.Min(r.Width, r.Height) / 3);
                if (arm >= 3)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    int x1 = r.X, y1 = r.Y, x2 = r.Right - 1, y2 = r.Bottom - 1;
                    g.DrawLines(_cornerPen, new Point[] { new Point(x1, y1 + arm), new Point(x1, y1), new Point(x1 + arm, y1) });
                    g.DrawLines(_cornerPen, new Point[] { new Point(x2 - arm, y1), new Point(x2, y1), new Point(x2, y1 + arm) });
                    g.DrawLines(_cornerPen, new Point[] { new Point(x1, y2 - arm), new Point(x1, y2), new Point(x1 + arm, y2) });
                    g.DrawLines(_cornerPen, new Point[] { new Point(x2 - arm, y2), new Point(x2, y2), new Point(x2, y2 - arm) });
                }

                Rectangle badge = ComputeBadgeRect(r);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                using (GraphicsPath bp = Gfx.RoundedRect(badge, 6f))
                {
                    g.FillPath(_pillBgBrush, bp);
                    g.DrawPath(_pillBorderPen, bp);
                }
                string label = r.Width + " × " + r.Height;
                TextRenderer.DrawText(g, label, _badgeFont, badge, Theme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            else if (_dimInitialized)
            {
                g.FillRectangle(_dimBrush, 0, 0, Width, Height);
            }
        }
    }
}

//------------------------------------------------------------------------------
// Modern Preview Window
//------------------------------------------------------------------------------
sealed class PreviewForm : ChromeForm
{
    public bool RetakeRequested;
    readonly Bitmap _bmp;
    readonly float _scale;
    readonly Label _info;
    readonly PictureBox _pic;
    readonly Panel _frame;
    readonly Font _titleFont;
    readonly Font _infoFont;

    public PreviewForm(Bitmap bmp)
    {
        _bmp = bmp;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Bg;
        KeyPreview = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;

        _scale = Gfx.GetDpiScale(null);
        int pw = Math.Min(Math.Max(bmp.Width, Gfx.S(460, _scale)), Gfx.S(880, _scale));
        int ph = Math.Min(Math.Max(bmp.Height, Gfx.S(250, _scale)), Gfx.S(520, _scale));
        int pad = Gfx.S(18, _scale);
        int headerH = Gfx.S(64, _scale);
        int footerH = Gfx.S(58, _scale);

        ClientSize = new Size(pw + pad * 2, ph + headerH + footerH);
        try { Icon = LogoArt.CreateIcon(Gfx.S(32, _scale)); } catch { }

        _titleFont = new Font(Gfx.DisplayFont, 12f, FontStyle.Bold);
        _infoFont = new Font(Gfx.UiFont, 8.8f);

        int logoSize = Gfx.S(26, _scale);
        PictureBox logoBox = new PictureBox();
        logoBox.Size = new Size(logoSize, logoSize);
        logoBox.Location = new Point(pad, Gfx.S(16, _scale));
        logoBox.BackColor = Color.Transparent;
        logoBox.Paint += delegate(object s, PaintEventArgs pe)
        {
            LogoArt.DrawLogo(pe.Graphics, new RectangleF(0, 0, logoBox.Width, logoBox.Height));
        };
        Gfx.BeginDrag(logoBox);
        Controls.Add(logoBox);

        Label title = new Label();
        title.Text = "Preview";
        title.AutoSize = true;
        title.Font = _titleFont;
        title.ForeColor = Theme.Text;
        title.Location = new Point(pad + logoSize + Gfx.S(10, _scale), Gfx.S(13, _scale));
        Gfx.BeginDrag(title);
        Controls.Add(title);

        _info = new Label();
        _info.Text = bmp.Width + " × " + bmp.Height + " px  ·  Lossless PNG  ·  Ctrl+C copy  ·  Ctrl+S save";
        _info.AutoSize = true;
        _info.Font = _infoFont;
        _info.ForeColor = Theme.TextDim;
        _info.Location = new Point(pad + logoSize + Gfx.S(10, _scale), Gfx.S(36, _scale));
        Gfx.BeginDrag(_info);
        Controls.Add(_info);

        int btnSz = Gfx.S(28, _scale);
        ModernButton close = new ModernButton("", _scale, ButtonStyleKind.DangerGhost, GlyphKind.Close);
        close.Size = new Size(btnSz, btnSz);
        close.Location = new Point(ClientSize.Width - pad - btnSz, Gfx.S(14, _scale));
        close.Click += delegate { Close(); };
        Controls.Add(close);

        _frame = new Panel();
        _frame.Location = new Point(pad, headerH);
        _frame.Size = new Size(pw, ph);
        _frame.BackColor = Color.FromArgb(11, 13, 19);
        _frame.Padding = new Padding(1);
        Controls.Add(_frame);

        _pic = new PictureBox();
        _pic.Dock = DockStyle.Fill;
        _pic.Image = bmp;
        _pic.SizeMode = PictureBoxSizeMode.Zoom;
        _pic.BackColor = Color.FromArgb(11, 13, 19);
        _frame.Controls.Add(_pic);

        int by = ClientSize.Height - Gfx.S(46, _scale);
        int bh = Gfx.S(34, _scale);
        int gap = Gfx.S(8, _scale);

        ModernButton bCopy = new ModernButton("Copy", _scale, ButtonStyleKind.Primary, GlyphKind.Copy);
        bCopy.Size = new Size(Gfx.S(92, _scale), bh);

        ModernButton bSave = new ModernButton("Save PNG…", _scale, ButtonStyleKind.Secondary, GlyphKind.Save);
        bSave.Size = new Size(Gfx.S(116, _scale), bh);

        ModernButton bRetake = new ModernButton("Retake", _scale, ButtonStyleKind.Secondary, GlyphKind.Retake);
        bRetake.Size = new Size(Gfx.S(96, _scale), bh);

        ModernButton bClose = new ModernButton("Close", _scale, ButtonStyleKind.Ghost, GlyphKind.None);
        bClose.Size = new Size(Gfx.S(70, _scale), bh);

        int x = ClientSize.Width - pad;
        bCopy.Location = new Point(x - bCopy.Width, by); x -= bCopy.Width + gap;
        bSave.Location = new Point(x - bSave.Width, by); x -= bSave.Width + gap;
        bRetake.Location = new Point(x - bRetake.Width, by); x -= bRetake.Width + gap;
        bClose.Location = new Point(x - bClose.Width, by);

        bCopy.Click += delegate { DoCopy(); };
        bSave.Click += delegate { DoSave(); };
        bRetake.Click += delegate { RetakeRequested = true; Close(); };
        bClose.Click += delegate { Close(); };

        Controls.Add(bCopy);
        Controls.Add(bSave);
        Controls.Add(bRetake);
        Controls.Add(bClose);
        Gfx.BeginDrag(this);
    }

    void DoCopy()
    {
        CaptureTools.CopyToClipboard(_bmp);
        _info.Text = "Copied to clipboard ✓  —  press Ctrl+V anywhere";
        _info.ForeColor = Theme.Success;
    }

    void DoSave()
    {
        if (CaptureTools.SaveAsPng(_bmp, this))
        {
            _info.Text = "Saved lossless PNG ✓";
            _info.ForeColor = Theme.Success;
            Close();
        }
        else
        {
            _info.Text = "Save cancelled";
            _info.ForeColor = Theme.TextDim;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (Pen p = new Pen(Theme.WindowBorder, 1f))
            e.Graphics.DrawRectangle(p, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        using (Pen fp = new Pen(Theme.CardBorder, 1f))
            e.Graphics.DrawRectangle(fp, _frame.Left - 1, _frame.Top - 1, _frame.Width + 1, _frame.Height + 1);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Control && e.KeyCode == Keys.C) DoCopy();
        else if (e.Control && e.KeyCode == Keys.S) DoSave();
        else if (e.KeyCode == Keys.Escape) Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _pic.Image = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (Icon != null) Icon.Dispose();
            _titleFont.Dispose();
            _infoFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

//------------------------------------------------------------------------------
// Main Dashboard Window (Created On-Demand, Disposed on Close to Save RAM)
//------------------------------------------------------------------------------
sealed class MainForm : ChromeForm
{
    readonly SnapLiteApp _app;
    readonly float _scale;
    readonly Font _titleFont;
    readonly Font _subFont;
    readonly Font _secFont;
    readonly Font _statusFont;
    readonly ToolTip _tips;

    ModernButton _regionBtn;
    ModernButton _modePill;
    ModernButton _resetHotkeyBtn;
    HotkeyRecorderBox _recorder;
    SegmentedControl _destSeg;
    ToggleSwitch _hideToggle;
    ToggleSwitch _startupToggle;
    Label _statusLabel;
    Color _statusDotColor = Theme.Accent;

    readonly List<Rectangle> _cards = new List<Rectangle>(3);

    public MainForm(SnapLiteApp app)
    {
        _app = app;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Bg;
        DoubleBuffered = true;
        KeyPreview = true;

        _scale = Gfx.GetDpiScale(null);
        int pad = Gfx.S(20, _scale);
        int w = Gfx.S(410, _scale);
        int h = Gfx.S(458, _scale);
        ClientSize = new Size(w, h);

        try { Icon = LogoArt.CreateIcon(Gfx.S(32, _scale)); } catch { }

        _titleFont = new Font(Gfx.DisplayFont, 14f, FontStyle.Bold);
        _subFont = new Font(Gfx.UiFont, 8.8f);
        _secFont = new Font(Gfx.UiFont, 7.6f, FontStyle.Bold);
        _statusFont = new Font(Gfx.UiFont, 8.7f);
        _tips = new ToolTip();

        Gfx.BeginDrag(this);

        // Header
        int logoSz = Gfx.S(32, _scale);
        PictureBox logo = new PictureBox();
        logo.Size = new Size(logoSz, logoSz);
        logo.Location = new Point(pad, Gfx.S(18, _scale));
        logo.BackColor = Color.Transparent;
        logo.Paint += delegate(object s, PaintEventArgs pe)
        {
            LogoArt.DrawLogo(pe.Graphics, new RectangleF(0, 0, logo.Width, logo.Height));
        };
        Gfx.BeginDrag(logo);
        Controls.Add(logo);

        Label title = new Label();
        title.Text = "SnapLite";
        title.AutoSize = true;
        title.Font = _titleFont;
        title.ForeColor = Theme.Text;
        title.Location = new Point(pad + logoSz + Gfx.S(11, _scale), Gfx.S(14, _scale));
        Gfx.BeginDrag(title);
        Controls.Add(title);

        Label subtitle = new Label();
        subtitle.Text = "Instant lossless capture";
        subtitle.AutoSize = true;
        subtitle.Font = _subFont;
        subtitle.ForeColor = Theme.TextDim;
        subtitle.Location = new Point(pad + logoSz + Gfx.S(11, _scale), Gfx.S(38, _scale));
        Gfx.BeginDrag(subtitle);
        Controls.Add(subtitle);

        int ctrlSz = Gfx.S(28, _scale);
        ModernButton minBtn = new ModernButton("", _scale, ButtonStyleKind.Ghost, GlyphKind.Minimize);
        minBtn.Size = new Size(ctrlSz, ctrlSz);
        minBtn.Location = new Point(w - pad - ctrlSz * 2 - Gfx.S(4, _scale), Gfx.S(16, _scale));
        minBtn.Click += delegate { Close(); };
        _tips.SetToolTip(minBtn, "Hide to tray (shortcut stays active)");
        Controls.Add(minBtn);

        ModernButton closeBtn = new ModernButton("", _scale, ButtonStyleKind.DangerGhost, GlyphKind.Close);
        closeBtn.Size = new Size(ctrlSz, ctrlSz);
        closeBtn.Location = new Point(w - pad - ctrlSz, Gfx.S(16, _scale));
        closeBtn.Click += delegate { Close(); };
        _tips.SetToolTip(closeBtn, "Hide to tray (use tray icon menu to exit)");
        Controls.Add(closeBtn);

        // Card 1: CAPTURE
        int y = Gfx.S(68, _scale);
        int cardW = w - pad * 2;
        int innerPad = Gfx.S(12, _scale);
        int innerW = cardW - innerPad * 2;

        Rectangle captureCard = new Rectangle(pad, y, cardW, Gfx.S(134, _scale));
        _cards.Add(captureCard);

        Label capLbl = MakeSection("CAPTURE", pad + innerPad, y + Gfx.S(10, _scale));
        Controls.Add(capLbl);

        _regionBtn = new ModernButton("Select Region", _scale, ButtonStyleKind.Primary, GlyphKind.Region);
        _regionBtn.BackColor = Theme.Card;
        _regionBtn.Size = new Size(innerW, Gfx.S(44, _scale));
        _regionBtn.Location = new Point(pad + innerPad, y + Gfx.S(30, _scale));
        _regionBtn.BadgeText = AppSettings.FormatShortcut(AppSettings.HotkeyModifiers, AppSettings.HotkeyKey);
        _regionBtn.Click += delegate { _app.RequestCapture(CaptureMode.Region, true); };
        Controls.Add(_regionBtn);

        int halfGap = Gfx.S(8, _scale);
        int halfW = (innerW - halfGap) / 2;
        ModernButton fullBtn = new ModernButton("Full Screen", _scale, ButtonStyleKind.Secondary, GlyphKind.FullScreen);
        fullBtn.BackColor = Theme.Card;
        fullBtn.Size = new Size(halfW, Gfx.S(38, _scale));
        fullBtn.Location = new Point(pad + innerPad, y + Gfx.S(82, _scale));
        fullBtn.Click += delegate { _app.RequestCapture(CaptureMode.Full, true); };
        Controls.Add(fullBtn);

        ModernButton winBtn = new ModernButton("Active Window", _scale, ButtonStyleKind.Secondary, GlyphKind.ActiveWindow);
        winBtn.BackColor = Theme.Card;
        winBtn.Size = new Size(innerW - halfW - halfGap, Gfx.S(38, _scale));
        winBtn.Location = new Point(pad + innerPad + halfW + halfGap, y + Gfx.S(82, _scale));
        winBtn.Click += delegate { _app.RequestCapture(CaptureMode.Window, true); };
        Controls.Add(winBtn);

        // Card 2: SEND TO
        y = captureCard.Bottom + Gfx.S(10, _scale);
        Rectangle destCard = new Rectangle(pad, y, cardW, Gfx.S(76, _scale));
        _cards.Add(destCard);

        Controls.Add(MakeSection("SEND TO", pad + innerPad, y + Gfx.S(10, _scale)));

        _destSeg = new SegmentedControl(new string[] { "Clipboard", "PNG File", "Preview" }, (int)AppSettings.Dest, _scale);
        _destSeg.Size = new Size(innerW, Gfx.S(34, _scale));
        _destSeg.Location = new Point(pad + innerPad, y + Gfx.S(30, _scale));
        _destSeg.SelectedIndexChanged += delegate
        {
            AppSettings.Dest = (DestMode)_destSeg.SelectedIndex;
            AppSettings.Save();
            UpdateDestStatus();
        };
        Controls.Add(_destSeg);

        // Card 3: SHORTCUT & STARTUP
        y = destCard.Bottom + Gfx.S(10, _scale);
        Rectangle optCard = new Rectangle(pad, y, cardW, Gfx.S(124, _scale));
        _cards.Add(optCard);

        Controls.Add(MakeSection("SHORTCUT & STARTUP", pad + innerPad, y + Gfx.S(10, _scale)));

        int rowY = y + Gfx.S(30, _scale);
        int rowH = Gfx.S(30, _scale);
        int modeW = Gfx.S(78, _scale);
        int resetW = Gfx.S(28, _scale);
        int recGap = Gfx.S(6, _scale);

        _modePill = new ModernButton(ModeLabel(AppSettings.HotkeyMode), _scale, ButtonStyleKind.Secondary, GlyphKind.None);
        _modePill.BackColor = Theme.Card;
        _modePill.Size = new Size(modeW, rowH);
        _modePill.Location = new Point(pad + innerPad, rowY);
        _tips.SetToolTip(_modePill, "Click to change what the global shortcut captures");
        _modePill.Click += delegate
        {
            AppSettings.HotkeyMode = (CaptureMode)(((int)AppSettings.HotkeyMode + 1) % 3);
            _modePill.Text = ModeLabel(AppSettings.HotkeyMode);
            AppSettings.Save();
            RefreshShortcutUi();
            SetStatus("Shortcut now captures: " + ModeLabel(AppSettings.HotkeyMode), true);
        };
        Controls.Add(_modePill);

        _recorder = new HotkeyRecorderBox(AppSettings.HotkeyModifiers, AppSettings.HotkeyKey, _scale);
        _recorder.Size = new Size(innerW - modeW - resetW - recGap * 2, rowH);
        _recorder.Location = new Point(_modePill.Right + recGap, rowY);
        _tips.SetToolTip(_recorder, "Click and press your custom shortcut");
        _recorder.RecordingStarted += delegate { _app.PauseHotkey(); };
        _recorder.RecordingCancelled += delegate { _app.ResumeHotkey(); };
        _recorder.ShortcutCaptured += OnShortcutCaptured;
        Controls.Add(_recorder);

        _resetHotkeyBtn = new ModernButton("", _scale, ButtonStyleKind.Ghost, GlyphKind.Reset);
        _resetHotkeyBtn.BackColor = Theme.Card;
        _resetHotkeyBtn.Size = new Size(resetW, rowH);
        _resetHotkeyBtn.Location = new Point(_recorder.Right + recGap, rowY);
        _tips.SetToolTip(_resetHotkeyBtn, "Reset shortcut to Ctrl + Shift + S");
        _resetHotkeyBtn.Click += delegate
        {
            ApplyNewShortcut(AppSettings.MOD_CONTROL | AppSettings.MOD_SHIFT, Keys.S);
        };
        Controls.Add(_resetHotkeyBtn);

        _hideToggle = new ToggleSwitch("Hide window while capturing", AppSettings.HideDuringCapture, _scale);
        _hideToggle.Size = new Size(innerW, Gfx.S(24, _scale));
        _hideToggle.Location = new Point(pad + innerPad, y + Gfx.S(67, _scale));
        _hideToggle.CheckedChanged += delegate
        {
            AppSettings.HideDuringCapture = _hideToggle.Checked;
            AppSettings.Save();
        };
        Controls.Add(_hideToggle);

        _startupToggle = new ToggleSwitch("Start hidden with Windows", AppSettings.IsAutoStartEnabled(), _scale);
        _startupToggle.Size = new Size(innerW, Gfx.S(24, _scale));
        _startupToggle.Location = new Point(pad + innerPad, y + Gfx.S(93, _scale));
        _startupToggle.CheckedChanged += delegate
        {
            bool ok = AppSettings.SetAutoStart(_startupToggle.Checked);
            if (ok)
                SetStatus(_startupToggle.Checked
                    ? "Auto-start enabled — loads silently in tray on login."
                    : "Auto-start disabled.", true);
            else
                SetStatus("Could not update Windows startup entry.", false);
        };
        Controls.Add(_startupToggle);

        // Footer status bar
        int footY = optCard.Bottom + Gfx.S(12, _scale);
        int dotSz = Gfx.S(7, _scale);

        _statusLabel = new Label();
        _statusLabel.UseMnemonic = false;
        _statusLabel.AutoEllipsis = true;
        _statusLabel.Font = _statusFont;
        _statusLabel.ForeColor = Theme.TextDim;
        _statusLabel.Location = new Point(pad + dotSz + Gfx.S(8, _scale), footY);
        _statusLabel.Size = new Size(cardW - dotSz - Gfx.S(10, _scale), Gfx.S(20, _scale));
        Controls.Add(_statusLabel);

        RefreshShortcutUi();
        if (!string.IsNullOrEmpty(_app.LastStatus))
            SetStatus(_app.LastStatus, _app.LastStatusGood);
        else if (!_app.HotkeyActive)
            SetStatus("Shortcut in use by another app — click box to rebind.", false);
        else
            UpdateDestStatus();
    }

    Label MakeSection(string text, int x, int y)
    {
        return new Label
        {
            Text = text,
            UseMnemonic = false,
            AutoSize = true,
            BackColor = Theme.Card,
            Font = _secFont,
            ForeColor = Theme.TextMuted,
            Location = new Point(x, y)
        };
    }

    static string ModeLabel(CaptureMode m)
    {
        if (m == CaptureMode.Full) return "Full";
        if (m == CaptureMode.Window) return "Window";
        return "Region";
    }

    void OnShortcutCaptured(uint mods, Keys key)
    {
        ApplyNewShortcut(mods, key);
    }

    void ApplyNewShortcut(uint mods, Keys key)
    {
        uint oldMods = AppSettings.HotkeyModifiers;
        Keys oldKey = AppSettings.HotkeyKey;

        AppSettings.HotkeyModifiers = mods;
        AppSettings.HotkeyKey = key;

        if (_app.RegisterConfiguredHotkey())
        {
            AppSettings.Save();
            RefreshShortcutUi();
            SetStatus("Shortcut saved: " + AppSettings.FormatShortcut(mods, key), true);
        }
        else
        {
            AppSettings.HotkeyModifiers = oldMods;
            AppSettings.HotkeyKey = oldKey;
            _app.RegisterConfiguredHotkey();
            RefreshShortcutUi();
            SetStatus("Shortcut already in use by another app — try another.", false);
        }
    }

    void RefreshShortcutUi()
    {
        _recorder.SetShortcut(AppSettings.HotkeyModifiers, AppSettings.HotkeyKey);
        _regionBtn.BadgeText = AppSettings.HotkeyMode == CaptureMode.Region
            ? AppSettings.FormatShortcut(AppSettings.HotkeyModifiers, AppSettings.HotkeyKey)
            : "";
        _app.RefreshMenuLabels();
    }

    void UpdateDestStatus()
    {
        if (AppSettings.Dest == DestMode.Clipboard)
            SetStatus("Ready — clipboard only (zero disk writes).", true);
        else if (AppSettings.Dest == DestMode.File)
            SetStatus("Ready — each capture opens a lossless PNG save dialog.", true);
        else
            SetStatus("Ready — preview window opens after each capture.", true);
    }

    public void SetStatus(string text, bool good)
    {
        if (IsDisposed) return;
        _statusLabel.Text = text;
        _statusLabel.ForeColor = good ? Theme.TextDim : Theme.Warning;
        _statusDotColor = good ? Theme.Success : Theme.Warning;
        Invalidate(new Rectangle(0, _statusLabel.Top - 4, Width, _statusLabel.Height + 8));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float rad = Gfx.S(10f, _scale);
        for (int i = 0; i < _cards.Count; i++)
        {
            Rectangle r = _cards[i];
            using (GraphicsPath gp = Gfx.RoundedRect(r, rad))
            using (SolidBrush cb = new SolidBrush(Theme.Card))
            using (Pen cp = new Pen(Theme.CardBorder, 1f))
            {
                g.FillPath(cb, gp);
                g.DrawPath(cp, gp);
            }
        }

        using (SolidBrush dotBrush = new SolidBrush(_statusDotColor))
        {
            float dotSz = Gfx.S(7f, _scale);
            float dotX = Gfx.S(21f, _scale);
            float dotY = _statusLabel.Top + Gfx.S(4.5f, _scale);
            g.FillEllipse(dotBrush, dotX, dotY, dotSz, dotSz);
        }

        using (Pen outer = new Pen(Theme.WindowBorder, 1f))
            g.DrawRectangle(outer, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape && !_recorder.Focused)
            Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (Icon != null) Icon.Dispose();
            _titleFont.Dispose();
            _subFont.Dispose();
            _secFont.Dispose();
            _statusFont.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }
}

//------------------------------------------------------------------------------
// Always-Resident Headless Tray + Hotkey Host (Low Idle Memory)
//------------------------------------------------------------------------------
sealed class SnapLiteApp : ApplicationContext
{
    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("dwmapi.dll")]
    static extern int DwmFlush();

    const int HOTKEY_ID = 9001;
    const int WM_HOTKEY = 0x0312;

    sealed class HotkeyHost : NativeWindow
    {
        readonly SnapLiteApp _owner;
        public HotkeyHost(SnapLiteApp owner)
        {
            _owner = owner;
            CreateParams cp = new CreateParams();
            cp.Caption = Program.IpcWindowTitle;
            cp.Parent = new IntPtr(-3); // HWND_MESSAGE (invisible, zero-UI footprint)
            CreateHandle(cp);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                _owner.OnGlobalHotkey();
                return;
            }
            if (m.Msg == Program.WM_APP_SHOW)
            {
                _owner.ShowMainForm();
                return;
            }
            if (m.Msg == Program.WM_APP_CAPTURE)
            {
                _owner.RequestCapture(AppSettings.HotkeyMode, false);
                return;
            }
            base.WndProc(ref m);
        }
    }

    readonly HotkeyHost _host;
    readonly NotifyIcon _tray;
    readonly ContextMenuStrip _menu;
    readonly ToolStripMenuItem _miRegion;
    readonly ToolStripMenuItem _miFull;
    readonly ToolStripMenuItem _miWin;
    readonly Font _menuFont;
    readonly Font _menuBoldFont;
    readonly System.Windows.Forms.Timer _capTimer;
    readonly System.Windows.Forms.Timer _trimTimer;

    MainForm _mainForm;
    Icon _trayIcon;
    CaptureMode _pendingMode;
    bool _capturing;
    bool _restoreMainAfterCapture;

    public bool HotkeyActive;
    public string LastStatus;
    public bool LastStatusGood = true;

    public SnapLiteApp(bool startHidden, bool captureNow)
    {
        AppSettings.Load();

        _host = new HotkeyHost(this);

        _menu = new ContextMenuStrip();
        _menu.Renderer = new ToolStripProfessionalRenderer(new DarkColorTable());
        _menu.ForeColor = Theme.Text;
        _menu.BackColor = Theme.Card;
        _menu.ShowImageMargin = false;
        _menuFont = new Font(Gfx.UiFont, 9f);
        _menuBoldFont = new Font(_menuFont, FontStyle.Bold);
        _menu.Font = _menuFont;

        _miRegion = new ToolStripMenuItem("Select Region");
        _miRegion.Click += delegate { RequestCapture(CaptureMode.Region, false); };
        _menu.Items.Add(_miRegion);

        _miFull = new ToolStripMenuItem("Full Screen");
        _miFull.Click += delegate { RequestCapture(CaptureMode.Full, false); };
        _menu.Items.Add(_miFull);

        _miWin = new ToolStripMenuItem("Active Window");
        _miWin.Click += delegate { RequestCapture(CaptureMode.Window, false); };
        _menu.Items.Add(_miWin);

        _menu.Items.Add(new ToolStripSeparator());

        ToolStripMenuItem miOpen = new ToolStripMenuItem("Open SnapLite");
        miOpen.Font = _menuBoldFont;
        miOpen.Click += delegate { ShowMainForm(); };
        _menu.Items.Add(miOpen);

        ToolStripMenuItem miExit = new ToolStripMenuItem("Exit SnapLite");
        miExit.Click += delegate { ExitApp(); };
        _menu.Items.Add(miExit);

        _tray = new NotifyIcon();
        int trayPx = Math.Max(16, Math.Min(32, SystemInformation.SmallIconSize.Width));
        _trayIcon = LogoArt.CreateIcon(trayPx);
        _tray.Icon = _trayIcon;
        _tray.ContextMenuStrip = _menu;
        _tray.Visible = true;
        _tray.MouseClick += delegate(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) ShowMainForm();
        };

        _capTimer = new System.Windows.Forms.Timer();
        _capTimer.Interval = 30;
        _capTimer.Tick += OnCaptureTimerTick;

        _trimTimer = new System.Windows.Forms.Timer();
        _trimTimer.Interval = 280;
        _trimTimer.Tick += delegate
        {
            _trimTimer.Stop();
            if (!_capturing) Gfx.TrimMemory();
        };

        RegisterConfiguredHotkey();

        if (captureNow)
        {
            RequestCapture(AppSettings.HotkeyMode, false);
        }
        else if (!startHidden)
        {
            ShowMainForm();
        }
        else
        {
            ScheduleTrim();
        }
    }

    public bool RegisterConfiguredHotkey()
    {
        UnregisterHotKey(_host.Handle, HOTKEY_ID);
        uint mods = (AppSettings.HotkeyModifiers & 0x000F) | AppSettings.MOD_NOREPEAT;
        HotkeyActive = RegisterHotKey(_host.Handle, HOTKEY_ID, mods, (uint)AppSettings.HotkeyKey);
        RefreshMenuLabels();
        return HotkeyActive;
    }

    public void RefreshMenuLabels()
    {
        string sc = AppSettings.FormatShortcut(AppSettings.HotkeyModifiers, AppSettings.HotkeyKey);
        string tip = "SnapLite (" + sc + ")";
        _tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        _miRegion.Text = AppSettings.HotkeyMode == CaptureMode.Region ? "Select Region  (" + sc + ")" : "Select Region";
        _miFull.Text = AppSettings.HotkeyMode == CaptureMode.Full ? "Full Screen  (" + sc + ")" : "Full Screen";
        _miWin.Text = AppSettings.HotkeyMode == CaptureMode.Window ? "Active Window  (" + sc + ")" : "Active Window";
    }

    public void PauseHotkey()
    {
        UnregisterHotKey(_host.Handle, HOTKEY_ID);
        HotkeyActive = false;
    }

    public void ResumeHotkey()
    {
        RegisterConfiguredHotkey();
    }

    void OnGlobalHotkey()
    {
        if (!_capturing)
            RequestCapture(AppSettings.HotkeyMode, _mainForm != null && _mainForm.Visible);
    }

    public void ShowMainForm()
    {
        if (_mainForm == null || _mainForm.IsDisposed)
        {
            _mainForm = new MainForm(this);
            _mainForm.FormClosed += delegate
            {
                MainForm f = _mainForm;
                _mainForm = null;
                if (!HotkeyActive) RegisterConfiguredHotkey();
                if (f != null && !f.IsDisposed) f.Dispose();
                ScheduleTrim();
            };
        }
        if (!_mainForm.Visible) _mainForm.Show();
        if (_mainForm.WindowState == FormWindowState.Minimized) _mainForm.WindowState = FormWindowState.Normal;
        _mainForm.Activate();
    }

    public void RequestCapture(CaptureMode mode, bool triggeredFromMain)
    {
        if (_capturing) return;
        _capturing = true;
        _pendingMode = mode;

        bool mainVisible = _mainForm != null && !_mainForm.IsDisposed && _mainForm.Visible;
        _restoreMainAfterCapture = mainVisible && AppSettings.HideDuringCapture;

        if (mainVisible && AppSettings.HideDuringCapture)
        {
            _mainForm.Hide();
            try { DwmFlush(); } catch { }
            _capTimer.Stop();
            _capTimer.Start();
            return;
        }

        // Instant zero-delay capture when window is already hidden
        ExecuteCapture();
    }

    void OnCaptureTimerTick(object s, EventArgs e)
    {
        _capTimer.Stop();
        ExecuteCapture();
    }

    void ExecuteCapture()
    {
        Bitmap bmp = null;
        bool retake = false;

        try
        {
            if (_pendingMode == CaptureMode.Region)
            {
                using (Bitmap shot = CaptureTools.CaptureVirtualScreen())
                using (RegionOverlay overlay = new RegionOverlay(shot))
                {
                    if (overlay.ShowDialog() == DialogResult.OK)
                        bmp = overlay.Result;
                }
            }
            else if (_pendingMode == CaptureMode.Window)
            {
                string err;
                bmp = CaptureTools.CaptureActiveWindow(out err);
                if (bmp == null) ReportStatus(err, false, true);
            }
            else
            {
                bmp = CaptureTools.CaptureVirtualScreen();
            }

            if (bmp != null)
            {
                Deliver(bmp, out retake);
            }
        }
        catch (Exception ex)
        {
            ReportStatus("Capture failed: " + ex.Message, false, true);
        }
        finally
        {
            if (bmp != null) bmp.Dispose();
            _capturing = false;
        }

        if (retake)
        {
            RequestCapture(_pendingMode, _restoreMainAfterCapture);
            return;
        }

        if (_restoreMainAfterCapture && _mainForm != null && !_mainForm.IsDisposed)
        {
            _mainForm.Show();
            _mainForm.Activate();
        }
        ScheduleTrim();
    }

    void Deliver(Bitmap bmp, out bool retake)
    {
        retake = false;
        if (AppSettings.Dest == DestMode.Clipboard)
        {
            CaptureTools.CopyToClipboard(bmp);
            ReportStatus("Copied to clipboard ✓  —  Ctrl+V anywhere to paste.", true, false);
        }
        else if (AppSettings.Dest == DestMode.File)
        {
            if (CaptureTools.SaveAsPng(bmp, null))
                ReportStatus("Saved as lossless PNG ✓", true, false);
            else
                ReportStatus("Save cancelled — nothing written to disk.", true, false);
        }
        else
        {
            using (PreviewForm pv = new PreviewForm(bmp))
            {
                pv.ShowDialog();
                retake = pv.RetakeRequested;
            }
        }
    }

    void ReportStatus(string msg, bool good, bool notifyIfHidden)
    {
        LastStatus = msg;
        LastStatusGood = good;
        if (_mainForm != null && !_mainForm.IsDisposed)
        {
            _mainForm.SetStatus(msg, good);
        }
        else if (notifyIfHidden && !good)
        {
            _tray.ShowBalloonTip(2500, "SnapLite", msg, ToolTipIcon.Warning);
        }
    }

    void ScheduleTrim()
    {
        _trimTimer.Stop();
        _trimTimer.Start();
    }

    void ExitApp()
    {
        UnregisterHotKey(_host.Handle, HOTKEY_ID);
        _capTimer.Dispose();
        _trimTimer.Dispose();
        if (_mainForm != null && !_mainForm.IsDisposed) _mainForm.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _menu.Dispose();
        _menuFont.Dispose();
        _menuBoldFont.Dispose();
        if (_trayIcon != null) _trayIcon.Dispose();
        _host.DestroyHandle();
        ExitThread();
    }
}
