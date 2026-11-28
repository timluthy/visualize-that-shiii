// Spotify Visualizer
// Visualizes only Spotify's audio (per-process loopback), shows cover, title and synced lyrics (LRCLIB).
// Build: run build.cmd (uses the C# compiler that ships with Windows / .NET Framework 4.x).

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;


[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo {}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMMDeviceEnumerator {
    void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
    void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMMDevice {
    void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioClient {
    void Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
    void GetBufferSize(out uint frames);
    void GetStreamLatency(out long latency);
    void GetCurrentPadding(out uint padding);
    void IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
    void GetMixFormat(out IntPtr format);
    void GetDevicePeriod(out long def, out long min);
    void Start();
    void Stop();
    void Reset();
    void SetEventHandle(IntPtr handle);
    void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioCaptureClient {
    void GetBuffer(out IntPtr data, out uint frames, out uint flags, out long devPos, out long qpcPos);
    void ReleaseBuffer(uint frames);
    void GetNextPacketSize(out uint frames);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IActivateAudioInterfaceAsyncOperation {
    void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
}

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IActivateAudioInterfaceCompletionHandler {
    void ActivateCompleted(IActivateAudioInterfaceAsyncOperation op);
}

[ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAgileObject { }

public class ActivateHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject {
    public ManualResetEvent Done = new ManualResetEvent(false);
    public object Result; public int Hr = -1;
    public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation op) {
        try { int hr; object o; op.GetActivateResult(out hr, out o); Hr = hr; Result = o; } catch (Exception) { Hr = -2; }
        Done.Set();
    }
}

public static class ProcLoopback {
    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
    static extern void ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        IntPtr activationParams, IActivateAudioInterfaceCompletionHandler handler, out IActivateAudioInterfaceAsyncOperation op);

    [StructLayout(LayoutKind.Sequential)]
    struct ActParams { public int ActivationType; public int TargetProcessId; public int LoopbackMode; }
    [StructLayout(LayoutKind.Sequential)]
    struct PropBlob { public ushort vt, r1, r2, r3; public uint cbSize; public IntPtr pBlob; }

    public static IAudioClient Activate(int pid) {
        ActParams ap = new ActParams(); ap.ActivationType = 1; ap.TargetProcessId = pid; ap.LoopbackMode = 0;
        IntPtr pAp = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(ActParams)));
        IntPtr pPv = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(PropBlob)));
        try {
            Marshal.StructureToPtr(ap, pAp, false);
            PropBlob pv = new PropBlob(); pv.vt = 65; pv.cbSize = (uint)Marshal.SizeOf(typeof(ActParams)); pv.pBlob = pAp;
            Marshal.StructureToPtr(pv, pPv, false);
            ActivateHandler h = new ActivateHandler(); IActivateAudioInterfaceAsyncOperation op;
            ActivateAudioInterfaceAsync("VAD\\Process_Loopback", typeof(IAudioClient).GUID, pPv, h, out op);
            if (!h.Done.WaitOne(5000)) throw new Exception("Activation timed out");
            if (h.Hr != 0) throw new Exception("Activation failed (0x" + h.Hr.ToString("X8") + ")");
            return (IAudioClient)h.Result;
        } finally { Marshal.FreeHGlobal(pAp); Marshal.FreeHGlobal(pPv); }
    }
}

public class Viz : FrameworkElement {
    const int N = 2048, B = 64, NB = N / 2, V = 48, WAV = 1024;
    float[] ring = new float[N], ringS = new float[N]; int rpos = 0; object lk = new object();
    double[] re = new double[N], im = new double[N], mag = new double[NB], wav = new double[WAV];
    float[] win = new float[N];
    double[] bands = new double[B], chroma = new double[12], chRaw = new double[12], vox = new double[V], voxRaw = new double[V];
    double[] re2 = new double[N], im2 = new double[N], magV = new double[NB], magI = new double[NB];
    double peakDb = -30, gainDb = 0, sideRatio = 0, tonal = 0;
    class Onset {
        double[] h = new double[40]; int idx; double prev;
        public double Flux;
        public bool Step(double v, double minFlux, double k) {
            double f = Math.Max(0, v - prev); prev = v; Flux = f;
            double mean = 0; for (int i = 0; i < h.Length; i++) mean += h[i]; mean /= h.Length;
            double vr = 0; for (int i = 0; i < h.Length; i++) vr += (h[i] - mean) * (h[i] - mean); vr /= h.Length;
            h[idx] = f; idx = (idx + 1) % h.Length;
            return f > minFlux && f > mean + k * Math.Sqrt(vr);
        }
    }
    Onset onBass = new Onset(), onMid = new Onset(), onTreb = new Onset();
    int rate = 48000; volatile bool alive = true; volatile string err = null;
    Window wnd;
    string track = null, artist = "", title = "", album = "";
    bool playing = false, extSync = false;
    double pos, lastPoll = -1, songLen, now, lastT, dt;
    TimeSpan lastRT;
    Stopwatch sw = Stopwatch.StartNew();
    double wavPk = 1e-3;
    double sBass, sVoice, sTreb, kick, lastKick, lastHat, rot, coverRot, noteHue, noteStr;
    double[] pal = { 200, 280, 330 }, palT = { 200, 280, 330 }; double palSat = 1, palSatT = 1; double[] palS = { 1, 1, 1 }, palST = { 1, 1, 1 }; double noteU;
    List<double> waves = new List<double>(), ghosts = new List<double>();
    class Spark { public double x, y, vx, vy, life, hue, w; }
    List<Spark> sparks = new List<Spark>();
    class TRing { public double r, rot, spin, hue, w; public int sides; }
    List<TRing> tunnel = new List<TRing>(); double tunnelAcc, aspectMax = 2;
    double[] oa, orad, osp, oz; Random rnd = new Random();
    BitmapSource cover, bgNew, bgOld; double bgFade = 1;
    double bgBlurV = 50, bgBrightV = 50, bgRebuildAt = -1;
    double coverV = 50, coverScale = 1, coverScaleT = 1; FancySlider sCover; TextBlock tCover;
    FancySlider sBlur, sBright; TextBlock tBlur, tBright;
    Typeface tfBold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    Typeface tfReg = new Typeface("Segoe UI");

    // Settings
    int style = 0, prevStyle = 0, intensity = 2; double styleFade = 1, fadeRate = 1.6;
    bool autoCycle = false; double nextSwitch = 25; const double AutoInterval = 25;
    static readonly string[] StyleNames = { "Ring", "Horizon", "Waves", "Tunnel" };
    static readonly string[] IntNames = { "Minimal", "Medium", "Full" };
    const int GLOW = 0, RAYS = 1, SHAKE = 2, ZOOM = 3, FLASH = 4, SPARK = 5, ORBIT = 6, GHOST = 7, WAVE = 8, COLOR = 9, AURA = 10, NOTES = 11, DIM = 12, NFX = 13;
    static readonly double[,] Preset = {
        { 0.12, 0.0, 0.0, 0.15, 0.08, 0.0, 0.15, 0.0, 0.3, 0.25, 0.45, 0.35, 0.6 },
        { 0.5, 0.25, 0.0, 0.5, 0.35, 0.5, 0.5, 0.0, 0.6, 0.7, 0.75, 0.8, 0.3 },
        { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0 } };
    double[] fx = new double[NFX];
    Border settingsBtn, panel; List<Border> intChips = new List<Border>(), styleChips = new List<Border>(), autoChips = new List<Border>();
    double lastMove = -10, fsHintAt = -10; bool fullscreen = false;
    Border fsBtn; TextBlock fsGlyph;
    bool spinSpectrum = true; double specRot = 0; List<Border> spinChips = new List<Border>();
    // response settings (slider values 0..100, 50 = default)
    double atkV = 50, relV = 50, gainV = 50, atkMul = 1, relMul = 1, gainExtra = 0;
    bool settingsDirty = false; double dirtySince;
    FancySlider sAtk, sRel, sGain; TextBlock tAtk, tRel, tGain;
    string settingsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpotifyVisualizer", "settings.txt");

    public static volatile bool Alive = true, SpotifyRunning = false;
    double idle = 1, idleHue = 210;
    public static string ExtErr = null, CoverErr = null;
    static object extLk = new object();
    static string eArtist, eTitle, eCoverKey; static double ePos, eEnd; static long eStamp;
    static bool ePlaying, eHas, eTimeline, eCoverNew; static byte[] eCover;

    public static void SetExt(string a, string t, double p, long stamp, bool pl, double end) {
        lock (extLk) { eArtist = a; eTitle = t; ePos = p; eStamp = stamp; ePlaying = pl; eEnd = end; eTimeline = end > 0; eHas = true; }
    }
    public static void ClearExt() { lock (extLk) { eHas = false; } }
    public static void SetCover(byte[] data, string key) {
        lock (extLk) {
            if (eCover != null && key == eCoverKey && data.Length == eCover.Length) return;
            eCover = data; eCoverKey = key; eCoverNew = true;
        }
    }
    // ---------- Window ----------
    public static void Run() {
        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
        Application app = new Application();
        Window w = new Window();
        w.Title = "Visualizer";
        w.Width = 1280; w.Height = 800; w.Background = Brushes.Black;
        w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Grid root = new Grid();
        Viz v = new Viz(w);
        root.Children.Add(v);
        v.BuildOverlay(root);
        w.Content = root;
        w.KeyDown += (s, e) => v.OnKey(e);
        v.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2) v.ToggleFs(); else v.ShowPanel(false); };
        w.MouseMove += (s, e) => { v.lastMove = v.now; };
        w.Closed += (s, e) => { Alive = false; v.alive = false; };
        app.Run(w);
    }

    public Viz(Window w) {
        wnd = w;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        for (int i = 0; i < N; i++) win[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (N - 1)));
        int pc = 140; oa = new double[pc]; orad = new double[pc]; osp = new double[pc]; oz = new double[pc];
        for (int i = 0; i < pc; i++) {
            oa[i] = rnd.NextDouble() * Math.PI * 2; orad[i] = 1.4 + Math.Pow(rnd.NextDouble(), 0.8) * 2.3;
            osp[i] = (0.05 + rnd.NextDouble() * 0.12) * (rnd.Next(2) == 0 ? 1 : -1) / orad[i]; oz[i] = 0.5 + rnd.NextDouble() * 1.6;
        }
        LoadSettings();
        ApplyResponse();
        coverScaleT = CoverScaleOf(coverV); coverScale = coverScaleT; textScale = CoverScaleOf(textV);
        prevStyle = style;
        for (int k = 0; k < NFX; k++) fx[k] = Preset[intensity, k];
        Thread t = new Thread(CaptureLoop); t.IsBackground = true; t.Start();
        CompositionTarget.Rendering += OnFrame;
    }

    void LoadSettings() {
        try {
            if (!File.Exists(settingsFile)) return;
            foreach (string line in File.ReadAllLines(settingsFile)) {
                string[] kv = line.Split('=');
                if (kv.Length != 2) continue;
                int v; if (!int.TryParse(kv[1].Trim(), out v)) continue;
                if (kv[0].Trim() == "style" && v >= 0 && v < StyleNames.Length) style = v;
                if (kv[0].Trim() == "intensity" && v >= 0 && v < IntNames.Length) intensity = v;
                if (kv[0].Trim() == "auto") autoCycle = v == 1;
                if (kv[0].Trim() == "lyrics") showLyrics = v == 1;
                if (kv[0].Trim() == "spin") spinSpectrum = v == 1;
                if (kv[0].Trim() == "attack" && v >= 0 && v <= 100) atkV = v;
                if (kv[0].Trim() == "release" && v >= 0 && v <= 100) relV = v;
                if (kv[0].Trim() == "gain" && v >= 0 && v <= 100) gainV = v;
                if (kv[0].Trim() == "bgblur" && v >= 0 && v <= 100) bgBlurV = v;
                if (kv[0].Trim() == "bgbright" && v >= 0 && v <= 100) bgBrightV = v;
                if (kv[0].Trim() == "coversize" && v >= 0 && v <= 100) coverV = v;
                if (kv[0].Trim() == "textsize" && v >= 0 && v <= 100) textV = v;
            }
        } catch { }
    }
    void SaveSettings() {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsFile));
            File.WriteAllLines(settingsFile, new string[] { "style=" + style, "intensity=" + intensity, "auto=" + (autoCycle ? 1 : 0), "lyrics=" + (showLyrics ? 1 : 0), "spin=" + (spinSpectrum ? 1 : 0),
                "attack=" + (int)Math.Round(atkV), "release=" + (int)Math.Round(relV), "gain=" + (int)Math.Round(gainV),
                "bgblur=" + (int)Math.Round(bgBlurV), "bgbright=" + (int)Math.Round(bgBrightV), "coversize=" + (int)Math.Round(coverV), "textsize=" + (int)Math.Round(textV) });
        } catch { }
    }

    public void SetStyle(int s) { ChangeStyle(s, 1.6); nextSwitch = now + AutoInterval; }
    void ChangeStyle(int s, double rate) {
        if (s == style) return;
        prevStyle = style; style = s; styleFade = 0; fadeRate = rate;
        RefreshChips(); SaveSettings();
    }
    public void SetAuto(bool on) {
        if (on == autoCycle) return;
        autoCycle = on; nextSwitch = now + 4;
        RefreshChips(); SaveSettings();
    }
    void AutoStep() {
        if (!autoCycle || styleFade < 1) return;
        bool due = now >= nextSwitch;
        bool onBeat = now - lastKick < 0.05;
        if (due && (onBeat || now > nextSwitch + 6)) {
            int s = rnd.Next(StyleNames.Length - 1); if (s >= style) s++;
            ChangeStyle(s, 0.45);
            nextSwitch = now + AutoInterval;
        }
    }
    public void SetIntensity(int i) {
        if (i == intensity) return;
        intensity = i; RefreshChips(); SaveSettings();
    }

    public void OnKey(KeyEventArgs e) {
        if (e.Key == Key.F11 || e.Key == Key.F) ToggleFs();
        else if (e.Key == Key.D1 || e.Key == Key.NumPad1) SetStyle(0);
        else if (e.Key == Key.D2 || e.Key == Key.NumPad2) SetStyle(1);
        else if (e.Key == Key.D3 || e.Key == Key.NumPad3) SetStyle(2);
        else if (e.Key == Key.D4 || e.Key == Key.NumPad4) SetStyle(3);
        else if (e.Key == Key.M) SetIntensity((intensity + 1) % 3);
        else if (e.Key == Key.A) SetAuto(!autoCycle);
        else if (e.Key == Key.L) SetLyrics(!showLyrics);
        else if (e.Key == Key.R) SetSpin(!spinSpectrum);
        else if (e.Key == Key.Right) { lyrOffset += 0.25; lyrOffsetShown = now; }
        else if (e.Key == Key.Left) { lyrOffset -= 0.25; lyrOffsetShown = now; }
        else if (e.Key == Key.S) ShowPanel(!panelOpen);
        else if (e.Key == Key.Escape) {
            if (panelOpen) ShowPanel(false);
            else if (fullscreen) ToggleFs();
        }
    }

    public void ToggleFs() {
        if (fullscreen) {
            wnd.WindowStyle = WindowStyle.SingleBorderWindow; wnd.ResizeMode = ResizeMode.CanResize; wnd.WindowState = WindowState.Normal;
        } else {
            wnd.WindowState = WindowState.Normal; wnd.WindowStyle = WindowStyle.None; wnd.ResizeMode = ResizeMode.NoResize; wnd.WindowState = WindowState.Maximized;
        }
        fullscreen = !fullscreen;
        if (fullscreen) fsHintAt = now;
        if (fsGlyph != null) fsGlyph.Text = fullscreen ? "\uE73F" : "\uE740";
        lastMove = now;
    }

    // ---------- Settings overlay ----------
    static readonly Color Accent = Color.FromRgb(124, 92, 255);
    static readonly Color NeutralGrey = Color.FromRgb(92, 92, 104);
    SolidColorBrush accentBrush = new SolidColorBrush(Color.FromRgb(92, 92, 104));
    SolidColorBrush tabBrush = new SolidColorBrush(Color.FromRgb(124, 92, 255));
    static readonly FontFamily UiFont = new FontFamily("Segoe UI");
    bool panelOpen = false; double panelAnim = 0; int tab = 0;
    List<Border> tabChips = new List<Border>(); List<UIElement> tabPages = new List<UIElement>();
    Border autoSw, lyrSw;
    double textV = 50, textScale = 1;
    FancySlider sText; TextBlock tText;

    // custom slider that matches the app look (double-click resets)
    class FancySlider : Grid {
        public event Action Changed;
        public double Default = 50;
        double val;
        Border fill, thumb;
        public FancySlider(double v, Brush accent) {
            Height = 24; Background = Brushes.Transparent; Cursor = Cursors.Hand;
            Border track = new Border(); track.Height = 4; track.CornerRadius = new CornerRadius(2);
            track.Background = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)); track.VerticalAlignment = VerticalAlignment.Center; track.Margin = new Thickness(7, 0, 7, 0);
            fill = new Border(); fill.Height = 4; fill.CornerRadius = new CornerRadius(2); fill.Background = accent;
            fill.HorizontalAlignment = HorizontalAlignment.Left; fill.VerticalAlignment = VerticalAlignment.Center; fill.Margin = new Thickness(7, 0, 0, 0);
            thumb = new Border(); thumb.Width = 14; thumb.Height = 14; thumb.CornerRadius = new CornerRadius(7); thumb.Background = Brushes.White;
            thumb.HorizontalAlignment = HorizontalAlignment.Left; thumb.VerticalAlignment = VerticalAlignment.Center;
            DropShadowEffect sh = new DropShadowEffect(); sh.BlurRadius = 8; sh.ShadowDepth = 1; sh.Opacity = 0.5; thumb.Effect = sh;
            Children.Add(track); Children.Add(fill); Children.Add(thumb);
            val = v;
            SizeChanged += (s, e) => Place();
            MouseLeftButtonDown += (s, e) => {
                if (e.ClickCount == 2) Value = Default;
                else { CaptureMouse(); SetFrom(e.GetPosition(this).X); }
                e.Handled = true;
            };
            MouseMove += (s, e) => { if (IsMouseCaptured) SetFrom(e.GetPosition(this).X); };
            MouseLeftButtonUp += (s, e) => { if (IsMouseCaptured) ReleaseMouseCapture(); e.Handled = true; };
            MouseEnter += (s, e) => { thumb.Width = 16; thumb.Height = 16; thumb.CornerRadius = new CornerRadius(8); Place(); };
            MouseLeave += (s, e) => { thumb.Width = 14; thumb.Height = 14; thumb.CornerRadius = new CornerRadius(7); Place(); };
        }
        void SetFrom(double x) { double w = Math.Max(1, ActualWidth - 14); Value = Math.Max(0, Math.Min(100, (x - 7) / w * 100)); }
        public double Value {
            get { return val; }
            set { val = value; Place(); if (Changed != null) Changed(); }
        }
        void Place() {
            double w = Math.Max(0, ActualWidth - 14), x = w * val / 100;
            thumb.Margin = new Thickness(x + 7 - thumb.Width / 2, 0, 0, 0);
            fill.Width = Math.Max(0, x);
        }
    }

    TextBlock Txt(string text, double size, byte alpha, bool bold) {
        TextBlock t = new TextBlock(); t.Text = text; t.FontSize = size; t.FontFamily = UiFont;
        t.Foreground = Br(Color.FromArgb(alpha, 255, 255, 255));
        if (bold) t.FontWeight = FontWeights.SemiBold;
        return t;
    }

    // card = rounded group with a small caption
    Border Card(string caption, params UIElement[] items) {
        Border b = new Border(); b.CornerRadius = new CornerRadius(12); b.Padding = new Thickness(12, 10, 12, 10); b.Margin = new Thickness(0, 0, 0, 10);
        b.Background = Br(Color.FromArgb(14, 255, 255, 255)); b.BorderBrush = Br(Color.FromArgb(18, 255, 255, 255)); b.BorderThickness = new Thickness(1);
        StackPanel sp = new StackPanel();
        TextBlock h = Txt(caption.ToUpperInvariant(), 10.5, 120, true); h.Margin = new Thickness(1, 0, 0, 8);
        sp.Children.Add(h);
        foreach (UIElement u in items) sp.Children.Add(u);
        b.Child = sp;
        return b;
    }

    // segmented control (pill buttons in a shared track)
    Border Segmented(string[] names, Action<int> pick, List<Border> store, int cols) {
        Border box = new Border(); box.CornerRadius = new CornerRadius(10); box.Padding = new Thickness(3);
        box.Background = Br(Color.FromArgb(20, 255, 255, 255));
        System.Windows.Controls.Primitives.UniformGrid ug = new System.Windows.Controls.Primitives.UniformGrid(); ug.Columns = cols;
        for (int i = 0; i < names.Length; i++) {
            int idx = i;
            Border it = new Border(); it.CornerRadius = new CornerRadius(8); it.Padding = new Thickness(4, 6, 4, 7); it.Margin = new Thickness(1);
            it.Cursor = Cursors.Hand; it.Background = Brushes.Transparent;
            TextBlock tb = Txt(names[i], 12.5, 190, false); tb.HorizontalAlignment = HorizontalAlignment.Center; tb.TextTrimming = TextTrimming.CharacterEllipsis;
            it.Child = tb;
            it.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            it.MouseLeftButtonUp += (s, e) => { pick(idx); e.Handled = true; };
            it.MouseEnter += (s, e) => { if (it.Tag == null) it.Background = Br(Color.FromArgb(22, 255, 255, 255)); };
            it.MouseLeave += (s, e) => { if (it.Tag == null) it.Background = Brushes.Transparent; };
            store.Add(it); ug.Children.Add(it);
        }
        box.Child = ug;
        return box;
    }

    void MarkSeg(Border b, bool on) { MarkSeg(b, on, accentBrush); }
    void MarkSeg(Border b, bool on, Brush onBrush) {
        b.Tag = on ? (object)true : null;
        b.Background = on ? onBrush : Brushes.Transparent;
        TextBlock tb = b.Child as TextBlock;
        if (tb != null) { tb.Foreground = on ? Brushes.White : Br(Color.FromArgb(190, 255, 255, 255)); tb.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal; }
    }

    // row with title, description and an on/off switch
    UIElement ToggleRow(string title, string desc, Action click, out Border sw) {
        Grid g = new Grid(); g.Margin = new Thickness(0, 2, 0, 2); g.Cursor = Cursors.Hand; g.Background = Brushes.Transparent;
        g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        StackPanel tx = new StackPanel(); tx.VerticalAlignment = VerticalAlignment.Center;
        tx.Children.Add(Txt(title, 13, 235, false));
        TextBlock d = Txt(desc, 11, 120, false); d.TextWrapping = TextWrapping.Wrap; d.Margin = new Thickness(0, 1, 8, 0); tx.Children.Add(d);
        Border s0 = new Border(); s0.Width = 38; s0.Height = 22; s0.CornerRadius = new CornerRadius(11); s0.VerticalAlignment = VerticalAlignment.Center;
        Border knob = new Border(); knob.Width = 16; knob.Height = 16; knob.CornerRadius = new CornerRadius(8); knob.Background = Brushes.White; knob.Margin = new Thickness(3, 0, 3, 0);
        knob.VerticalAlignment = VerticalAlignment.Center;
        s0.Child = knob;
        Grid.SetColumn(s0, 1);
        g.Children.Add(tx); g.Children.Add(s0);
        g.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
        g.MouseLeftButtonUp += (s, e) => { click(); e.Handled = true; };
        sw = s0;
        return g;
    }

    void MarkToggle(Border sw, bool on) {
        if (sw == null) return;
        sw.Background = on ? (Brush)accentBrush : Br(Color.FromArgb(45, 255, 255, 255));
        Border knob = sw.Child as Border;
        if (knob != null) knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    }

    // slider row: label | slider | value
    UIElement SliderRow(string label, double value, out FancySlider slider, out TextBlock valText) {
        Grid g = new Grid(); g.Margin = new Thickness(0, 1, 0, 3);
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        TextBlock l = Txt(label, 12.5, 220, false); l.VerticalAlignment = VerticalAlignment.Center;
        FancySlider s = new FancySlider(value, accentBrush); s.Margin = new Thickness(0, 0, 6, 0);
        TextBlock v = Txt("", 11.5, 150, false); v.TextAlignment = TextAlignment.Right; v.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(s, 1); Grid.SetColumn(v, 2);
        g.Children.Add(l); g.Children.Add(s); g.Children.Add(v);
        slider = s; valText = v;
        return g;
    }

    Border SmallButton(string text, Action click) {
        Border b = new Border(); b.CornerRadius = new CornerRadius(8); b.Padding = new Thickness(10, 4, 10, 5); b.Margin = new Thickness(0, 6, 0, 0);
        b.HorizontalAlignment = HorizontalAlignment.Right; b.Cursor = Cursors.Hand; b.Background = Br(Color.FromArgb(18, 255, 255, 255));
        b.Child = Txt(text, 11.5, 170, false);
        b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
        b.MouseLeftButtonUp += (s, e) => { click(); e.Handled = true; };
        b.MouseEnter += (s, e) => { b.Background = Br(Color.FromArgb(40, 255, 255, 255)); };
        b.MouseLeave += (s, e) => { b.Background = Br(Color.FromArgb(18, 255, 255, 255)); };
        return b;
    }

    Border RoundButton(string glyph, string font, double size, string tip, Action click, double rightMargin) {
        Border b = new Border(); b.Width = 32; b.Height = 32; b.CornerRadius = new CornerRadius(16);
        b.Background = Br(Color.FromArgb(35, 255, 255, 255));
        b.HorizontalAlignment = HorizontalAlignment.Right; b.VerticalAlignment = VerticalAlignment.Bottom;
        b.Margin = new Thickness(0, 0, rightMargin, 14); b.Cursor = Cursors.Hand; b.Opacity = 0.3; b.ToolTip = tip;
        TextBlock g = new TextBlock(); g.Text = glyph; g.FontFamily = new FontFamily(font); g.FontSize = size;
        g.Foreground = Brushes.White; g.HorizontalAlignment = HorizontalAlignment.Center; g.VerticalAlignment = VerticalAlignment.Center;
        b.Child = g;
        b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
        b.MouseLeftButtonUp += (s, e) => { click(); e.Handled = true; };
        return b;
    }

    public void BuildOverlay(Grid root) {
        settingsBtn = RoundButton("\ue713", "Segoe MDL2 Assets", 14, "Settings", () => ShowPanel(!panelOpen), 14);
        fsBtn = RoundButton("\ue740", "Segoe MDL2 Assets", 13, "Fullscreen (F11)", () => ToggleFs(), 54);
        fsGlyph = (TextBlock)fsBtn.Child;

        panel = new Border();
        panel.Width = 360; panel.CornerRadius = new CornerRadius(18); panel.Padding = new Thickness(16, 14, 16, 12);
        panel.Background = Br(Color.FromArgb(236, 15, 13, 22));
        panel.BorderBrush = Br(Color.FromArgb(28, 255, 255, 255)); panel.BorderThickness = new Thickness(1);
        panel.HorizontalAlignment = HorizontalAlignment.Right; panel.VerticalAlignment = VerticalAlignment.Bottom;
        panel.Margin = new Thickness(0, 0, 14, 56); panel.Visibility = Visibility.Collapsed; panel.Opacity = 0;
        panel.RenderTransform = new TranslateTransform(0, 12);
        DropShadowEffect ps = new DropShadowEffect(); ps.BlurRadius = 30; ps.ShadowDepth = 4; ps.Opacity = 0.55; panel.Effect = ps;
        panel.MouseLeftButtonDown += (s, e) => { e.Handled = true; };

        DockPanel dock = new DockPanel();

        // header
        Grid head = new Grid(); head.Margin = new Thickness(2, 0, 0, 12);
        head.ColumnDefinitions.Add(new ColumnDefinition()); head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        StackPanel ht = new StackPanel();
        ht.Children.Add(Txt("Settings", 17, 245, true));
        ht.Children.Add(Txt("Spotify Visualizer", 11, 110, false));
        Border close = new Border(); close.Width = 28; close.Height = 28; close.CornerRadius = new CornerRadius(14); close.Cursor = Cursors.Hand;
        close.Background = Br(Color.FromArgb(18, 255, 255, 255)); close.VerticalAlignment = VerticalAlignment.Top;
        TextBlock cx = new TextBlock(); cx.Text = "\ue711"; cx.FontFamily = new FontFamily("Segoe MDL2 Assets"); cx.FontSize = 10; cx.Foreground = Brushes.White;
        cx.HorizontalAlignment = HorizontalAlignment.Center; cx.VerticalAlignment = VerticalAlignment.Center; close.Child = cx;
        close.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
        close.MouseLeftButtonUp += (s, e) => { ShowPanel(false); e.Handled = true; };
        close.MouseEnter += (s, e) => { close.Background = Br(Color.FromArgb(45, 255, 255, 255)); };
        close.MouseLeave += (s, e) => { close.Background = Br(Color.FromArgb(18, 255, 255, 255)); };
        Grid.SetColumn(close, 1);
        head.Children.Add(ht); head.Children.Add(close);
        DockPanel.SetDock(head, Dock.Top); dock.Children.Add(head);

        // tabs
        Border tabs = Segmented(new string[] { "Visuals", "Audio", "Display" }, i => SetTab(i), tabChips, 3);
        tabs.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(tabs, Dock.Top); dock.Children.Add(tabs);

        // footer
        TextBlock keys = Txt("F11 Fullscreen \u00b7 Esc Close \u00b7 1-4 Style \u00b7 M Intensity \u00b7 R Rotate \u00b7 A Auto \u00b7 L Lyrics", 10.5, 85, false);
        keys.TextWrapping = TextWrapping.Wrap; keys.Margin = new Thickness(2, 6, 0, 0);
        DockPanel.SetDock(keys, Dock.Bottom); dock.Children.Add(keys);

        // page 1: visuals
        StackPanel p1 = new StackPanel();
        p1.Children.Add(Card("Style", Segmented(StyleNames, i => SetStyle(i), styleChips, 4)));
        p1.Children.Add(Card("Intensity", Segmented(IntNames, i => SetIntensity(i), intChips, 3)));
        p1.Children.Add(Card("Spectrum", Segmented(new string[] { "Rotate", "Static" }, i => SetSpin(i == 0), spinChips, 2)));
        p1.Children.Add(Card("Automation", ToggleRow("Auto switch", "Changes the style on the beat every ~25 s and on new songs", () => SetAuto(!autoCycle), out autoSw)));

        // page 2: audio
        StackPanel p2 = new StackPanel();
        UIElement rA = SliderRow("Attack", atkV, out sAtk, out tAtk);
        UIElement rR = SliderRow("Release", relV, out sRel, out tRel);
        UIElement rG = SliderRow("Gain", gainV, out sGain, out tGain);
        TextBlock rdesc = Txt("Attack: how fast it reacts. Release: how long it holds. Gain: overall strength. Double-click a slider to reset it.", 11, 110, false);
        rdesc.TextWrapping = TextWrapping.Wrap; rdesc.Margin = new Thickness(0, 4, 0, 0);
        p2.Children.Add(Card("Response", rA, rR, rG, rdesc, SmallButton("Reset", () => { sAtk.Value = 50; sRel.Value = 50; sGain.Value = 50; })));
        sAtk.Changed += OnSlider; sRel.Changed += OnSlider; sGain.Changed += OnSlider;

        // page 3: display
        StackPanel p3 = new StackPanel();
        UIElement rC = SliderRow("Record", coverV, out sCover, out tCover);
        UIElement rT = SliderRow("Text", textV, out sText, out tText);
        p3.Children.Add(Card("Size", rC, rT, SmallButton("Reset", () => { sCover.Value = 50; sText.Value = 50; })));
        sCover.Changed += OnCoverSlider; sText.Changed += OnTextSlider;
        UIElement rB = SliderRow("Blur", bgBlurV, out sBlur, out tBlur);
        UIElement rH = SliderRow("Brightness", bgBrightV, out sBright, out tBright);
        p3.Children.Add(Card("Background", rB, rH, SmallButton("Reset", () => { sBlur.Value = 50; sBright.Value = 50; })));
        sBlur.Changed += () => OnBgSlider(true); sBright.Changed += () => OnBgSlider(false);
        p3.Children.Add(Card("Lyrics", ToggleRow("Show lyrics", "Synced lyrics from lrclib.net. Use \u2190 / \u2192 to fine-tune timing.", () => SetLyrics(!showLyrics), out lyrSw)));

        tabPages.Add(p1); tabPages.Add(p2); tabPages.Add(p3);
        Grid pages = new Grid();
        foreach (UIElement p in tabPages) pages.Children.Add(p);
        ScrollViewer sv = new ScrollViewer(); sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled; sv.Content = pages; sv.Padding = new Thickness(0, 0, 2, 0);
        dock.Children.Add(sv);
        panel.Child = dock;

        root.Children.Add(panel);
        root.Children.Add(settingsBtn);
        root.Children.Add(fsBtn);

        ApplyResponse(); UpdateBgLabels(); UpdateSizeLabels();
        SetTab(0);
        RefreshChips();
    }

    void SetTab(int i) {
        tab = i;
        for (int k = 0; k < tabPages.Count; k++) tabPages[k].Visibility = k == i ? Visibility.Visible : Visibility.Collapsed;
        for (int k = 0; k < tabChips.Count; k++) MarkSeg(tabChips[k], k == i, tabBrush);
    }

    void ApplyResponse() {
        atkMul = Math.Pow(10, -(atkV - 50) / 50.0);
        relMul = Math.Pow(10, -(relV - 50) / 50.0);
        gainExtra = (gainV - 50) / 50.0 * 12;
        if (tAtk != null) {
            tAtk.Text = Math.Round(1000 / (60 * atkMul)) + " ms";
            tRel.Text = Math.Round(1000 / (10 * relMul)) + " ms";
            tGain.Text = (gainExtra >= 0 ? "+" : "") + gainExtra.ToString("0.0", CultureInfo.InvariantCulture) + " dB";
        }
    }

    static double CoverScaleOf(double v) { return Math.Pow(1.6, (v - 50) / 50.0); }

    void UpdateSizeLabels() {
        if (tCover == null) return;
        tCover.Text = Math.Round(CoverScaleOf(coverV) * 100) + " %";
        tText.Text = Math.Round(CoverScaleOf(textV) * 100) + " %";
    }

    void OnCoverSlider() {
        coverV = sCover.Value; coverScaleT = CoverScaleOf(coverV);
        UpdateSizeLabels(); settingsDirty = true; dirtySince = now;
    }

    void OnTextSlider() {
        textV = sText.Value; textScale = CoverScaleOf(textV);
        UpdateSizeLabels(); settingsDirty = true; dirtySince = now;
    }

    void UpdateBgLabels() {
        if (tBlur == null) return;
        tBlur.Text = Math.Round(bgBlurV * 1.04) + " px";
        tBright.Text = Math.Round(bgBrightV) + " %";
    }

    void OnBgSlider(bool blur) {
        bgBlurV = sBlur.Value; bgBrightV = sBright.Value;
        if (blur) bgRebuildAt = now + 0.15;
        UpdateBgLabels();
        settingsDirty = true; dirtySince = now;
    }

    void OnSlider() {
        atkV = sAtk.Value; relV = sRel.Value; gainV = sGain.Value;
        ApplyResponse();
        settingsDirty = true; dirtySince = now;
    }

    public void ShowPanel(bool show) {
        if (panel == null) return;
        panelOpen = show;
        if (show) panel.Visibility = Visibility.Visible;
        lastMove = now;
    }

    void RefreshChips() {
        for (int i = 0; i < intChips.Count; i++) MarkSeg(intChips[i], i == intensity);
        for (int i = 0; i < styleChips.Count; i++) MarkSeg(styleChips[i], i == style);
        for (int i = 0; i < spinChips.Count; i++) MarkSeg(spinChips[i], (i == 0) == spinSpectrum);
        MarkToggle(autoSw, autoCycle);
        MarkToggle(lyrSw, showLyrics);
    }

    void UpdateOverlay() {
        if (settingsBtn == null) return;
        if (settingsDirty && now - dirtySince > 0.8) { settingsDirty = false; SaveSettings(); }
        // accent color follows the cover palette
        Color ac = NeutralGrey;
        if (track != null && idle < 0.5 && cover != null) {
            ac = Hsv(pal[0], Math.Max(0.35, 0.85 * palS[0] * Math.Max(0.4, palSat)), 0.85, 1);
            double lum = (0.2126 * ac.R + 0.7152 * ac.G + 0.0722 * ac.B) / 255;
            if (lum > 0.42) { double f = 0.42 / lum; ac = Color.FromRgb((byte)(ac.R * f), (byte)(ac.G * f), (byte)(ac.B * f)); }
        }
        Color cur = accentBrush.Color;
        double k = 1 - Math.Exp(-dt * 3);
        accentBrush.Color = Color.FromRgb((byte)(cur.R + (ac.R - cur.R) * k), (byte)(cur.G + (ac.G - cur.G) * k), (byte)(cur.B + (ac.B - cur.B) * k));
        // panel open/close animation
        panelAnim = Ease(panelAnim, panelOpen ? 1 : 0, 14, 14, dt);
        if (!panelOpen && panelAnim < 0.01 && panel.Visibility == Visibility.Visible) panel.Visibility = Visibility.Collapsed;
        panel.Opacity = panelAnim;
        ((TranslateTransform)panel.RenderTransform).Y = (1 - panelAnim) * 12;
        if (panelOpen && ActualHeight > 100) panel.MaxHeight = Math.Max(200, ActualHeight - 76);
        bool active = panelOpen || now - lastMove < 2.5;
        double target = settingsBtn.IsMouseOver || panelOpen ? 0.95 : (active ? 0.3 : 0);
        settingsBtn.Opacity += (target - settingsBtn.Opacity) * (1 - Math.Exp(-dt * 8));
        settingsBtn.IsHitTestVisible = settingsBtn.Opacity > 0.05;
        double tf = fsBtn.IsMouseOver ? 0.95 : (active ? 0.3 : 0);
        fsBtn.Opacity += (tf - fsBtn.Opacity) * (1 - Math.Exp(-dt * 8));
        fsBtn.IsHitTestVisible = fsBtn.Opacity > 0.05;
        Cursor want = fullscreen && !active ? Cursors.None : null;
        if (wnd.Cursor != want) wnd.Cursor = want;
    }

    // ---------- Helpers ----------
    static double Clamp01(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
    static Color Hsv(double h, double s, double v, double a) {
        h = ((h % 360) + 360) % 360; s = Clamp01(s); v = Clamp01(v);
        double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c, r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
        return Color.FromArgb((byte)(Clamp01(a) * 255), (byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
    static void ToHsv(double r, double g, double b, out double h, out double s, out double v) {
        double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)), d = mx - mn;
        v = mx; s = mx <= 0 ? 0 : d / mx; h = 0;
        if (d > 0) {
            if (mx == r) h = 60 * (((g - b) / d) % 6); else if (mx == g) h = 60 * ((b - r) / d + 2); else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
        }
    }
    static Color Clear(Color c) { return Color.FromArgb(0, c.R, c.G, c.B); }
    static SolidColorBrush Br(Color c) { return new SolidColorBrush(c); }
    static double LerpAngle(double a, double b, double k) { double d = (((b - a) % 360) + 540) % 360 - 180; return a + d * k; }
    static Point P(double a, double r) { return new Point(Math.Cos(a) * r, Math.Sin(a) * r); }
    static RadialGradientBrush Glow(Color c) { return new RadialGradientBrush(c, Clear(c)); }
    static Pen RoundPen(Color c, double w) { Pen p = new Pen(Br(c), w); p.StartLineCap = PenLineCap.Round; p.EndLineCap = PenLineCap.Round; p.LineJoin = PenLineJoin.Round; return p; }
    static Geometry Arc(double r, double a0, double sweep) {
        sweep = Math.Min(sweep, 359.9);
        StreamGeometry g = new StreamGeometry();
        using (StreamGeometryContext c = g.Open()) {
            double s0 = a0 * Math.PI / 180, s1 = (a0 + sweep) * Math.PI / 180;
            c.BeginFigure(P(s0, r), false, false);
            c.ArcTo(P(s1, r), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        return g;
    }
    static Geometry Smooth(Point[] p, bool fill) {
        StreamGeometry g = new StreamGeometry(); int n = p.Length;
        using (StreamGeometryContext c = g.Open()) {
            c.BeginFigure(p[0], fill, true);
            for (int i = 0; i < n; i++) {
                Point p0 = p[(i - 1 + n) % n], p1 = p[i], p2 = p[(i + 1) % n], p3 = p[(i + 2) % n];
                c.BezierTo(new Point(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6),
                           new Point(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6), p2, true, true);
            }
        }
        return g;
    }
    static void SmoothSeg(StreamGeometryContext c, Point[] p) {
        int n = p.Length;
        for (int i = 0; i < n - 1; i++) {
            Point p0 = p[Math.Max(0, i - 1)], p1 = p[i], p2 = p[i + 1], p3 = p[Math.Min(n - 1, i + 2)];
            c.BezierTo(new Point(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6),
                       new Point(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6), p2, true, true);
        }
    }
    static Geometry SmoothOpen(Point[] p) {
        StreamGeometry g = new StreamGeometry();
        using (StreamGeometryContext c = g.Open()) { c.BeginFigure(p[0], false, false); SmoothSeg(c, p); }
        return g;
    }
    static Geometry Band(Point[] top, Point[] bottom) {
        StreamGeometry g = new StreamGeometry();
        using (StreamGeometryContext c = g.Open()) {
            c.BeginFigure(top[0], true, true); SmoothSeg(c, top);
            Point[] rb = new Point[bottom.Length];
            for (int i = 0; i < bottom.Length; i++) rb[i] = bottom[bottom.Length - 1 - i];
            c.LineTo(rb[0], true, true); SmoothSeg(c, rb);
        }
        return g;
    }
    static Geometry Polygon(double r, int sides, double rotation) {
        StreamGeometry g = new StreamGeometry();
        using (StreamGeometryContext c = g.Open()) {
            c.BeginFigure(P(rotation, r), false, true);
            for (int i = 1; i < sides; i++) c.LineTo(P(rotation + i * 2 * Math.PI / sides, r), true, true);
        }
        return g;
    }
    int Bin(double f) { return Math.Max(1, Math.Min(NB - 1, (int)Math.Round(f * N / rate))); }
    double Level(double f0, double f1) {
        int i0 = Bin(f0), i1 = Math.Max(i0 + 1, Bin(f1)); double s = 0;
        for (int i = i0; i < i1; i++) s += mag[i] * mag[i];
        return Math.Sqrt(s / (i1 - i0));
    }
    static double Ease(double v, double target, double upRate, double downRate, double dt) {
        return v + (target - v) * (1 - Math.Exp(-dt * (target > v ? upRate : downRate)));
    }
    double Hue(int k) { return LerpAngle(pal[0], pal[k % 3], fx[COLOR]); }
    double Sat(double s) { return s * (0.35 + 0.65 * fx[COLOR]) * palSat; }
    // position u (0..1, cyclic) along the cover palette pal0 -> pal1 -> pal2 -> pal0
    double PalHue(double u) {
        u -= Math.Floor(u); double x = u * 3; int i = (int)x; double f = x - i;
        return LerpAngle(pal[i % 3], pal[(i + 1) % 3], f);
    }
    static Color Mix(Color a, Color b, double f) {
        f = Clamp01(f);
        return Color.FromArgb(255, (byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));
    }
    static Color WithA(Color c, double a) { return Color.FromArgb((byte)(Clamp01(a) * 255), c.R, c.G, c.B); }
    // palette endpoint i (real cover color); other colors blend toward color 0 when COLOR intensity is low
    Color Ep(int i, double s, double v) {
        Color c0 = Hsv(pal[0], s * palS[0], v, 1);
        if (i == 0) return c0;
        return Mix(c0, Hsv(pal[i], s * palS[i], v, 1), fx[COLOR]);
    }
    Color Col(int k, double s, double v, double a) { return WithA(Ep(((k % 3) + 3) % 3, s, v), a); }
    // cyclic position along the palette, mixed in RGB (no trip around the color wheel)
    Color ColAt(double u, double s, double v, double a) {
        u -= Math.Floor(u); double x = u * 3; int i = ((int)x) % 3; double f = x - Math.Floor(x); f = f * f * (3 - 2 * f);
        return WithA(Mix(Ep(i, s, v), Ep((i + 1) % 3, s, v), f), a);
    }
    // linear 0..1: color 0 -> color 1 -> color 2 (used for the frequency gradient)
    Color ColLin(double k, double s, double v, double a) {
        k = Clamp01(k); double x = k * 2; int i = Math.Min(1, (int)x); double f = x - i;
        return WithA(Mix(Ep(i, s, v), Ep(i + 1, s, v), f), a);
    }
    Color AccentCol(double s, double v, double a) { return noteStr > 0.25 ? ColAt(noteU, s, v, a) : Col(2, s, v, a); }
    double NoteHue(int f5) { return LerpAngle(pal[0], PalHue(f5 / 12.0), 0.15 + 0.85 * fx[COLOR]); }
    double AccentHue() { return noteStr > 0.25 ? LerpAngle(pal[0], noteHue, fx[COLOR]) : Hue(2); }

    // ---------- Frame ----------
    void OnFrame(object sender, EventArgs e) {
        RenderingEventArgs ra = e as RenderingEventArgs;
        if (ra != null) { if (ra.RenderingTime == lastRT) return; lastRT = ra.RenderingTime; }
        try {
            now = sw.Elapsed.TotalSeconds; dt = Math.Min(0.05, Math.Max(0.001, now - lastT)); lastT = now;
            if (playing) pos += dt;
            if (now - lastPoll > 0.2) { lastPoll = now; PollSpotify(); }
            CheckCover();
            Analyse();
            Update();
            UpdateLyrics();
            UpdateOverlay();
        } catch (Exception ex) { err = ex.Message; }
        InvalidateVisual();
    }

    void PollSpotify() {
        if (!SpotifyRunning) return;
        bool has, pl, tlOk; string ea, et, eal; double ep, ee; long st;
        lock (extLk) { has = eHas; ea = eArtist; et = eTitle; eal = eAlbum; ep = ePos; ee = eEnd; st = eStamp; pl = ePlaying; tlOk = eTimeline; }
        if (has && !string.IsNullOrEmpty(et)) {
            playing = pl; extSync = tlOk;
            string key = ea + " - " + et;
            if (key != track) { if (track != null && autoCycle) nextSwitch = Math.Min(nextSwitch, now + 1.5); track = key; artist = ea; title = et; album = eal; pos = 0; songLen = 0; NewTrackLyrics(); }
            if (tlOk) { pos = ep + (pl ? (DateTime.UtcNow.Ticks - st) / 1e7 : 0); songLen = ee; }
            return;
        }
        extSync = false; songLen = 0;
        string wt = null;
        foreach (Process p in Process.GetProcessesByName("Spotify")) {
            try { if (!string.IsNullOrEmpty(p.MainWindowTitle)) wt = p.MainWindowTitle; } catch { }
            p.Dispose();
        }
        if (wt == null) return;
        int k = wt.IndexOf(" - ");
        if (k < 0) { playing = false; return; }
        playing = true;
        if (wt != track) { track = wt; artist = wt.Substring(0, k); title = wt.Substring(k + 3); album = ""; NewTrackLyrics(); }
    }

    void CheckCover() {
        byte[] data = null;
        lock (extLk) { if (eCoverNew) { data = eCover; eCoverNew = false; } }
        if (data == null) return;
        try {
            BitmapImage bi = new BitmapImage();
            bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = new MemoryStream(data); bi.EndInit(); bi.Freeze();

            TransformedBitmap tb = new TransformedBitmap(bi, new ScaleTransform(32.0 / bi.PixelWidth, 32.0 / bi.PixelHeight));
            FormatConvertedBitmap fc = new FormatConvertedBitmap(tb, PixelFormats.Bgra32, null, 0);
            int pw = fc.PixelWidth, ph = fc.PixelHeight; byte[] px = new byte[pw * ph * 4];
            fc.CopyPixels(px, pw * 4, 0);
            double[] hist = new double[36]; double tot = 0, satSum = 0, valSum = 0;
            int np = pw * ph; double[] ph_ = new double[np], ps_ = new double[np], pw_ = new double[np];
            for (int i = 0; i < np; i++) {
                double h, s, v; ToHsv(px[i * 4 + 2] / 255.0, px[i * 4 + 1] / 255.0, px[i * 4] / 255.0, out h, out s, out v);
                double wgt = s * s * v; hist[((int)(h / 10)) % 36] += wgt; tot += wgt; satSum += s * v; valSum += v;
                ph_[i] = h; ps_[i] = s; pw_[i] = wgt;
            }
            double[] sm = new double[36];
            for (int i = 0; i < 36; i++) sm[i] = hist[i] * 0.5 + (hist[(i + 35) % 36] + hist[(i + 1) % 36]) * 0.25;
            if (tot / (pw * ph) > 0.02) {
                int[] pick = new int[3]; int cnt = 0;
                for (int k = 0; k < 3; k++) {
                    int best = -1; double bv = 0;
                    for (int i = 0; i < 36; i++) {
                        bool ok = true;
                        for (int q = 0; q < cnt; q++) { int d = Math.Abs(i - pick[q]); d = Math.Min(d, 36 - d); if (d < 4) ok = false; }
                        if (ok && sm[i] > bv) { bv = sm[i]; best = i; }
                    }
                    if (best < 0 || bv < tot * 0.015 || (cnt > 0 && bv < sm[pick[0]] * 0.25)) break;
                    pick[cnt++] = best;
                }
                if (cnt > 0) {
                    double[] ch = new double[3], cs = new double[3];
                    for (int k = 0; k < cnt; k++) {
                        double c0 = pick[k] * 10 + 5, sx = 0, sy = 0, ssum = 0, wsum = 0;
                        for (int i = 0; i < np; i++) {
                            double d = Math.Abs(((ph_[i] - c0) % 360 + 540) % 360 - 180);
                            if (d > 18) continue;
                            double a = ph_[i] * Math.PI / 180;
                            sx += Math.Cos(a) * pw_[i]; sy += Math.Sin(a) * pw_[i]; ssum += ps_[i] * pw_[i]; wsum += pw_[i];
                        }
                        ch[k] = wsum > 0 ? (Math.Atan2(sy, sx) * 180 / Math.PI + 360) % 360 : c0;
                        cs[k] = wsum > 0 ? ssum / wsum : 0.6;
                    }
                    palT[0] = ch[0]; palST[0] = Math.Max(0.3, Math.Min(1, cs[0] * 1.25));
                    if (cnt > 1) { palT[1] = ch[1]; palST[1] = Math.Max(0.3, Math.Min(1, cs[1] * 1.25)); }
                    else { palT[1] = ch[0] + 12; palST[1] = palST[0] * 0.45; }
                    if (cnt > 2) { palT[2] = ch[2]; palST[2] = Math.Max(0.3, Math.Min(1, cs[2] * 1.25)); }
                    else { palT[2] = ch[0] - 12; palST[2] = palST[0]; }
                }
            }

            BitmapSource rtb = BuildBgImage(bi);

            palSatT = Math.Max(0.15, Math.Min(1, 0.15 + (satSum / Math.Max(1e-6, valSum)) * 1.7));
            bgOld = bgNew; bgNew = rtb; bgFade = bgOld != null ? 0 : 1;
            if (cover != null && fx[GHOST] > 0.5) ghosts.Add(0);
            cover = bi;
        } catch (Exception ex) { CoverErr = "Cover image: " + ex.Message; }
    }

    BitmapSource BuildBgImage(BitmapSource src) {
        const int R = 512, M = 64;
        double radius = bgBlurV * 1.04;
        Image img = new Image(); img.Source = src; img.Stretch = Stretch.Fill;
        img.Width = R + 2 * M; img.Height = R + 2 * M; img.Margin = new Thickness(-M);
        if (radius > 0.5) { BlurEffect be = new BlurEffect(); be.Radius = radius; be.KernelType = KernelType.Gaussian; img.Effect = be; }
        Grid gr = new Grid(); gr.Width = R; gr.Height = R; gr.ClipToBounds = true; gr.Children.Add(img);
        gr.Measure(new Size(R, R)); gr.Arrange(new Rect(0, 0, R, R));
        RenderTargetBitmap rtb = new RenderTargetBitmap(R, R, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(gr); rtb.Freeze();
        return rtb;
    }

    // ---------- Analysis ----------
    double Tilt(double f) { return 3 * Math.Log(Math.Max(f, 20) / 1000, 2); }
    double Rms(double[] src, double f0, double f1) {
        int i0 = Bin(f0), i1 = Math.Max(i0 + 1, Bin(f1)); double s = 0;
        for (int i = i0; i < i1; i++) s += src[i] * src[i];
        return Math.Sqrt(s / (i1 - i0));
    }
    double Db(double x) { return 20 * Math.Log10(x + 1e-9); }

    void Analyse() {
        lock (lk) {
            for (int i = 0; i < N; i++) {
                int k = (rpos + i) % N;
                re[i] = ring[k] * win[i]; im[i] = 0; re2[i] = ringS[k] * win[i]; im2[i] = 0;
            }
            for (int i = 0; i < WAV; i++) wav[i] = ring[(rpos + N - WAV + i) % N];
        }
        FFT(re, im); FFT(re2, im2);

        // Mid (M) and side (S) separately: vocals usually sit in the stereo center
        double mx = 1e-9, sumM = 0, sumS = 0;
        int v0 = Bin(200), v1 = Bin(4000);
        for (int i = 0; i < NB; i++) {
            double mM = Math.Sqrt(re[i] * re[i] + im[i] * im[i]) * 4.0 / N;
            double mS = Math.Sqrt(re2[i] * re2[i] + im2[i] * im2[i]) * 4.0 / N;
            mag[i] = Math.Sqrt(mM * mM + mS * mS);
            if (mag[i] > mx) mx = mag[i];
            if (i >= v0 && i <= v1) { sumM += mM * mM; sumS += mS * mS; }
            magV[i] = mM; magI[i] = mS;
        }
        sideRatio = Ease(sideRatio, Math.Sqrt(sumS / (sumM + 1e-12)), 2, 2, dt);
        bool mono = sideRatio < 0.04;
        double lgSum = 0, linSum = 0; int cnt = 0;
        for (int i = 0; i < NB; i++) {
            double f = i * (double)rate / N, mM = magV[i], mS = magI[i];
            double w = f < 160 ? 0 : f < 250 ? (f - 160) / 90 : f < 4500 ? 1 : f < 7000 ? (7000 - f) / 2500 : 0;
            double voc = (mono ? mM * 0.55 : Math.Max(0, mM - 1.5 * mS)) * w;
            magV[i] = voc;
            magI[i] = Math.Sqrt(Math.Max(0, mag[i] * mag[i] - voc * voc));
            if (i >= v0 && i <= v1) { lgSum += Math.Log(voc + 1e-7); linSum += voc + 1e-7; cnt++; }
        }
        double flat = Math.Exp(lgSum / cnt) / (linSum / cnt);
        tonal = Ease(tonal, Clamp01((0.45 - flat) / 0.35), 8, 4, dt);

        // shared gain (same for all bands so ratios stay intact)
        peakDb = Math.Max(Db(mx), peakDb - dt * 1.5);
        gainDb = Ease(gainDb, Math.Max(0, Math.Min(30, -12 - peakDb)), 1, 1, dt);

        double wm = 0; for (int i = 0; i < WAV; i++) wm = Math.Max(wm, Math.Abs(wav[i]));
        wavPk = Math.Max(Math.Max(wm, wavPk * Math.Exp(-dt * 0.4)), 1e-3);

        // music (without vocals) for the spectrum
        double fMin = 35, fMax = 16000;
        for (int b = 0; b < B; b++) {
            double f0 = fMin * Math.Pow(fMax / fMin, (double)b / B), f1 = fMin * Math.Pow(fMax / fMin, (double)(b + 1) / B);
            int i0 = Bin(f0), i1 = Math.Max(i0 + 1, Bin(f1));
            double m = 0; for (int i = i0; i < i1; i++) if (magI[i] > m) m = magI[i];
            bands[b] = Ease(bands[b], Clamp01((Db(m) + Tilt(Math.Sqrt(f0 * f1)) + gainDb + gainExtra + 60) / 50), 60 * atkMul, 10 * relMul, dt);
        }

        // vocals
        double vsum = 0;
        for (int k = 0; k < V; k++) {
            double f0 = 180 * Math.Pow(4500.0 / 180, (double)k / V), f1 = 180 * Math.Pow(4500.0 / 180, (double)(k + 1) / V);
            int i0 = Bin(f0), i1 = Math.Max(i0 + 1, Bin(f1));
            double m = 0; for (int i = i0; i < i1; i++) if (magV[i] > m) m = magV[i];
            double vv = Clamp01((Db(m) + Tilt(Math.Sqrt(f0 * f1)) + gainDb + gainExtra + 52) / 42) * (0.3 + 0.7 * tonal);
            vox[k] = Ease(vox[k], vv, 35 * atkMul, 7 * relMul, dt); vsum += vv;
        }
        double voiceLvl = Clamp01(vsum / V * 1.8);

        // bass, mids, highs (absolute, with shared gain)
        double bassInst = Clamp01((Db(Rms(mag, 35, 120)) + Tilt(65) + gainDb + gainExtra + 50) / 35);
        double midInst = Clamp01((Db(Rms(magI, 400, 2500)) + gainDb + gainExtra + 60) / 40);
        double trebInst = Clamp01((Db(Rms(magI, 6000, 14000)) + Tilt(9000) + gainDb + gainExtra + 60) / 40);

        onMid.Step(midInst, 0.04, 1.5);
        bool bassHit = onBass.Step(bassInst, 0.06, 1.6);
        if (bassHit && bassInst > 0.45 && onBass.Flux > onMid.Flux * 0.8 && now - lastKick > 0.16) { lastKick = now; OnKick(); }
        if (onTreb.Step(trebInst, 0.05, 1.6) && trebInst > 0.35 && now - lastHat > 0.06) { lastHat = now; SpawnSparks((int)((5 + trebInst * 12) * fx[SPARK])); }

        sBass = Ease(sBass, bassInst, 50 * atkMul, 8 * relMul, dt);
        sVoice = Ease(sVoice, voiceLvl, 30 * atkMul, 5 * relMul, dt);
        sTreb = Ease(sTreb, trebInst, 40 * atkMul, 6 * relMul, dt);

        // notes (chroma)
        Array.Clear(chRaw, 0, 12);
        int c0 = Bin(160), c1 = Bin(2400);
        for (int i = c0; i <= c1; i++) {
            double f = i * (double)rate / N;
            int pc = (((int)Math.Round(69 + 12 * Math.Log(f / 440, 2))) % 12 + 12) % 12;
            chRaw[pc] += mag[i] * mag[i];
        }
        double cmax = 1e-12, csum = 1e-12;
        for (int n = 0; n < 12; n++) { if (chRaw[n] > cmax) cmax = chRaw[n]; csum += chRaw[n]; }
        bool loud = midInst > 0.15 || voiceLvl > 0.1;
        for (int n = 0; n < 12; n++) chroma[n] = Ease(chroma[n], loud ? chRaw[n] / cmax : 0, 25 * atkMul, 6 * relMul, dt);
        int dn = 0; for (int n = 1; n < 12; n++) if (chroma[n] > chroma[dn]) dn = n;
        noteStr = Ease(noteStr, loud ? Clamp01((cmax / (csum / 12) - 1.5) / 4) : 0, 10, 3, dt);
        noteHue = LerpAngle(noteHue, PalHue((dn * 7 % 12) / 12.0), 1 - Math.Exp(-dt * 8));
        double nd = (((dn * 7 % 12) / 12.0 - noteU) % 1 + 1.5) % 1 - 0.5;
        noteU += nd * (1 - Math.Exp(-dt * 8)); noteU -= Math.Floor(noteU);
    }

    void OnKick() {
        kick = 1; kickRate += 1;
        if (waves.Count < 8) waves.Add(0);
        if (fx[GHOST] > 0.5 && ghosts.Count < 3) ghosts.Add(0);
        SpawnTunnel(true);
    }

    void SpawnSparks(int n) {
        for (int i = 0; i < n && sparks.Count < 260; i++) {
            Spark s = new Spark();
            double a = rnd.NextDouble() * Math.PI * 2, r = (0.22 + rnd.NextDouble() * 0.12) * coverScale, sp = 0.35 + rnd.NextDouble() * 0.7;
            s.x = Math.Cos(a) * r; s.y = Math.Sin(a) * r; s.vx = Math.Cos(a) * sp; s.vy = Math.Sin(a) * sp;
            s.life = 1; s.w = 0.6 + rnd.NextDouble() * 1.2;
            s.hue = noteStr > 0.25 ? noteU + (rnd.NextDouble() - 0.5) * 0.05 : rnd.NextDouble();
            sparks.Add(s);
        }
    }

    void SpawnTunnel(bool strong) {
        if (tunnel.Count > 70) return;
        TRing t = new TRing();
        t.r = 0.13; t.sides = strong ? 6 : (rnd.Next(2) == 0 ? 4 : 6);
        t.rot = rnd.NextDouble() * Math.PI; t.spin = (rnd.NextDouble() - 0.5) * 0.8;
        t.hue = noteStr > 0.25 ? noteU : rnd.NextDouble();
        t.w = strong ? 2.6 : 0.8;
        tunnel.Add(t);
    }

    void Update() {
        for (int k = 0; k < NFX; k++) fx[k] = Ease(fx[k], Preset[intensity, k], 4, 4, dt);
        if (styleFade < 1) styleFade = Math.Min(1, styleFade + dt * fadeRate);
        idle = Ease(idle, SpotifyRunning ? 0 : 1, 1.4, 1.2, dt);
        idleHue += dt * 6;
        if (idle > 0.98 && !SpotifyRunning && (track != null || cover != null)) {
            track = null; artist = ""; title = ""; album = ""; cover = null; bgNew = null; bgOld = null; bgFade = 1;
            songLen = 0; pos = 0; playing = false; ghosts.Clear(); waves.Clear();
            lyr = new List<LyrLine>(); lyrStatus = null; lyrFade = 0; curLine = -1; prevLine = -1; layLine = -1; fetchPending = false;
            palSatT = 1; for (int k = 0; k < 3; k++) palST[k] = 1;
        }
        AutoStep();
        kick *= Math.Exp(-dt * 6.5);
        rot += dt * (0.06 + sVoice * 0.22);
        if (spinSpectrum) specRot += dt * (0.06 + sVoice * 0.22);
        else {
            double target = Math.Round(specRot / (2 * Math.PI)) * 2 * Math.PI;
            specRot = Ease(specRot, target, 3, 3, dt);
        }
        if (playing) coverRot += dt * (9 + (sBass * 40 + kick * 90) * (0.3 + 0.7 * fx[ZOOM]));
        for (int k = 0; k < 3; k++) pal[k] = LerpAngle(pal[k], palT[k], 1 - Math.Exp(-dt * 1.2));
        palSat = Ease(palSat, palSatT, 1.2, 1.2, dt);
        for (int k = 0; k < 3; k++) palS[k] = Ease(palS[k], palST[k], 1.2, 1.2, dt);
        if (bgFade < 1) bgFade = Math.Min(1, bgFade + dt * 0.9);
        coverScale = Ease(coverScale, coverScaleT, 10, 10, dt);
        if (bgRebuildAt > 0 && now >= bgRebuildAt) {
            bgRebuildAt = -1;
            if (cover != null) { try { bgNew = BuildBgImage(cover); bgOld = null; bgFade = 1; } catch (Exception ex) { CoverErr = "Background: " + ex.Message; } }
        }
        for (int i = 0; i < oa.Length; i++) oa[i] += osp[i] * dt * (1 + sBass * 2.5 + kick * 4);
        for (int i = waves.Count - 1; i >= 0; i--) { waves[i] += dt * 0.95; if (waves[i] >= 1) waves.RemoveAt(i); }
        for (int i = ghosts.Count - 1; i >= 0; i--) { ghosts[i] += dt * 1.7; if (ghosts[i] >= 1) ghosts.RemoveAt(i); }
        if (rnd.NextDouble() < sTreb * dt * 25 * fx[SPARK]) SpawnSparks(1);
        for (int i = sparks.Count - 1; i >= 0; i--) {
            Spark s = sparks[i];
            s.x += s.vx * dt; s.y += s.vy * dt; double f = Math.Exp(-dt * 1.2); s.vx *= f; s.vy *= f;
            s.life -= dt * 1.25;
            if (s.life <= 0) sparks.RemoveAt(i);
        }
        tunnelAcc += dt * (1.6 + sBass * 4 + sVoice * 1.5);
        while (tunnelAcc >= 1) { tunnelAcc -= 1; SpawnTunnel(false); }
        double grow = Math.Exp(dt * (0.5 + sBass * 1.4 + kick * 1.8));
        for (int i = tunnel.Count - 1; i >= 0; i--) {
            TRing t = tunnel[i]; t.r *= grow; t.rot += t.spin * dt * (1 + sVoice);
            if (t.r > aspectMax * 0.8) tunnel.RemoveAt(i);
        }
    }

    // ---------- Drawing ----------
    protected override void OnRender(DrawingContext dc) {
        double W = ActualWidth, H = ActualHeight;
        if (W < 2 || H < 2) return;
        double S = Math.Min(W, H);
        aspectMax = Math.Sqrt(W * W + H * H) / S;
        DrawBackground(dc, W, H, S);
        if (idle > 0.001) { dc.PushOpacity(idle); DrawIdle(dc, W, H, S); dc.Pop(); }
        if (idle > 0.999) { DrawHint(dc, W, H, S); return; }
        dc.PushOpacity(1 - idle);
        if (styleFade < 1 && prevStyle != style) {
            double e = styleFade * styleFade * (3 - 2 * styleFade);
            double so = 1 + e * 0.08, sn = 0.93 + 0.07 * e;
            dc.PushTransform(new ScaleTransform(so, so, W / 2, H / 2)); dc.PushOpacity(1 - e); DrawStyle(dc, prevStyle, W, H, S); dc.Pop(); dc.Pop();
            dc.PushTransform(new ScaleTransform(sn, sn, W / 2, H / 2)); dc.PushOpacity(e); DrawStyle(dc, style, W, H, S); dc.Pop(); dc.Pop();
        } else DrawStyle(dc, style, W, H, S);

        DrawTopInfo(dc, W, H, S);
        dc.Pop();
        DrawHint(dc, W, H, S);
    }

    void DrawHint(DrawingContext dc, double W, double H, double S) {
        double fh = now - fsHintAt;
        if (fullscreen && fh < 3) {
            double a = Clamp01(Math.Min(fh / 0.25, (3 - fh) / 0.5));
            FormattedText ft = new FormattedText("Press F11 or Esc to exit fullscreen", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfReg, Math.Max(13, S * 0.02), Br(Color.FromArgb((byte)(230 * a), 255, 255, 255)));
            double pw = ft.Width + 36, phh = ft.Height + 18, px = (W - pw) / 2, py = H * 0.06;
            dc.DrawRoundedRectangle(Br(Color.FromArgb((byte)(170 * a), 20, 18, 30)), null, new Rect(px, py, pw, phh), phh / 2, phh / 2);
            dc.DrawText(ft, new Point(px + 18, py + 9));
        }
        if (err != null) DrawLabel(dc, "Error: " + err, tfReg, S * 0.02, Br(Colors.White), 16, 16, W * 0.9, false);
        if (now - lyrOffsetShown < 2) DrawLabel(dc, "Lyrics-Sync " + lyrOffset.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + " s", tfReg, S * 0.02, Br(Color.FromArgb(200, 255, 255, 255)), 0, H * 0.06, W, true);
        string hint = CapStatus != null && SpotifyRunning ? CapStatus : CoverErr != null ? CoverErr : (ExtErr != null ? "Media session: " + ExtErr : (showLyrics && lyrStatus != null && now - trackStart < 8 ? lyrStatus : null));
        if (hint != null) DrawLabel(dc, hint, tfReg, S * 0.016, Br(Color.FromArgb(110, 255, 255, 255)), 16, H - 16 - S * 0.025, W * 0.8, false);
    }

    void DrawIdle(DrawingContext dc, double W, double H, double S) {
        double t = now, cx = W / 2, cy = H / 2, h = idleHue;
        for (int i = 0; i < 4; i++) {
            double bx = W * (0.5 + 0.36 * Math.Sin(t * 0.05 + i * 1.6)), by = H * (0.5 + 0.3 * Math.Cos(t * 0.04 + i * 2.3));
            double br = S * (0.5 + 0.08 * Math.Sin(t * 0.3 + i));
            dc.DrawEllipse(Glow(Hsv(h + i * 70, 0.7, 1, 0.13)), null, new Point(bx, by), br, br);
        }
        dc.PushTransform(new TranslateTransform(cx, cy));
        int cnt = oa.Length;
        for (int i = 0; i < cnt; i++) {
            double r = orad[i] * S * 0.12 * (1 + 0.06 * Math.Sin(t * 0.4 + i));
            double zz = oz[i] * S / 1000 * (0.8 + 0.4 * Math.Sin(t * 1.3 + i * 0.7));
            dc.DrawEllipse(Br(Hsv(h + i * 3, 0.35, 1, 0.18 + 0.15 * Math.Sin(t * 0.9 + i))), null, P(oa[i] + t * osp[i] * 0.4, r), zz, zz);
        }
        for (int k = 0; k < 3; k++) {
            Point[] pts = new Point[72];
            for (int j = 0; j < pts.Length; j++) {
                double a = j * Math.PI * 2 / pts.Length;
                double r = S * (0.16 + k * 0.055) * (1 + 0.07 * Math.Sin(3 * a + t * (0.35 + k * 0.1) + k) + 0.04 * Math.Sin(5 * a - t * (0.5 - k * 0.08)));
                pts[j] = P(a + t * 0.03 * (k % 2 == 0 ? 1 : -1), r);
            }
            Geometry g = Smooth(pts, true);
            dc.DrawGeometry(Br(Hsv(h + k * 50, 0.6, 1, 0.035)), new Pen(Br(Hsv(h + k * 50, 0.45, 1, 0.28 - k * 0.06)), Math.Max(1, S * 0.0018)), g);
        }
        double br2 = S * 0.07 * (1 + 0.08 * Math.Sin(t * 0.8));
        dc.DrawEllipse(Glow(Hsv(h + 30, 0.5, 1, 0.35)), null, new Point(0, 0), br2 * 2, br2 * 2);
        dc.Pop();
        DrawLabel(dc, "Waiting for Spotify", tfReg, S * 0.018, Br(Color.FromArgb((byte)(40 + 25 * Math.Sin(t * 0.8)), 255, 255, 255)), 0, H - S * 0.07, W, true);
    }

    void DrawStyle(DrawingContext dc, int st, double W, double H, double S) {
        if (st == 1) DrawHorizon(dc, W, H, S);
        else if (st == 2) DrawWaves(dc, W, H, S);
        else if (st == 3) DrawTunnel(dc, W, H, S);
        else DrawRing(dc, W, H, S);
    }

    void DrawBackground(DrawingContext dc, double W, double H, double S) {
        double t = now, cx = W / 2, cy = H * 0.44;
        Rect full = new Rect(0, 0, W, H);
        dc.DrawRectangle(Brushes.Black, null, full);
        double bsz = Math.Max(W, H) * (1.1 + (sBass * 0.05 + kick * 0.04) * fx[ZOOM]);
        Rect bgr = new Rect((W - bsz) / 2, (H - bsz) / 2, bsz, bsz);
        dc.PushOpacity(1 - idle);
        if (bgOld != null && bgFade < 1) dc.DrawImage(bgOld, bgr);
        if (bgNew != null) { dc.PushOpacity(bgOld != null ? bgFade : 1); dc.DrawImage(bgNew, bgr); dc.Pop(); }
        dc.Pop();
        double baseDim = bgBrightV >= 50 ? 165 * (1 - (bgBrightV - 50) / 50.0) : 165 + (50 - bgBrightV) / 50.0 * 90;
        double dimA = Math.Max(0, Math.Min(255, baseDim - sBass * 45 * fx[GLOW] * (baseDim / 165.0) + fx[DIM] * 70 * (baseDim / 165.0)));
        dc.DrawRectangle(Br(Color.FromArgb((byte)dimA, 0, 0, 0)), null, full);

        if (fx[GLOW] > 0.01) for (int i = 0; i < 3; i++) {
            double bx = W * (0.5 + 0.38 * Math.Sin(t * 0.11 + i * 2.1)), by = H * (0.45 + 0.3 * Math.Cos(t * 0.08 + i * 1.7));
            double br = S * (0.45 + 0.18 * sBass + 0.12 * kick);
            dc.DrawEllipse(Glow(Col(i, Sat(0.85), 1, (0.14 + sBass * 0.22 + kick * 0.14) * fx[GLOW])), null, new Point(bx, by), br, br);
        }

        if (fx[RAYS] > 0.01) {
            double rl = Math.Max(W, H);
            for (int i = 0; i < 10; i++) {
                double a = rot * 0.6 + i * Math.PI / 5, wd = (1.2 + sVoice * 3.5) * Math.PI / 180;
                StreamGeometry g = new StreamGeometry();
                using (StreamGeometryContext c = g.Open()) {
                    c.BeginFigure(new Point(cx, cy), true, true);
                    c.LineTo(new Point(cx + Math.Cos(a - wd) * rl, cy + Math.Sin(a - wd) * rl), false, false);
                    c.LineTo(new Point(cx + Math.Cos(a + wd) * rl, cy + Math.Sin(a + wd) * rl), false, false);
                }
                RadialGradientBrush rb = new RadialGradientBrush();
                rb.MappingMode = BrushMappingMode.Absolute; rb.Center = new Point(cx, cy); rb.GradientOrigin = rb.Center; rb.RadiusX = rl * 0.75; rb.RadiusY = rl * 0.75;
                double ra_ = (0.03 + sVoice * 0.28 + kick * 0.06) * fx[RAYS]; Color rc = i % 2 == 0 ? Col(1, Sat(0.7), 1, ra_) : AccentCol(Sat(0.7), 1, ra_);
                rb.GradientStops.Add(new GradientStop(rc, 0.12)); rb.GradientStops.Add(new GradientStop(Clear(rc), 1));
                dc.DrawGeometry(rb, null, g);
            }
        }
        double fr = S * (0.42 + kick * 0.3 * fx[FLASH]);
        dc.DrawEllipse(Glow(Col(0, Sat(0.6), 1, 0.08 * fx[GLOW] + kick * 0.45 * fx[FLASH])), null, new Point(cx, cy), fr, fr);
    }

    void PushScene(DrawingContext dc, double x, double y, double S) {
        double z = 1 + (kick * 0.045 + sBass * 0.02) * fx[ZOOM];
        double shx = (rnd.NextDouble() - 0.5) * kick * S * 0.009 * fx[SHAKE], shy = (rnd.NextDouble() - 0.5) * kick * S * 0.009 * fx[SHAKE];
        TransformGroup tgp = new TransformGroup();
        tgp.Children.Add(new ScaleTransform(z, z)); tgp.Children.Add(new TranslateTransform(x + shx, y + shy));
        dc.PushTransform(tgp);
    }

    // --- shared building blocks ---
    void DrawCoverCircle(DrawingContext dc, double Rc, double S) {
        Point O = new Point(0, 0);
        dc.DrawEllipse(Glow(AccentCol(Sat(0.8), 1, (0.3 + kick * 0.4 + sVoice * 0.2) * (0.35 + 0.65 * fx[GLOW]))), null, O, Rc * 1.75, Rc * 1.75);
        if (cover != null) foreach (double gh in ghosts) {
            double rg = Rc * (1 + gh * 1.1);
            dc.PushOpacity((1 - gh) * (1 - gh) * 0.5 * fx[GHOST]);
            dc.PushClip(new EllipseGeometry(O, rg, rg));
            dc.PushTransform(new RotateTransform(coverRot));
            dc.DrawImage(cover, new Rect(-rg, -rg, 2 * rg, 2 * rg));
            dc.Pop(); dc.Pop(); dc.Pop();
        }
        dc.DrawEllipse(Br(Color.FromArgb(150, 0, 0, 0)), null, new Point(0, S * 0.008), Rc * 1.04, Rc * 1.04);
        Rect cr = new Rect(-Rc, -Rc, 2 * Rc, 2 * Rc);
        dc.PushClip(new EllipseGeometry(O, Rc, Rc));
        if (cover != null) { dc.PushTransform(new RotateTransform(coverRot)); dc.DrawImage(cover, cr); dc.Pop(); }
        else dc.DrawRectangle(new LinearGradientBrush(Col(0, Sat(0.8), 0.7, 1), Col(2, Sat(0.8), 0.35, 1), 45), null, cr);
        for (int k = 1; k <= 3; k++) dc.DrawEllipse(null, new Pen(Br(Color.FromArgb(26, 255, 255, 255)), 1), O, Rc * (0.35 + k * 0.18), Rc * (0.35 + k * 0.18));
        LinearGradientBrush sheen = new LinearGradientBrush(); sheen.StartPoint = new Point(0, 0); sheen.EndPoint = new Point(1, 1);
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.25));
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(40, 255, 255, 255), 0.45));
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.6));
        dc.DrawRectangle(sheen, null, cr);
        if (kick * fx[FLASH] > 0.02) dc.DrawRectangle(Br(Color.FromArgb((byte)(kick * 55 * fx[FLASH]), 255, 255, 255)), null, cr);
        dc.Pop();
        double hr = Rc * 0.075;
        dc.DrawEllipse(Br(Color.FromArgb(230, 12, 12, 16)), new Pen(Br(Color.FromArgb(110, 255, 255, 255)), 1), O, hr, hr);
        dc.DrawEllipse(null, new Pen(Br(Color.FromArgb(80, 255, 255, 255)), 1.2), O, Rc, Rc);
    }

    void DrawProgressRing(DrawingContext dc, double r, double S) {
        dc.DrawEllipse(null, new Pen(Br(Color.FromArgb(40, 255, 255, 255)), S * 0.004), new Point(0, 0), r, r);
        if (songLen > 0) {
            double fr = Clamp01(pos / songLen);
            if (fr > 0.002) dc.DrawGeometry(null, RoundPen(Color.FromArgb(235, 255, 255, 255), S * 0.004), Arc(r, -90, fr * 360));
        }
    }

    void DrawNotesRing(DrawingContext dc, double r, double S) {
        if (fx[NOTES] < 0.01) return;
        for (int n = 0; n < 12; n++) {
            int f5 = n * 7 % 12; double cc = chroma[n] * chroma[n];
            double a0 = -90 + f5 * 30 + 3 + specRot * 180 / Math.PI;
            dc.DrawGeometry(null, RoundPen(ColAt(f5 / 12.0, Sat(0.85), 1, (0.12 + cc * 0.88) * fx[NOTES]), S * (0.003 + cc * 0.014)), Arc(r, a0, 24));
        }
    }

    void DrawAura(DrawingContext dc, double baseR, double S) {
        Point[] aura = new Point[V * 2];
        double amp = S * 0.13 * (0.4 + 0.6 * fx[AURA]);
        for (int j = 0; j < V * 2; j++) {
            int idx = j < V ? j : 2 * V - 1 - j;
            double a = -Math.PI / 2 + (j + 0.5) / (V * 2) * Math.PI * 2 - specRot;
            aura[j] = P(a, baseR + S * 0.012 * sVoice + vox[idx] * sVoice * amp);
        }
        Geometry ag = Smooth(aura, true);
        dc.DrawGeometry(Br(Col(1, Sat(0.75), 1, (0.14 + sVoice * 0.3) * fx[AURA])),
            new Pen(Br(Col(1, Sat(0.35), 1, (0.3 + sVoice * 0.55) * fx[AURA])), Math.Max(1, S * 0.0025)), ag);
    }

    void DrawSparks(DrawingContext dc, double S) {
        foreach (Spark s in sparks) {
            Point a = new Point(s.x * S, s.y * S), b = new Point((s.x - s.vx * 0.06) * S, (s.y - s.vy * 0.06) * S);
            dc.DrawLine(RoundPen(ColAt(s.hue, Sat(0.55), 1, s.life), S * 0.0035 * s.w), a, b);
        }
    }

    void DrawOrbit(DrawingContext dc, double R, double S) {
        int cnt = (int)(oa.Length * fx[ORBIT]);
        for (int i = 0; i < cnt; i++) {
            double r = orad[i] * R * (1 + 0.05 * Math.Sin(now * 0.7 + i)) * (1 + (sBass * 0.08 + kick * 0.35) * fx[ZOOM]);
            double zz = oz[i] * (1 + sTreb * 1.4) * S / 900;
            dc.DrawEllipse(Br(Col(i, Sat(0.45), 1, 0.3 + oz[i] * 0.2 + sTreb * 0.3)), null, P(oa[i], r), zz, zz);
        }
    }

    void DrawCircleWaves(DrawingContext dc, double r0, double S) {
        foreach (double w in waves) {
            double r = r0 + w * S * 0.7;
            dc.DrawEllipse(null, new Pen(Br(ColAt(w / 3.0, Sat(0.7), 1, (1 - w) * (1 - w) * 0.75 * fx[WAVE])), S * 0.012 * (1 - w) * fx[WAVE] + 1), new Point(0, 0), r, r);
        }
    }

    double BandHue(double k) { return k < 0.5 ? LerpAngle(Hue(0), Hue(1), k * 2) : LerpAngle(Hue(1), Hue(2), (k - 0.5) * 2); }

    void DrawTitleBlock(DrawingContext dc, double W, double y, double S, double scale) {
        if (lyrFade > 0.01) DrawLyricsBlock(dc, W, y + S * 0.035 * scale, S, scale * 1.1);
        if (lyrFade > 0.99) return;
        dc.PushOpacity(1 - lyrFade);
        DrawTitleOnly(dc, W, y, S, scale);
        dc.Pop();
    }

    void DrawTitleOnly(DrawingContext dc, double W, double y, double S, double scale) {
        if (track == null) {
            DrawLabel(dc, "Waiting for Spotify...", tfReg, S * 0.03 * scale, Br(Color.FromArgb(160, 255, 255, 255)), W * 0.05, y, W * 0.9, true);
            return;
        }
        LinearGradientBrush tb = new LinearGradientBrush(Col(0, 0.4 * fx[COLOR] * palSat, 1, 1), Col(2, 0.4 * fx[COLOR] * palSat, 1, 1), 0);
        DrawLabel(dc, title, tfBold, S * 0.05 * scale, tb, W * 0.05, y, W * 0.9, true);
        DrawLabel(dc, artist, tfReg, S * 0.03 * scale, Br(Color.FromArgb(225, 255, 255, 255)), W * 0.05, y + S * 0.068 * scale, W * 0.9, true);
    }

    // --- Style 1: Ring ---
    void DrawRing(DrawingContext dc, double W, double H, double S) {
        double cx = W / 2, cy = H * 0.42, R = S * 0.145 * coverScale;
        PushScene(dc, cx, cy, S);
        double Rc = R * (1 + (sBass * 0.03 + kick * 0.05) * fx[ZOOM]), Rin = R * 1.27, amp = S * 0.15;
        DrawCircleWaves(dc, Rin, S);
        DrawOrbit(dc, R, S);
        DrawAura(dc, R * 1.1, S);

        int M = B * 2; double bw = 2 * Math.PI * Rin / M * 0.6;
        Point[] tips = new Point[M];
        for (int j = 0; j < M; j++) {
            int idx = j < B ? j : 2 * B - 1 - j;
            double a = -Math.PI / 2 + (j + 0.5) / M * Math.PI * 2 + specRot;
            double v = bands[idx], r1 = Rin + 1 + v * amp;
            dc.DrawLine(RoundPen(ColLin((double)idx / (B - 1), Sat(0.85 - v * 0.35), 1, 0.5 + v * 0.5), bw), P(a, Rin), P(a, r1));
            tips[j] = P(a, r1 + S * 0.008);
        }
        Geometry tg = Smooth(tips, false);
        if (fx[GLOW] > 0.01) dc.DrawGeometry(null, new Pen(Br(Col(2, Sat(0.6), 1, (0.1 + sBass * 0.18 + kick * 0.12) * fx[GLOW])), S * 0.022), tg);
        dc.DrawGeometry(null, new Pen(Br(Color.FromArgb(190, 255, 255, 255)), Math.Max(1.2, S * 0.0018)), tg);

        DrawSparks(dc, S);
        DrawNotesRing(dc, R * 1.19, S);
        DrawCoverCircle(dc, Rc, S);
        DrawProgressRing(dc, R * 1.11, S);
        dc.Pop();
        DrawTitleBlock(dc, W, cy + S * 0.145 * 1.27 + amp + S * 0.06, S, textScale * TextFit());
    }

    // --- Style 2: Horizon ---
    void DrawHorizon(DrawingContext dc, double W, double H, double S) {
        double cx = W / 2, yb = H * 0.76;
        PushScene(dc, cx, yb, S);
        double hw = W / 2;

        Point[] vtop = new Point[V * 2], vbot = new Point[V * 2];
        for (int j = 0; j < V * 2; j++) {
            int idx = j < V ? V - 1 - j : j - V;
            double x = -hw + (j + 0.5) / (V * 2) * W;
            vtop[j] = new Point(x, -(H * 0.02 + vox[idx] * sVoice * H * 0.34 * (0.4 + 0.6 * fx[AURA])));
            vbot[j] = new Point(x, 0);
        }
        dc.DrawGeometry(Br(Col(1, Sat(0.75), 1, (0.1 + sVoice * 0.25) * fx[AURA])), null, Band(vtop, vbot));
        dc.DrawGeometry(null, new Pen(Br(Col(1, Sat(0.35), 1, (0.25 + sVoice * 0.5) * fx[AURA])), Math.Max(1, S * 0.0022)), SmoothOpen(vtop));

        foreach (double w in waves) {
            double x = w * hw; byte a = (byte)((1 - w) * (1 - w) * 140 * fx[WAVE]);
            Pen p = new Pen(Br(Col(0, Sat(0.6), 1, a / 255.0)), S * 0.006 * (1 - w) + 1);
            dc.DrawLine(p, new Point(-x, -H * 0.45), new Point(-x, H * 0.12));
            dc.DrawLine(p, new Point(x, -H * 0.45), new Point(x, H * 0.12));
        }

        int M = B * 2; double bw = W / M;
        Point[] tips = new Point[M];
        for (int j = 0; j < M; j++) {
            int idx = j < B ? j : 2 * B - 1 - j;
            double x = -hw + (j + 0.5) * bw, v = bands[idx], h = 2 + v * H * 0.36;
            Color c = ColLin((double)idx / (B - 1), Sat(0.85 - v * 0.35), 1, 0.55 + v * 0.45);
            dc.DrawLine(RoundPen(c, bw * 0.6), new Point(x, 0), new Point(x, -h));
            dc.DrawLine(RoundPen(Color.FromArgb((byte)(c.A * 0.22), c.R, c.G, c.B), bw * 0.6), new Point(x, S * 0.008), new Point(x, h * 0.32));
            tips[j] = new Point(x, -h - S * 0.008);
        }
        Geometry tg = SmoothOpen(tips);
        if (fx[GLOW] > 0.01) dc.DrawGeometry(null, new Pen(Br(Col(2, Sat(0.6), 1, (0.1 + sBass * 0.18 + kick * 0.12) * fx[GLOW])), S * 0.02), tg);
        dc.DrawGeometry(null, new Pen(Br(Color.FromArgb(170, 255, 255, 255)), Math.Max(1.2, S * 0.0016)), tg);
        LinearGradientBrush base_ = new LinearGradientBrush(); base_.StartPoint = new Point(0, 0); base_.EndPoint = new Point(1, 0);
        Color bc = Col(0, Sat(0.6), 1, 0.5 + kick * 0.5 * fx[FLASH]);
        base_.GradientStops.Add(new GradientStop(Clear(bc), 0)); base_.GradientStops.Add(new GradientStop(bc, 0.5)); base_.GradientStops.Add(new GradientStop(Clear(bc), 1));
        dc.DrawRectangle(base_, null, new Rect(-hw, -1, W, 2 + kick * 2 * fx[FLASH]));
        dc.Pop();

        if (fx[NOTES] > 0.01) for (int n = 0; n < 12; n++) {
            int f5 = n * 7 % 12; double cc = chroma[n] * chroma[n];
            double x = cx + (f5 - 5.5) * S * 0.045, y = H * 0.94, r = S * (0.004 + cc * 0.011);
            dc.DrawEllipse(Br(ColAt(f5 / 12.0, Sat(0.85), 1, (0.2 + cc * 0.8) * fx[NOTES])), null, new Point(x, y), r, r);
        }

        double hs = Math.Min(coverScale, 1.3), cyc = H * 0.3, cs = S * 0.3 * hs * (1 + (sBass * 0.03 + kick * 0.05) * fx[ZOOM]);
        PushScene(dc, cx, cyc, S);
        DrawOrbit(dc, cs * 0.5, S);
        DrawSparks(dc, S);
        dc.DrawEllipse(Glow(AccentCol(Sat(0.8), 1, (0.3 + kick * 0.4 + sVoice * 0.2) * (0.35 + 0.65 * fx[GLOW]))), null, new Point(0, 0), cs * 0.95, cs * 0.95);
        double rad = cs * 0.06;
        if (cover != null) foreach (double gh in ghosts) {
            double g2 = cs * (1 + gh * 0.8);
            dc.PushOpacity((1 - gh) * (1 - gh) * 0.45 * fx[GHOST]);
            dc.PushClip(new RectangleGeometry(new Rect(-g2 / 2, -g2 / 2, g2, g2), rad, rad));
            dc.DrawImage(cover, new Rect(-g2 / 2, -g2 / 2, g2, g2));
            dc.Pop(); dc.Pop();
        }
        Rect cr = new Rect(-cs / 2, -cs / 2, cs, cs);
        dc.DrawRoundedRectangle(Br(Color.FromArgb(150, 0, 0, 0)), null, new Rect(cr.X + S * 0.004, cr.Y + S * 0.012, cs, cs), rad, rad);
        dc.PushClip(new RectangleGeometry(cr, rad, rad));
        if (cover != null) dc.DrawImage(cover, cr);
        else dc.DrawRectangle(new LinearGradientBrush(Col(0, Sat(0.8), 0.7, 1), Col(2, Sat(0.8), 0.35, 1), 45), null, cr);
        if (kick * fx[FLASH] > 0.02) dc.DrawRectangle(Br(Color.FromArgb((byte)(kick * 50 * fx[FLASH]), 255, 255, 255)), null, cr);
        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen(Br(Color.FromArgb(70, 255, 255, 255)), 1), cr, rad, rad);
        double py = cs / 2 + S * 0.022;
        dc.DrawLine(RoundPen(Color.FromArgb(45, 255, 255, 255), S * 0.004), new Point(-cs / 2, py), new Point(cs / 2, py));
        if (songLen > 0 && pos > 0) dc.DrawLine(RoundPen(Color.FromArgb(235, 255, 255, 255), S * 0.004), new Point(-cs / 2, py), new Point(-cs / 2 + cs * Clamp01(pos / songLen), py));
        dc.Pop();
        DrawTitleBlock(dc, W, Math.Max(cyc + S * 0.15 + S * 0.045, cyc + cs / 2 + S * 0.03), S, 0.8 * textScale * TextFit());
    }

    // --- Style 3: Waves ---
    void DrawRibbon(DrawingContext dc, double W, double H, double level, double pu, double freq, double speed, double phase, double ampFrac, double[] detail, int d0, int dn) {
        int n = 90; double hw = W / 2;
        Point[] top = new Point[n], bot = new Point[n], mid = new Point[n];
        double A = H * ampFrac * (0.25 + level);
        for (int i = 0; i < n; i++) {
            double u = (double)i / (n - 1), env = Math.Pow(Math.Sin(Math.PI * u), 0.7);
            double du = Math.Abs(u - 0.5) * 2;
            double det = detail != null ? detail[d0 + Math.Min(dn - 1, (int)(du * dn))] : 1;
            double th = now * speed + u * freq * Math.PI * 2 + phase;
            double c = Math.Sin(th) * A * env * (0.35 + 0.65 * level);
            double half = (H * 0.003 + det * level * H * ampFrac * 0.45) * env;
            double x = -hw + u * W;
            mid[i] = new Point(x, c); top[i] = new Point(x, c - half); bot[i] = new Point(x, c + half);
        }
        dc.DrawGeometry(Br(ColAt(pu, Sat(0.8), 1, (0.12 + level * 0.3) * (0.5 + 0.5 * fx[GLOW]))), null, Band(top, bot));
        dc.DrawGeometry(null, new Pen(Br(ColAt(pu, Sat(0.4), 1, 0.35 + level * 0.5)), Math.Max(1, H * 0.002)), SmoothOpen(mid));
    }

    void DrawWaves(DrawingContext dc, double W, double H, double S) {
        double cx = W / 2, cy = H * 0.44, R = S * 0.1 * coverScale;
        PushScene(dc, cx, cy, S);
        DrawRibbon(dc, W, H, sBass, 0.0, 1.1, 1.2, 0, 0.2, bands, 0, 12);
        DrawRibbon(dc, W, H, sVoice * fx[AURA] + 0.05, 1 / 3.0, 2.3, -1.7, 1.3, 0.13, vox, 0, V);
        DrawRibbon(dc, W, H, sTreb, 2 / 3.0, 5.0, 2.9, 2.1, 0.07, bands, 36, 28);
        Point[] osc = new Point[200]; double hw = W / 2;
        for (int i = 0; i < osc.Length; i++) {
            double u = (double)i / (osc.Length - 1), env = Math.Pow(Math.Sin(Math.PI * u), 0.5);
            osc[i] = new Point(-hw + u * W, wav[(int)(u * (WAV - 1))] / wavPk * H * 0.12 * env);
        }
        dc.DrawGeometry(null, new Pen(Br(Color.FromArgb(140, 255, 255, 255)), Math.Max(1, S * 0.0016)), SmoothOpen(osc));
        DrawCircleWaves(dc, R * 1.3, S);
        DrawSparks(dc, S);
        DrawNotesRing(dc, R * 1.28, S);
        DrawCoverCircle(dc, R * (1 + (sBass * 0.04 + kick * 0.06) * fx[ZOOM]), S);
        DrawProgressRing(dc, R * 1.14, S);
        dc.Pop();
        DrawTitleBlock(dc, W, H * 0.79, S, 0.9 * textScale * TextFit());
    }

    // --- Style 4: Tunnel ---
    void DrawTunnel(DrawingContext dc, double W, double H, double S) {
        double cx = W / 2, cy = H * 0.44, R = S * 0.11 * coverScale;
        PushScene(dc, cx, cy, S);
        foreach (TRing t in tunnel) {
            double r = t.r * S;
            double a = Clamp01((t.r - 0.13) / 0.12) * Clamp01((aspectMax * 0.8 - t.r) / (aspectMax * 0.3));
            Pen p = new Pen(Br(ColAt(t.hue, Sat(0.8), 1, a * (0.25 + 0.6 * fx[GLOW] * 0.5 + 0.3))), (0.6 + t.w * S * 0.0035) * Math.Sqrt(t.r / 0.25));
            p.LineJoin = PenLineJoin.Round;
            dc.DrawGeometry(null, p, Polygon(r, t.sides, t.rot + rot));
        }
        DrawCircleWaves(dc, R * 1.4, S);
        DrawAura(dc, R * 1.15, S);
        int M = B * 2;
        for (int j = 0; j < M; j++) {
            int idx = j < B ? j : 2 * B - 1 - j;
            double a = -Math.PI / 2 + (j + 0.5) / M * Math.PI * 2 - specRot, v = bands[idx];
            double rr = R * 1.42 + v * S * 0.09, z = S * (0.002 + v * 0.005);
            dc.DrawEllipse(Br(ColLin((double)idx / (B - 1), Sat(0.8), 1, 0.4 + v * 0.6)), null, P(a, rr), z, z);
        }
        DrawSparks(dc, S);
        DrawNotesRing(dc, R * 1.28, S);
        DrawCoverCircle(dc, R * (1 + (sBass * 0.04 + kick * 0.06) * fx[ZOOM]), S);
        DrawProgressRing(dc, R * 1.15, S);
        dc.Pop();
        DrawTitleBlock(dc, W, H * 0.8, S, 0.9 * textScale * TextFit());
    }

    // ================= Lyrics =================
    class LyrLine { public double t; public string text; public string[] words; public double[] wt; }
    class WordLay { public Geometry geo; public double w; }
    List<LyrLine> lyr = new List<LyrLine>();
    string lyrStatus = null; bool showLyrics = true;
    double lyrOffset = 0, lyrOffsetShown = -10, trackStart, lyrFade;
    bool fetchPending;
    static object lyrLk = new object();
    List<LyrLine> lyrIncoming; string lyrIncomingKey, lyrIncomingStatus; bool lyrIncomingNew;
    int curLine = -1, prevLine = -1; double lineT0 = -10;
    List<WordLay> lay; int layLine = -1; double layH = 133, spaceW = 28;
    double energy, kickRate;
    List<Border> lyrChips = new List<Border>();
    static string eAlbum = "";
    public static void SetAlbum(string a) { lock (extLk) { eAlbum = a ?? ""; } }

    static string E(string s) { return Uri.EscapeDataString(s ?? ""); }
    static string Md5(string s) {
        using (MD5 md = MD5.Create()) {
            byte[] h = md.ComputeHash(Encoding.UTF8.GetBytes(s));
            StringBuilder sb = new StringBuilder(); foreach (byte b in h) sb.Append(b.ToString("x2")); return sb.ToString();
        }
    }
    static string Http(string url) {
        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "SpotifyVisualizer/1.0 (personal project)"; req.Timeout = 9000; req.ReadWriteTimeout = 9000;
        try {
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return rd.ReadToEnd();
        } catch (WebException we) {
            HttpWebResponse r = we.Response as HttpWebResponse;
            if (r != null && r.StatusCode == HttpStatusCode.NotFound) return null;
            throw;
        }
    }
    static string CleanTitle(string t) {
        t = Regex.Replace(t, @"\s*[\(\[][^\)\]]*[\)\]]", "");
        t = Regex.Replace(t, @"\s+-\s+.*$", "");
        return t.Trim();
    }
    static string SyncedOf(JavaScriptSerializer js, string json) {
        if (json == null) return null;
        Dictionary<string, object> d = js.DeserializeObject(json) as Dictionary<string, object>;
        if (d == null || !d.ContainsKey("syncedLyrics")) return null;
        string s = d["syncedLyrics"] as string;
        return string.IsNullOrEmpty(s) ? null : s;
    }
    static string QueryLrclib(string ar, string ti, string al, double dur) {
        JavaScriptSerializer js = new JavaScriptSerializer(); js.MaxJsonLength = int.MaxValue;
        string first = ar.Split(new string[] { ", ", " & ", " feat. ", " x " }, StringSplitOptions.None)[0];
        if (dur > 0 && !string.IsNullOrEmpty(al)) {
            string s = SyncedOf(js, Http("https://lrclib.net/api/get?track_name=" + E(ti) + "&artist_name=" + E(ar) + "&album_name=" + E(al) + "&duration=" + (int)Math.Round(dur)));
            if (s != null) return s;
        }
        string[] queries = {
            "track_name=" + E(ti) + "&artist_name=" + E(ar),
            "track_name=" + E(CleanTitle(ti)) + "&artist_name=" + E(first),
            "q=" + E(first + " " + CleanTitle(ti)) };
        foreach (string q in queries) {
            string j = Http("https://lrclib.net/api/search?" + q);
            if (j == null) continue;
            object[] arr = js.DeserializeObject(j) as object[];
            if (arr == null) continue;
            string best = null; double bd = 1e9;
            foreach (object o in arr) {
                Dictionary<string, object> d = o as Dictionary<string, object>;
                if (d == null || !d.ContainsKey("syncedLyrics")) continue;
                string sl = d["syncedLyrics"] as string;
                if (string.IsNullOrEmpty(sl)) continue;
                double dd = 0;
                if (dur > 0 && d.ContainsKey("duration") && d["duration"] != null) dd = Math.Abs(Convert.ToDouble(d["duration"], CultureInfo.InvariantCulture) - dur);
                if (dd < bd) { bd = dd; best = sl; }
            }
            if (best != null && (dur <= 0 || bd < 8)) return best;
        }
        return null;
    }
    static List<LyrLine> ParseLrc(string lrc) {
        List<LyrLine> list = new List<LyrLine>();
        Regex tag = new Regex(@"\[(\d+):(\d+(?:\.\d+)?)\]"), wtag = new Regex(@"<(\d+):(\d+(?:\.\d+)?)>");
        foreach (string raw in lrc.Split('\n')) {
            string line = raw.Trim();
            int end = 0; List<double> times = new List<double>();
            foreach (Match m in tag.Matches(line)) {
                if (m.Index != end) break;
                times.Add(int.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                end = m.Index + m.Length;
            }
            if (times.Count == 0) continue;
            string text = line.Substring(end).Trim();
            List<string> words = new List<string>(); List<double> wt = null;
            MatchCollection wm = wtag.Matches(text);
            if (wm.Count > 0) {
                wt = new List<double>();
                for (int i = 0; i < wm.Count; i++) {
                    double t = int.Parse(wm[i].Groups[1].Value) * 60 + double.Parse(wm[i].Groups[2].Value, CultureInfo.InvariantCulture);
                    int s0 = wm[i].Index + wm[i].Length, s1 = i + 1 < wm.Count ? wm[i + 1].Index : text.Length;
                    foreach (string w in text.Substring(s0, s1 - s0).Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) { words.Add(w); wt.Add(t - times[0]); }
                }
                text = wtag.Replace(text, "").Trim();
            } else words.AddRange(text.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            foreach (double t0 in times) {
                LyrLine l = new LyrLine(); l.t = t0; l.text = text; l.words = words.ToArray(); l.wt = wt != null ? wt.ToArray() : null;
                list.Add(l);
            }
        }
        list.Sort((a, b) => a.t.CompareTo(b.t));
        return list;
    }

    void FetchLyrics(string key, string ar, string ti, string al, double dur) {
        List<LyrLine> res = null; string status = null;
        try {
            string dir = Path.Combine(Path.GetDirectoryName(settingsFile), "lyrics");
            string cf = Path.Combine(dir, Md5(key + "|" + (int)Math.Round(dur)) + ".lrc");
            string lrc = null;
            if (File.Exists(cf)) {
                lrc = File.ReadAllText(cf, Encoding.UTF8);
                if (lrc == "#NONE" && (DateTime.Now - File.GetLastWriteTime(cf)).TotalDays > 3) lrc = null;
            }
            if (lrc == null) {
                lrc = QueryLrclib(ar, ti, al, dur) ?? "#NONE";
                Directory.CreateDirectory(dir);
                File.WriteAllText(cf, lrc, Encoding.UTF8);
            }
            if (lrc != "#NONE") res = ParseLrc(lrc);
            if (res == null || res.Count == 0) { res = new List<LyrLine>(); status = "No synced lyrics found"; }
        } catch (Exception ex) { res = new List<LyrLine>(); status = "Lyrics: " + ex.GetBaseException().Message; }
        lock (lyrLk) { lyrIncoming = res; lyrIncomingKey = key; lyrIncomingStatus = status; lyrIncomingNew = true; }
    }

    void NewTrackLyrics() {
        lyr = new List<LyrLine>(); lyrStatus = showLyrics ? "Searching lyrics..." : null;
        curLine = -1; prevLine = -1; layLine = -1; lyrOffset = 0; lyrFade = 0;
        trackStart = now; fetchPending = true;
    }

    void UpdateLyrics() {
        lock (lyrLk) {
            if (lyrIncomingNew) {
                lyrIncomingNew = false;
                if (lyrIncomingKey == track) { lyr = lyrIncoming; lyrStatus = lyrIncomingStatus; curLine = -1; prevLine = -1; layLine = -1; }
            }
        }
        if (fetchPending && showLyrics && track != null && (songLen > 0 || now - trackStart > 2)) {
            fetchPending = false;
            string k = track, a = artist, t = title, al = album; double d = songLen;
            ThreadPool.QueueUserWorkItem(_ => FetchLyrics(k, a, t, al, d));
        }
        kickRate *= Math.Exp(-dt / 2.5);
        energy = Ease(energy, Clamp01(kickRate / 6) * 0.6 + sBass * 0.4, 1.5, 1, dt);
        lyrFade = Ease(lyrFade, showLyrics && lyr.Count > 0 ? 1 : 0, 3, 3, dt);
        int cur = -1; double p = pos + lyrOffset;
        for (int i = 0; i < lyr.Count; i++) { if (lyr[i].t <= p) cur = i; else break; }
        if (cur != curLine) { prevLine = curLine; curLine = cur; lineT0 = now; }
    }

    public void SetSpin(bool on) {
        if (on == spinSpectrum) return;
        spinSpectrum = on; RefreshChips(); SaveSettings();
    }

    public void SetLyrics(bool on) {
        if (on == showLyrics) return;
        showLyrics = on;
        if (on && lyr.Count == 0 && track != null) { fetchPending = true; lyrStatus = "Searching lyrics..."; }
        RefreshChips(); SaveSettings();
    }

    double LineEnd(int i) { return i + 1 < lyr.Count ? lyr[i + 1].t : lyr[i].t + 5; }

    void BuildLayout(int li) {
        layLine = li; lay = new List<WordLay>();
        foreach (string w in lyr[li].words) {
            FormattedText ft = new FormattedText(w, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfBold, 100, Brushes.White);
            WordLay wl = new WordLay(); wl.w = ft.WidthIncludingTrailingWhitespace; wl.geo = ft.BuildGeometry(new Point(0, 0)); wl.geo.Freeze();
            lay.Add(wl); layH = ft.Height;
        }
        FormattedText sp = new FormattedText("a a", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfBold, 100, Brushes.White);
        FormattedText a2 = new FormattedText("aa", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfBold, 100, Brushes.White);
        spaceW = sp.WidthIncludingTrailingWhitespace - a2.WidthIncludingTrailingWhitespace;
    }

    static double EaseOutCubic(double k) { k = 1 - k; return 1 - k * k * k; }
    static double EaseOutBack(double k) { double c1 = 1.9, c3 = c1 + 1; return 1 + c3 * Math.Pow(k - 1, 3) + c1 * Math.Pow(k - 1, 2); }

    void DrawSimpleLine(DrawingContext dc, string text, double cx, double y, double size, double alpha, double maxW) {
        if (string.IsNullOrEmpty(text) || alpha < 0.01) return;
        FormattedText ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfBold, size, Br(Color.FromArgb((byte)(Clamp01(alpha) * 255), 255, 255, 255)));
        ft.MaxTextWidth = maxW; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; ft.TextAlignment = TextAlignment.Center;
        dc.DrawText(ft, new Point(cx - maxW / 2, y - ft.Height / 2));
    }

    // lyrics block: y = center of the current line
    void DrawLyricsBlock(DrawingContext dc, double W, double y, double S, double scale) {
        double cx = W / 2, maxW = W * 0.88, p = pos + lyrOffset;
        double a0 = lyrFade;
        if (curLine < 0 || curLine >= lyr.Count) {
            DrawGap(dc, cx, y, S, scale, lyr.Count > 0 ? lyr[0].t - p : 99);
            if (lyr.Count > 0) DrawSimpleLine(dc, lyr[0].text, cx, y + S * 0.075 * scale, S * 0.026 * scale, 0.3 * a0, maxW);
            return;
        }
        LyrLine L = lyr[curLine];
        double lineDur = Math.Max(0.4, LineEnd(curLine) - L.t);
        double cps = L.text.Length / lineDur;
        bool fast = cps > 13 || lineDur < 1.6, slow = !fast && cps < 6 && lineDur > 3.5;
        double span = Math.Min(lineDur * 0.92, Math.Max(0.5, L.text.Length * 0.075));
        double next = LineEnd(curLine);
        bool gap = L.words.Length == 0 || (p > L.t + span + 1.5 && next - p > 3);

        if (prevLine >= 0 && prevLine < lyr.Count && prevLine != curLine) {
            double e = Clamp01((now - lineT0) / 0.35);
            double sz = S * 0.058 * scale * (1 - 0.5 * e);
            DrawSimpleLine(dc, lyr[prevLine].text, cx, y - S * 0.085 * scale * EaseOutCubic(e), sz, (0.9 - 0.62 * e) * a0, maxW);
        }
        if (gap) {
            DrawGap(dc, cx, y, S, scale, next - p);
        } else {
            if (layLine != curLine) BuildLayout(curLine);
            DrawWords(dc, L, cx, y, S, scale, maxW, fast, slow, span, p, a0);
        }
        if (curLine + 1 < lyr.Count) {
            double e = Clamp01((now - lineT0) / 0.4);
            DrawSimpleLine(dc, lyr[curLine + 1].text, cx, y + S * 0.085 * scale + (gap ? 0 : S * 0.01), S * 0.026 * scale, 0.3 * e * a0, maxW);
        }
    }

    void DrawGap(DrawingContext dc, double cx, double y, double S, double scale, double untilNext) {
        double r = S * 0.008 * scale;
        if (untilNext < 3.2 && untilNext > 0) {
            for (int i = 0; i < 3; i++) {
                bool lit = untilNext < 3 - i;
                double rr = r * (lit ? 1.4 + kick * 0.5 : 1);
                dc.DrawEllipse(Br(lit ? AccentCol(Sat(0.6), 1, lyrFade) : Color.FromArgb((byte)(70 * lyrFade), 255, 255, 255)), null, new Point(cx + (i - 1) * S * 0.035 * scale, y), rr, rr);
            }
        } else {
            double pulse = 1 + sBass * 0.35 * fx[ZOOM] + kick * 0.3 * fx[ZOOM];
            FormattedText ft = new FormattedText("\u266a", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Symbol"), S * 0.05 * scale * pulse, Br(AccentCol(Sat(0.5), 1, 0.75 * lyrFade)));
            dc.DrawText(ft, new Point(cx - ft.Width / 2, y - ft.Height / 2));
        }
    }

    void DrawWords(DrawingContext dc, LyrLine L, double cx, double y, double S, double scale, double maxW, bool fast, bool slow, double span, double p, double a0) {
        int n = lay.Count; if (n == 0) return;
        double em = S * 0.058 * scale * (fast ? 0.9 : slow ? 1.12 : 1) * (1 + energy * 0.12);
        double k = em / 100;
        double total = 0; for (int i = 0; i < n; i++) total += lay[i].w; total += spaceW * (n - 1);
        int split = n;
        if (total * k > maxW) {
            if (total * k * 0.62 <= maxW) k = maxW / total;
            else {
                double acc = 0; split = n;
                for (int i = 0; i < n; i++) { acc += lay[i].w + spaceW; if (acc >= total / 2) { split = i + 1; break; } }
                double w1 = 0, w2 = 0;
                for (int i = 0; i < n; i++) { if (i < split) w1 += lay[i].w + spaceW; else w2 += lay[i].w + spaceW; }
                double wm = Math.Max(w1, w2);
                if (wm * k > maxW) k = maxW / wm;
            }
        }
        // entry animation depends on pace
        double entry = fast ? 0.14 : slow ? 0.6 : 0.3;
        double ke = Clamp01((now - lineT0) / entry);
        double lineScale, yOff = 0, alpha, shx = 0;
        if (fast) {
            lineScale = 1 + (0.55 * fx[ZOOM] + 0.1) * Math.Pow(1 - ke, 3); alpha = Clamp01(ke * 4);
            shx = (rnd.NextDouble() - 0.5) * (1 - ke) * S * 0.014 * fx[SHAKE];
        } else if (slow) {
            double eo = EaseOutCubic(ke); lineScale = 0.9 + 0.1 * eo; yOff = (1 - eo) * S * 0.035; alpha = eo;
        } else {
            lineScale = 0.75 + 0.25 * EaseOutBack(ke); alpha = Clamp01(ke * 2);
        }
        lineScale *= 1 + (sBass * 0.035 + kick * 0.06) * fx[ZOOM] * (0.5 + energy);
        alpha *= a0;

        double[] ws = new double[n];
        for (int i = 0; i < n; i++) {
            if (L.wt != null && i < L.wt.Length) ws[i] = L.t + L.wt[i];
            else {
                double before = 0, all = 0;
                for (int j = 0; j < n; j++) { double c = L.words[j].Length + 1; if (j < i) before += c; all += c; }
                ws[i] = L.t + span * before / all;
            }
        }
        int active = -1; for (int i = 0; i < n; i++) if (ws[i] <= p) active = i;
        bool lineDone = p > L.t + span + 0.25;
        double stagger = fast ? 0 : slow ? 0.07 : 0.025;
        double hue = AccentHue();

        int rows = split < n ? 2 : 1;
        double rowH = layH * 0.95;
        for (int row = 0; row < rows; row++) {
            int i0 = row == 0 ? 0 : split, i1 = row == 0 ? split : n;
            double rw = 0; for (int i = i0; i < i1; i++) rw += lay[i].w + (i < i1 - 1 ? spaceW : 0);
            double ry = y + yOff + (rows == 2 ? (row - 0.5) * rowH * k * lineScale : 0);
            dc.PushTransform(new TranslateTransform(cx + shx, ry));
            dc.PushTransform(new ScaleTransform(k * lineScale, k * lineScale));
            double x = -rw / 2;
            for (int i = i0; i < i1; i++) {
                WordLay wl = lay[i];
                double wa = alpha * Clamp01((now - lineT0 - (i - i0 + row * 3) * stagger) / Math.Max(0.08, entry));
                bool isAct = i == active && !lineDone, past = i < active || lineDone;
                double act = isAct ? Clamp01((p - ws[i]) / 0.14) : 1;
                double wsc = 1, bounce = 0;
                if (isAct) {
                    wsc = 1 + (0.07 + 0.2 * (1 - act)) * (0.3 + 0.7 * fx[ZOOM]) + kick * 0.08 * fx[ZOOM];
                    bounce = -(1 - act) * 14 * fx[ZOOM] - kick * 6 * fx[ZOOM];
                }
                dc.PushTransform(new TranslateTransform(x, -layH / 2 + bounce));
                dc.PushTransform(new ScaleTransform(wsc, wsc, wl.w / 2, layH / 2));
                dc.PushOpacity(wa);
                dc.PushTransform(new TranslateTransform(3, 4));
                dc.DrawGeometry(Br(Color.FromArgb(120, 0, 0, 0)), null, wl.geo);
                dc.Pop();
                if (isAct) {
                    if (fx[GLOW] > 0.02) {
                        double ga_ = (0.22 + kick * 0.35 + energy * 0.15) * fx[GLOW]; Color gc = fast ? ColAt(i * 0.18, Sat(0.85), 1, ga_) : AccentCol(Sat(0.85), 1, ga_);
                        dc.DrawGeometry(null, new Pen(Br(gc), 16) { LineJoin = PenLineJoin.Round }, wl.geo);
                        dc.DrawGeometry(null, new Pen(Br(Color.FromArgb((byte)(gc.A * 0.6), gc.R, gc.G, gc.B)), 30) { LineJoin = PenLineJoin.Round }, wl.geo);
                    }
                    LinearGradientBrush gb = new LinearGradientBrush(AccentCol(Sat(0.45), 1, 1), Col(2, Sat(0.6), 1, 1), 0);
                    dc.DrawGeometry(gb, null, wl.geo);
                } else if (past) {
                    dc.DrawGeometry(Br(Color.FromArgb(245, 255, 255, 255)), null, wl.geo);
                } else {
                    dc.DrawGeometry(Br(Color.FromArgb(95, 255, 255, 255)), null, wl.geo);
                }
                dc.Pop(); dc.Pop(); dc.Pop();
                x += wl.w + spaceW;
            }
            dc.Pop(); dc.Pop();
        }
    }

    // text shrinks a bit when the record grows, so it keeps its place without colliding
    double TextFit() { return Math.Max(0.6, Math.Min(1, 1 - (coverScale - 1) * 0.55)); }

    void DrawTopInfo(DrawingContext dc, double W, double H, double S) {
        if (track == null || lyrFade < 0.01) return;
        dc.PushOpacity(lyrFade);
        double ts = textScale, cs = S * 0.06 * ts, x = 18, y = 16;
        if (cover != null) {
            Rect r = new Rect(x, y, cs, cs);
            dc.PushClip(new RectangleGeometry(r, cs * 0.12, cs * 0.12)); dc.DrawImage(cover, r); dc.Pop();
            x += cs + S * 0.014;
        }
        DrawLabel(dc, title, tfBold, S * 0.024 * ts, Br(Color.FromArgb(235, 255, 255, 255)), x, y + cs * 0.06, W * 0.5, false);
        DrawLabel(dc, artist, tfReg, S * 0.018 * ts, Br(Color.FromArgb(170, 255, 255, 255)), x, y + cs * 0.06 + S * 0.032 * ts, W * 0.5, false);
        dc.Pop();
    }

    void DrawLabel(DrawingContext dc, string text, Typeface tf, double size, Brush fill, double x, double y, double maxW, bool center) {
        if (string.IsNullOrEmpty(text)) return;
        FormattedText ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, size, Br(Color.FromArgb(150, 0, 0, 0)));
        ft.MaxTextWidth = maxW; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis;
        if (center) ft.TextAlignment = TextAlignment.Center;
        double off = Math.Max(1, size * 0.06);
        dc.DrawText(ft, new Point(x + off, y + off));
        ft.SetForegroundBrush(fill);
        dc.DrawText(ft, new Point(x, y));
    }

    public static string CapStatus = "Waiting for Spotify...";

    static int FindSpotify() {
        int best = 0; DateTime bt = DateTime.MaxValue;
        foreach (Process p in Process.GetProcessesByName("Spotify")) {
            try { DateTime st = p.StartTime; if (st < bt) { bt = st; best = p.Id; } } catch { }
            p.Dispose();
        }
        return best;
    }

    void CaptureLoop() {
        while (alive) {
            int pid = FindSpotify();
            SpotifyRunning = pid != 0;
            if (pid == 0) { CapStatus = "Waiting for Spotify..."; lock (lk) { Array.Clear(ring, 0, N); Array.Clear(ringS, 0, N); } Thread.Sleep(1500); continue; }
            try { CaptureProcess(pid); }
            catch (Exception ex) { CapStatus = "Cannot capture Spotify audio: " + ex.Message; Thread.Sleep(3000); }
        }
    }

    void CaptureProcess(int pid) {
        IAudioClient ac = ProcLoopback.Activate(pid);
        IntPtr fmt = Marshal.AllocHGlobal(20);
        try {
            Marshal.WriteInt16(fmt, 0, 1); Marshal.WriteInt16(fmt, 2, 2); Marshal.WriteInt32(fmt, 4, 48000);
            Marshal.WriteInt32(fmt, 8, 192000); Marshal.WriteInt16(fmt, 12, 4); Marshal.WriteInt16(fmt, 14, 16); Marshal.WriteInt16(fmt, 16, 0);
            int flags = 0x00020000 | 0x00040000;
            try { ac.Initialize(0, flags, 2000000, 0, fmt, IntPtr.Zero); }
            catch (Exception) {
                ac = ProcLoopback.Activate(pid);
                ac.Initialize(0, flags | unchecked((int)0x80000000) | 0x08000000, 2000000, 0, fmt, IntPtr.Zero);
            }
        } finally { Marshal.FreeHGlobal(fmt); }
        rate = 48000; const int ch = 2, block = 4;
        AutoResetEvent ev = new AutoResetEvent(false);
        ac.SetEventHandle(ev.SafeWaitHandle.DangerousGetHandle());
        Guid iidCC = typeof(IAudioCaptureClient).GUID; object o2;
        ac.GetService(ref iidCC, out o2);
        IAudioCaptureClient cc = (IAudioCaptureClient)o2;
        ac.Start();
        CapStatus = null;
        Process sp = null; try { sp = Process.GetProcessById(pid); } catch { }
        byte[] buf = new byte[0];
        int last = Environment.TickCount, chk = Environment.TickCount;
        try {
            while (alive) {
                ev.WaitOne(50);
                uint pk; cc.GetNextPacketSize(out pk);
                if (pk == 0 && Environment.TickCount - last > 150) lock (lk) { Array.Clear(ring, 0, N); Array.Clear(ringS, 0, N); }
                while (pk > 0) {
                    last = Environment.TickCount;
                    IntPtr data; uint frames, fl; long p1, p2;
                    cc.GetBuffer(out data, out frames, out fl, out p1, out p2);
                    int bytes = (int)frames * block;
                    if (buf.Length < bytes) buf = new byte[bytes];
                    bool silent = (fl & 2) != 0;
                    if (!silent) Marshal.Copy(data, buf, 0, bytes);
                    lock (lk) {
                        for (int f = 0; f < frames; f++) {
                            float l = 0, r = 0;
                            if (!silent) { l = BitConverter.ToInt16(buf, f * block) / 32768f; r = BitConverter.ToInt16(buf, f * block + 2) / 32768f; }
                            ring[rpos] = (l + r) * 0.5f; ringS[rpos] = (l - r) * 0.5f; rpos = (rpos + 1) % N;
                        }
                    }
                    cc.ReleaseBuffer(frames);
                    cc.GetNextPacketSize(out pk);
                }
                if (Environment.TickCount - chk > 1000) {
                    chk = Environment.TickCount;
                    if (sp == null || sp.HasExited) { CapStatus = "Spotify was closed"; break; }
                }
            }
        } finally { try { ac.Stop(); } catch { } if (sp != null) sp.Dispose(); }
    }

    static void FFT(double[] re, double[] im) {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++) {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { double t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; }
        }
        for (int len = 2; len <= n; len <<= 1) {
            double ang = -2 * Math.PI / len, wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (int i = 0; i < n; i += len) {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++) {
                    int a = i + k, b = i + k + len / 2;
                    double xr = re[b] * cr - im[b] * ci, xi = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - xr; im[b] = im[a] - xi; re[a] += xr; im[a] += xi;
                    double t = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = t;
                }
            }
        }
    }

    // ---------- Spotify media session (native WinRT, no PowerShell) ----------
    static T WaitOp<T>(global::Windows.Foundation.IAsyncOperation<T> op) {
        DateTime end = DateTime.Now.AddSeconds(5);
        while (op.Status == global::Windows.Foundation.AsyncStatus.Started) {
            if (DateTime.Now > end) throw new TimeoutException("WinRT call timed out");
            Thread.Sleep(5);
        }
        if (op.Status != global::Windows.Foundation.AsyncStatus.Completed)
            throw op.ErrorCode ?? new Exception("WinRT call failed (" + op.Status + ")");
        return op.GetResults();
    }

    static void SmtcLoop() {
        try {
            global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager mgr =
                WaitOp(global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            string lastKey = null; DateTime t0 = DateTime.Now; int coverN = 0; double[] due = { 0.5, 2, 5 };
            while (Alive) {
                global::Windows.Media.Control.GlobalSystemMediaTransportControlsSession s = null;
                foreach (global::Windows.Media.Control.GlobalSystemMediaTransportControlsSession x in mgr.GetSessions())
                    if (x.SourceAppUserModelId != null && x.SourceAppUserModelId.IndexOf("Spotify", StringComparison.OrdinalIgnoreCase) >= 0) { s = x; break; }
                if (s != null) {
                    global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties mp = WaitOp(s.TryGetMediaPropertiesAsync());
                    global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionTimelineProperties tl = s.GetTimelineProperties();
                    bool pl = s.GetPlaybackInfo().PlaybackStatus == global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    SetAlbum(mp.AlbumTitle);
                    SetExt(mp.Artist, mp.Title, tl.Position.TotalSeconds, tl.LastUpdatedTime.UtcDateTime.Ticks, pl, tl.EndTime.TotalSeconds);
                    string key = mp.Artist + " - " + mp.Title;
                    if (key != lastKey) { lastKey = key; t0 = DateTime.Now; coverN = 0; }
                    if (coverN < due.Length && (DateTime.Now - t0).TotalSeconds >= due[coverN]) {
                        coverN++;
                        if (mp.Thumbnail == null) CoverErr = "Spotify provides no cover";
                        else {
                            try {
                                global::Windows.Storage.Streams.IRandomAccessStreamWithContentType rs = WaitOp(mp.Thumbnail.OpenReadAsync());
                                uint size = (uint)rs.Size;
                                using (global::Windows.Storage.Streams.DataReader rd = new global::Windows.Storage.Streams.DataReader(rs.GetInputStreamAt(0))) {
                                    uint n = WaitOp((global::Windows.Foundation.IAsyncOperation<uint>)rd.LoadAsync(size));
                                    byte[] buf = new byte[n];
                                    rd.ReadBytes(buf);
                                    if (n > 0) { SetCover(buf, key); CoverErr = null; }
                                }
                                rs.Dispose();
                            } catch (Exception ex) { CoverErr = "Loading cover: " + ex.GetBaseException().Message; }
                        }
                    }
                } else ClearExt();
                Thread.Sleep(200);
            }
        } catch (Exception ex) { ExtErr = ex.GetBaseException().Message; }
    }

    public static void StartSmtc() { SmtcLoop(); }
}

public static class Program {
    [STAThread]
    public static void Main() {
        try {
            Thread t = new Thread(Viz.StartSmtc); t.IsBackground = true; t.Start();
            Viz.Run();
        } catch (Exception ex) {
            MessageBox.Show(ex.ToString(), "Spotify Visualizer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
