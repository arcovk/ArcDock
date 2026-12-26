using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ArcDock
{
    sealed class Cell { public DockItem It; public double X, Y, W, H; }
    sealed class LayoutResult { public List<Cell> Cells = new List<Cell>(); public double Cw, Ch; }

    struct LaunchAnim
    {
        public bool Active;
        public bool Bounce, Glow, Ripple, Press, Neon, Echo, Pulse, Flip;
        public long StartTicks;
        public double Duration;
    }

    public class DockWindow : Window
    {
        const double LabelW = 420, Gap = 8, ShadowMargin = 12, LabelH = 56;

        static readonly Brush Hit = MakeHit();
        static Brush MakeHit() { var b = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); b.Freeze(); return b; }

        readonly DockConfig cfg;
        readonly AppController app;
        readonly Canvas root = new Canvas();
        readonly Dictionary<DockItem, Grid> hosts = new Dictionary<DockItem, Grid>();
        readonly List<Grid> hostList = new List<Grid>();
        readonly List<FrameworkElement> contentEls = new List<FrameworkElement>();
        static readonly Dictionary<string, (string Key, BitmapImage Bmp)> bmpCache = new Dictionary<string, (string, BitmapImage)>();

        readonly Dictionary<DockItem, int> itemIdx = new Dictionary<DockItem, int>();
        List<Cell> cells = new List<Cell>();
        double[] cur = new double[0], vel = new double[0];
        double[] dragOffX = new double[0], dragOffY = new double[0];
        double[] dragVelX = new double[0], dragVelY = new double[0];
        double[] dragTgtX = new double[0], dragTgtY = new double[0];
        double[] baseCenter = new double[0];
        ScaleTransform[] scaleTx = new ScaleTransform[0];
        TranslateTransform[] transTx = new TranslateTransform[0];
        int[] zCache = new int[0];

        LaunchAnim[] launches = new LaunchAnim[0];
        Grid[] glowHosts = new Grid[0];
        Border[] glowCores = new Border[0];
        ScaleTransform[] glowTx = new ScaleTransform[0];
        Border[] ring1Borders = new Border[0], ring2Borders = new Border[0];
        ScaleTransform[] ring1Tx = new ScaleTransform[0], ring2Tx = new ScaleTransform[0];
        Border[] neonBorders = new Border[0];
        RotateTransform[] neonRots = new RotateTransform[0];
        Border[] echoHosts = new Border[0];
        ScaleTransform[] echoTx = new ScaleTransform[0];
        FrameworkElement[] echoSources = new FrameworkElement[0];
        FrameworkElement[] contentRawEls = new FrameworkElement[0];
        Border[] flipBacks = new Border[0];

        Rect solidRect, activeDockRect;
        List<Rect> solidGroups = new List<Rect>(), activeGroups = new List<Rect>();
        Rect? labelBandRect;
        static (string Key, BitmapSource Img) shadowCache;
        static readonly IEasingFunction posterEase = MakeEase();

        static IEasingFunction MakeEase()
        {
            var e = new CubicEase { EasingMode = EasingMode.EaseOut };
            e.Freeze();
            return e;
        }

        double curOx, curOy, dispX, dispY;
        Rect zoneRect;
        bool topMode, pausedForFullscreen, isClosed;

        bool looping, hoverActive;
        long lastTicks;
        TimeSpan lastRt = TimeSpan.MinValue;
        int hoverIdx = -1, rebuildGen;
        Grid labelHost;
        Border label;
        TextBlock labelText, labelShadow;
        TranslateTransform labelTx;
        double labelCross, labelOpacity;
        bool labelVisible;
        double contentW, contentH;

        FrameworkElement pressed;
        DockItem dragItem;
        Point dragStart;
        bool dragging, dragAnimating;
        bool movingDock;
        Point moveLastCursorDip;
        double moveDpi;
        List<DockItem> dragOrder, dragBase;
        List<Cell> dragSlots;
        int dragIdx, dragOrigIdx;
        DragGhost ghost;

        bool Posters => cfg.Type == "Posters";
        double ZoneMargin => Posters ? 12 : 6;
        bool LabelsOn => !Posters && cfg.ShowLabels;
        bool Horizontal => cfg.Layout == "Horizontal";

        public DockWindow(DockConfig c, AppController a)
        {
            cfg = c; app = a;
            Title = c.Name;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            UseLayoutRounding = false;

            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(0),
                GlassFrameThickness = new Thickness(-1),
                UseAeroCaptionButtons = false
            });

            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (!vs.Contains(new Point(c.X + 20, c.Y + 20))) { c.X = 100; c.Y = 100; }

            root.AllowDrop = true;
            root.DragEnter += OnDragOver;
            root.DragOver += OnDragOver;
            root.Drop += OnDrop;
            root.MouseMove += OnRootMouseMove;
            root.MouseLeave += OnRootMouseLeave;
            root.MouseLeftButtonUp += (s, e) => { if (movingDock) { EndMove(); e.Handled = true; } };
            root.LostMouseCapture += (s, e) => { if (movingDock) EndMove(); };
            Content = root;
            Loaded += (s, e) =>
            {
                if (Math.Abs(Dpi - builtDpi) > 0.01) Rebuild();
                else ClampToScreen(false);
                OnFullscreenChanged(DesktopWatcher.FullscreenMon);
            };

            topMode = DesktopWatcher.Shown;
            DesktopWatcher.Changed += OnDesktopShown;
            DesktopWatcher.FullscreenChanged += OnFullscreenChanged;
            Closed += (s, e) =>
            {
                isClosed = true;
                StopLoop();
                DesktopWatcher.Changed -= OnDesktopShown;
                DesktopWatcher.FullscreenChanged -= OnFullscreenChanged;
                foreach (var oldEl in contentEls) oldEl.CacheMode = null;
            };
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        bool applyingZ;

        void SetZ(bool top)
        {
            if (pausedForFullscreen || isClosed) return;
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            applyingZ = true;
            try { SetWindowPos(h, top ? HWND_TOPMOST : HWND_BOTTOM, 0, 0, 0, 0, 0x0013); }
            finally { applyingZ = false; }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var h = new WindowInteropHelper(this).Handle;
            var src = HwndSource.FromHwnd(h);
            if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x80);
            src?.AddHook(WndProc);
            SetZ(topMode);
            UpdateRegion();
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x0046 && !applyingZ && !pausedForFullscreen && IsVisible)
            {
                var p = Marshal.PtrToStructure<WINDOWPOS>(l);
                if (topMode)
                {
                    if ((p.flags & 0x0004u) == 0)
                    {
                        p.flags |= 0x0004u;
                        Marshal.StructureToPtr(p, l, false);
                    }
                }
                else if ((p.flags & 0x0004u) == 0 && p.hwndInsertAfter != HWND_BOTTOM)
                {
                    p.hwndInsertAfter = HWND_BOTTOM;
                    Marshal.StructureToPtr(p, l, false);
                }
            }
            return IntPtr.Zero;
        }

        bool AnyLaunching()
        {
            for (int i = 0; i < launches.Length; i++)
                if (launches[i].Active) return true;
            return false;
        }

        void UpdateRegion()
        {
            if (pausedForFullscreen || isClosed) return;
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            double dpi = Dpi;
            IntPtr Rgn(Rect r) => CreateRectRgn(
                Math.Max(0, (int)Math.Floor(r.Left * dpi)),
                Math.Max(0, (int)Math.Floor(r.Top * dpi)),
                (int)Math.Ceiling(r.Right * dpi),
                (int)Math.Ceiling(r.Bottom * dpi));

            bool active = hoverActive || looping || hoverIdx >= 0 || AnyLaunching();
            var rects = active ? activeGroups : solidGroups;
            IntPtr rgn;
            if (rects.Count > 0)
            {
                rgn = Rgn(rects[0]);
                for (int i = 1; i < rects.Count; i++)
                {
                    var part = Rgn(rects[i]);
                    CombineRgn(rgn, rgn, part, 2);
                    DeleteObject(part);
                }
            }
            else
            {
                rgn = Rgn(active ? activeDockRect : solidRect);
            }
            if ((hoverActive || hoverIdx >= 0 || labelVisible || labelOpacity > 0.001) && LabelsOn && labelBandRect is Rect lr)
            {
                var extra = Rgn(lr);
                CombineRgn(rgn, rgn, extra, 2);
                DeleteObject(extra);
            }
            applyingZ = true;
            try
            {
                if (SetWindowRgn(h, rgn, true) == 0) DeleteObject(rgn);
            }
            finally { applyingZ = false; }
        }

        void OnDesktopShown(bool shown)
        {
            topMode = shown;
            if (!pausedForFullscreen && !isClosed) SetZ(shown);
        }

        void OnFullscreenChanged(IntPtr fsMon)
        {
            if (isClosed) return;
            var h = new WindowInteropHelper(this).Handle;
            bool onFsMon = fsMon != IntPtr.Zero && h != IntPtr.Zero && MonitorFromWindow(h, 2) == fsMon;
            if (onFsMon)
            {
                if (pausedForFullscreen) return;
                pausedForFullscreen = true;
                hoverIdx = -1;
                hoverActive = false;
                ResetLabel();
                for (int i = 0; i < cur.Length; i++)
                {
                    cur[i] = 1; vel[i] = 0;
                    ClearLaunchFx(i);
                }
                StopLoop();
                Place();
                Hide();
            }
            else if (pausedForFullscreen)
            {
                pausedForFullscreen = false;
                ShowActivated = false;
                Show();
                SetZ(topMode);
                if (Math.Abs(Dpi - builtDpi) > 0.01) Rebuild();
                else UpdateRegion();
            }
        }

        System.Windows.Forms.Screen CurrentScreen()
        {
            double dpi = Dpi;
            int px = (int)Math.Round((cfg.X + Math.Max(40, contentW) / 2) * dpi);
            int py = (int)Math.Round((cfg.Y + Math.Max(40, contentH) / 2) * dpi);
            return System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(px, py));
        }

        public int CurrentScreenIndex()
        {
            var curScr = CurrentScreen();
            var all = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < all.Length; i++)
                if (all[i].DeviceName == curScr.DeviceName) return i;
            return 0;
        }

        Rect WorkAreaDip(System.Windows.Forms.Screen scr)
        {
            var r = scr.WorkingArea;
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
            {
                var p1 = src.CompositionTarget.TransformFromDevice.Transform(new Point(r.Left, r.Top));
                var p2 = src.CompositionTarget.TransformFromDevice.Transform(new Point(r.Right, r.Bottom));
                return new Rect(p1, p2);
            }
            double dpi = Dpi;
            return new Rect(r.Left / dpi, r.Top / dpi, r.Width / dpi, r.Height / dpi);
        }

        void ApplyWindowPos()
        {
            Opacity = 1.0;
            Left = dispX - curOx;
            Top = dispY - curOy;
        }

        void ClampToScreen(bool save, System.Windows.Forms.Screen targetScr = null)
        {
            var wa = WorkAreaDip(targetScr ?? CurrentScreen());
            double minX = wa.Left + ZoneMargin;
            double maxX = wa.Right - contentW - ZoneMargin;
            double minY = wa.Top + ZoneMargin;
            double maxY = wa.Bottom - contentH - ZoneMargin;

            double nx = maxX >= minX ? Math.Clamp(cfg.X, minX, maxX) : minX;
            double ny = maxY >= minY ? Math.Clamp(cfg.Y, minY, maxY) : minY;
            if (Math.Abs(nx - cfg.X) > 0.5 || Math.Abs(ny - cfg.Y) > 0.5)
            {
                cfg.X = nx; cfg.Y = ny;
                if (save) app.Save();
            }
            dispX = cfg.X;
            dispY = cfg.Y;
            ApplyWindowPos();
        }

        public void Align(string mode, int monitorIndex = -1)
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            var targetScr = (monitorIndex >= 0 && monitorIndex < screens.Length) ? screens[monitorIndex] : CurrentScreen();
            var wa = WorkAreaDip(targetScr);
            double margin = ZoneMargin + 6;
            double w = contentW;
            double h = contentH;

            if (mode == "CenterH")
                cfg.X = wa.Left + (wa.Width - w) / 2;
            else if (mode == "CenterV")
                cfg.Y = wa.Top + (wa.Height - h) / 2;
            else if (mode == "TopCenter")
            {
                cfg.X = wa.Left + (wa.Width - w) / 2;
                cfg.Y = wa.Top + margin;
            }
            else if (mode == "BottomCenter")
            {
                cfg.X = wa.Left + (wa.Width - w) / 2;
                cfg.Y = wa.Bottom - h - margin;
            }
            else if (mode == "LeftCenter")
            {
                cfg.X = wa.Left + margin;
                cfg.Y = wa.Top + (wa.Height - h) / 2;
            }
            else if (mode == "RightCenter")
            {
                cfg.X = wa.Right - w - margin;
                cfg.Y = wa.Top + (wa.Height - h) / 2;
            }
            else if (mode == "CenterScreen")
            {
                cfg.X = wa.Left + (wa.Width - w) / 2;
                cfg.Y = wa.Top + (wa.Height - h) / 2;
            }
            else if (mode == "Monitor")
            {
                var oldWa = WorkAreaDip(CurrentScreen());
                double rx = oldWa.Width > w ? (cfg.X - oldWa.Left) / Math.Max(1.0, oldWa.Width - w) : 0.5;
                double ry = oldWa.Height > h ? (cfg.Y - oldWa.Top) / Math.Max(1.0, oldWa.Height - h) : 0.5;
                cfg.X = wa.Left + Math.Clamp(rx, 0.0, 1.0) * Math.Max(0.0, wa.Width - w);
                cfg.Y = wa.Top + Math.Clamp(ry, 0.0, 1.0) * Math.Max(0.0, wa.Height - h);
            }

            ClampToScreen(false, targetScr);
            app.Save();
        }

        double Zoom() => Posters ? 1.15 : 1.45;

        static readonly int[] posterBuckets = { 320, 400, 520, 640, 800, 1000, 1200 };
        double builtDpi;

        double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;
        double IconPixels() => Math.Max(256, cfg.IconSize * Zoom() * Dpi);

        int PosterPixels()
        {
            double need = Math.Max(320, cfg.PosterWidth * Zoom() * Dpi);
            foreach (var b in posterBuckets) if (need <= b) return b;
            return posterBuckets[posterBuckets.Length - 1];
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (Math.Abs(newDpi.DpiScaleX - builtDpi) > 0.01) Rebuild();
        }

        List<DockItem> Visible(IEnumerable<DockItem> items) =>
            items.Where(i => !Posters || !i.IsSeparator).ToList();

        LayoutResult Compute(List<DockItem> items)
        {
            var r = new LayoutResult();
            bool po = Posters;
            double S = po ? cfg.PosterWidth : cfg.IconSize;
            double H = po ? S * 1.5 : S;
            double gap = po ? Math.Max(16, Math.Ceiling(0.12 * S)) : Gap;
            double sep = Math.Max(2, cfg.SeparatorSize);
            int n = items.Count;

            if (po)
            {
                int lines = Math.Clamp(cfg.Columns, 1, 3);
                bool hz = Horizontal;
                int cols = hz ? Math.Max((n + lines - 1) / lines, 1) : Math.Min(lines, Math.Max(n, 1));
                int rows = hz ? Math.Min(lines, Math.Max(n, 1)) : Math.Max((n + lines - 1) / lines, 1);
                for (int i = 0; i < n; i++)
                {
                    int rr = hz ? i % lines : i / lines;
                    int cc = hz ? i / lines : i % lines;
                    r.Cells.Add(new Cell { It = items[i], X = cc * (S + gap), Y = rr * (H + gap), W = S, H = H });
                }
                r.Cw = cols * S + (cols - 1) * gap;
                r.Ch = rows * H + (rows - 1) * gap;
            }
            else if (Horizontal)
            {
                double x = 0;
                foreach (var it in items)
                {
                    double w = it.IsSeparator ? sep : S;
                    r.Cells.Add(new Cell { It = it, X = x, Y = 0, W = w, H = S });
                    x += w + gap;
                }
                r.Cw = Math.Max(x - gap, S); r.Ch = S;
            }
            else
            {
                double y = 0;
                foreach (var it in items)
                {
                    double h = it.IsSeparator ? sep : S;
                    r.Cells.Add(new Cell { It = it, X = 0, Y = y, W = S, H = h });
                    y += h + gap;
                }
                r.Cw = S; r.Ch = Math.Max(y - gap, S);
            }

            if (r.Cells.Count == 0) { r.Cw = Math.Max(r.Cw, po ? (Horizontal ? 232 : 196) : 204); r.Ch = Math.Max(r.Ch, po ? (Horizontal ? 160 : 210) : 152); }
            return r;
        }

        static Color GetAccentColor()
        {
            if (Application.Current?.Resources["Accent"] is SolidColorBrush sb) return sb.Color;
            return Color.FromRgb(0x5A, 0xA2, 0xFF);
        }

        public void Rebuild()
        {
            StopLoop();
            int gen = ++rebuildGen;
            hoverIdx = -1;
            hoverActive = false;
            builtDpi = Dpi;
            foreach (var oldEl in contentEls) oldEl.CacheMode = null;
            contentEls.Clear();
            root.Children.Clear();
            hosts.Clear(); hostList.Clear(); itemIdx.Clear();
            dragAnimating = false; dragSlots = null;

            bool po = Posters;
            double S = po ? cfg.PosterWidth : cfg.IconSize;
            double zoom = Zoom();
            var lr = Compute(Visible(cfg.Items));
            cells = lr.Cells;
            double cw = lr.Cw, ch = lr.Ch;
            contentW = cw; contentH = ch;

            int count = cells.Count;
            cur = Enumerable.Repeat(1.0, count).ToArray();
            vel = new double[count];
            dragOffX = new double[count];
            dragOffY = new double[count];
            dragVelX = new double[count];
            dragVelY = new double[count];
            dragTgtX = new double[count];
            dragTgtY = new double[count];
            baseCenter = new double[count];
            scaleTx = new ScaleTransform[count];
            transTx = new TranslateTransform[count];
            zCache = new int[count];
            launches = new LaunchAnim[count];
            glowHosts = new Grid[count];
            glowCores = new Border[count];
            glowTx = new ScaleTransform[count];
            ring1Borders = new Border[count];
            ring2Borders = new Border[count];
            ring1Tx = new ScaleTransform[count];
            ring2Tx = new ScaleTransform[count];
            neonBorders = new Border[count];
            neonRots = new RotateTransform[count];
            echoHosts = new Border[count];
            echoTx = new ScaleTransform[count];
            echoSources = new FrameworkElement[count];
            contentRawEls = new FrameworkElement[count];
            flipBacks = new Border[count];

            for (int i = 0; i < count; i++)
                baseCenter[i] = Horizontal ? (cells[i].X + cells[i].W / 2) : (cells[i].Y + cells[i].H / 2);

            double cellW = S, cellH = po ? S * 1.5 : S;
            double shadow = po ? ShadowMargin : 2;
            double g = zoom - 1;
            double fxPad = po ? Math.Max(36, cellH * 0.18) : 30;
            double padX = shadow + g * cellW / 2 + 6 + fxPad;
            double padY = shadow + g * cellH / 2 + 6 + fxPad;

            double eL = 0, eR = 0, eT = 0, eB = 0;
            if (LabelsOn)
            {
                if (Horizontal) { eL = eR = LabelW / 2 + 20; if (cfg.LabelTop) eT = LabelH + 24; else eB = LabelH + 24; }
                else if (cfg.LabelRight) eR = LabelW + 24; else eL = LabelW + 24;
            }
            curOx = Math.Round(padX + eL); curOy = Math.Round(padY + eT);
            Width = cw + 2 * padX + eL + eR;
            Height = ch + 2 * padY + eT + eB;
            root.Width = Width; root.Height = Height;
            zoneRect = new Rect(curOx - ZoneMargin, curOy - ZoneMargin, cw + 2 * ZoneMargin, ch + 2 * ZoneMargin);
            activeDockRect = new Rect(curOx - padX, curOy - padY, cw + 2 * padX, ch + 2 * padY);

            if (!cfg.Anchored)
            {
                cfg.X += curOx; cfg.Y += curOy;
                cfg.Anchored = true;
                app.Save();
            }
            ClampToScreen(false);
            solidRect = zoneRect;
            solidGroups.Clear();
            activeGroups.Clear();
            if (!po && count > 0)
            {
                int i = 0;
                while (i < count)
                {
                    if (cells[i].It.IsSeparator) { i++; continue; }
                    int start = i;
                    while (i < count && !cells[i].It.IsSeparator) i++;
                    int end = i - 1;
                    bool sepBefore = start > 0;
                    bool sepAfter = end < count - 1;
                    double gx0 = curOx + cells[start].X, gy0 = curOy + cells[start].Y;
                    double gx1 = curOx + cells[end].X + cells[end].W, gy1 = curOy + cells[end].Y + cells[end].H;
                    if (Horizontal)
                    {
                        double b = sepBefore ? 2 : ZoneMargin;
                        double a = sepAfter ? 2 : ZoneMargin;
                        solidGroups.Add(new Rect(gx0 - b, gy0 - ZoneMargin, (gx1 - gx0) + b + a, (gy1 - gy0) + 2 * ZoneMargin));
                        double ab = sepBefore ? Math.Min(padX, Math.Max(2, cells[start - 1].W * 0.4 + Gap * 0.5)) : padX;
                        double aa = sepAfter ? Math.Min(padX, Math.Max(2, cells[end + 1].W * 0.4 + Gap * 0.5)) : padX;
                        activeGroups.Add(new Rect(gx0 - ab, gy0 - padY, (gx1 - gx0) + ab + aa, (gy1 - gy0) + 2 * padY));
                    }
                    else
                    {
                        double b = sepBefore ? 2 : ZoneMargin;
                        double a = sepAfter ? 2 : ZoneMargin;
                        solidGroups.Add(new Rect(gx0 - ZoneMargin, gy0 - b, (gx1 - gx0) + 2 * ZoneMargin, (gy1 - gy0) + b + a));
                        double ab = sepBefore ? Math.Min(padY, Math.Max(2, cells[start - 1].H * 0.4 + Gap * 0.5)) : padY;
                        double aa = sepAfter ? Math.Min(padY, Math.Max(2, cells[end + 1].H * 0.4 + Gap * 0.5)) : padY;
                        activeGroups.Add(new Rect(gx0 - padX, gy0 - ab, (gx1 - gx0) + 2 * padX, (gy1 - gy0) + ab + aa));
                    }
                }
            }
            labelBandRect = null;
            topMode = DesktopWatcher.Shown;
            SetZ(topMode);

            var zone = new Border
            {
                Width = zoneRect.Width, Height = zoneRect.Height,
                Background = Hit,
                CornerRadius = new CornerRadius(18)
            };
            if (count == 0)
            {
                zone.UseLayoutRounding = true;
                zone.SnapsToDevicePixels = true;
                var emptyBg = new SolidColorBrush(Color.FromArgb(0x78, 16, 20, 30));
                emptyBg.Freeze();
                zone.Background = emptyBg;
                zone.BorderThickness = new Thickness(2);
                zone.SetResourceReference(Border.BorderBrushProperty, "Accent");

                var sp = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(14, 10, 14, 10),
                    IsHitTestVisible = false
                };
                var icon = UI.Icon(po ? "gamepad" : "dock", 28);
                if (icon != null)
                {
                    TextElement.SetForeground(icon, Brushes.White);
                    icon.Opacity = 0.95;
                    icon.Margin = new Thickness(0, 0, 0, 8);
                    sp.Children.Add(icon);
                }

                string msg = po
                    ? Loc.T("Пусни игри тук\nили десен бутон за меню", "Drop games here\nor right-click for the menu")
                    : Loc.T("Пусни програми и файлове тук\nили десен бутон за меню", "Drop apps & files here\nor right-click for the menu");
                var hint = new TextBlock
                {
                    Text = msg,
                    FontSize = 12.5,
                    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                    Foreground = Brushes.White,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    IsHitTestVisible = false
                };
                TextOptions.SetTextFormattingMode(hint, TextFormattingMode.Display);
                TextOptions.SetTextHintingMode(hint, TextHintingMode.Fixed);
                sp.Children.Add(hint);
                zone.Child = sp;
            }
            zone.MouseLeftButtonDown += (s, e) => { e.Handled = true; BeginMove(); };
            zone.MouseRightButtonUp += (s, e) => { OpenMenu(null); e.Handled = true; };
            Canvas.SetLeft(zone, zoneRect.X); Canvas.SetTop(zone, zoneRect.Y);
            root.Children.Add(zone);

            for (int i = 0; i < count; i++)
            {
                int idx = i;
                var c = cells[i];
                FrameworkElement el;
                if (c.It.IsSeparator) el = new Border();
                else if (po) el = MakePoster(c.It, c.W, c.H);
                else
                {
                    var img = new Image { Source = IconLoader.Get(c.It.Path, IconPixels()), Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Fant);
                    el = img;
                }

                var st = new ScaleTransform(1, 1);
                var tt = new TranslateTransform(0, 0);
                var tg = new TransformGroup();
                tg.Children.Add(st);
                tg.Children.Add(tt);

                var host = new Grid
                {
                    Width = c.W, Height = c.H,
                    Background = c.It.IsSeparator ? null : Hit,
                    IsHitTestVisible = !c.It.IsSeparator,
                    Cursor = c.It.IsSeparator ? Cursors.Arrow : Cursors.Hand,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = tg
                };

                if (!c.It.IsSeparator)
                {
                    contentRawEls[i] = el;
                    echoSources[i] = po ? (FrameworkElement)((Grid)el).Children[1] : el;

                    double fxCorner = po ? Math.Max(8, c.W * 0.07) : Math.Max(14, c.W * 0.35);
                    double glowSpread = po ? Math.Clamp(c.W * 0.16, 22, 32) : 20;

                    var gst = new ScaleTransform(1, 1);
                    var gHost = new Grid
                    {
                        Width = c.W + 2 * glowSpread,
                        Height = c.H + 2 * glowSpread,
                        Margin = new Thickness(-glowSpread),
                        IsHitTestVisible = false,
                        Opacity = 0,
                        Visibility = Visibility.Collapsed,
                        RenderTransformOrigin = new Point(0.5, 0.5),
                        RenderTransform = gst
                    };
                    var gCore = new Border
                    {
                        Width = po ? c.W + 4 : (c.W + 2 * glowSpread),
                        Height = po ? c.H + 4 : (c.H + 2 * glowSpread),
                        CornerRadius = new CornerRadius(po ? fxCorner + 2 : fxCorner + 14),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false
                    };
                    gHost.Children.Add(gCore);
                    glowHosts[i] = gHost;
                    glowCores[i] = gCore;
                    glowTx[i] = gst;
                    host.Children.Add(gHost);

                    double ringCorner = po ? Math.Max(8, c.W * 0.07) + 4 : (c.W + 8);
                    var r1t = new ScaleTransform(1, 1);
                    var r1 = new Border
                    {
                        Margin = new Thickness(-4),
                        CornerRadius = new CornerRadius(ringCorner),
                        BorderThickness = new Thickness(po ? 3.0 : 2.5),
                        Background = Brushes.Transparent,
                        IsHitTestVisible = false,
                        Opacity = 0,
                        Visibility = Visibility.Collapsed,
                        RenderTransformOrigin = new Point(0.5, 0.5),
                        RenderTransform = r1t
                    };
                    ring1Borders[i] = r1;
                    ring1Tx[i] = r1t;
                    host.Children.Add(r1);

                    var r2t = new ScaleTransform(1, 1);
                    var r2 = new Border
                    {
                        Margin = new Thickness(-4),
                        CornerRadius = new CornerRadius(ringCorner),
                        BorderThickness = new Thickness(po ? 2.5 : 2.0),
                        Background = Brushes.Transparent,
                        IsHitTestVisible = false,
                        Opacity = 0,
                        Visibility = Visibility.Collapsed,
                        RenderTransformOrigin = new Point(0.5, 0.5),
                        RenderTransform = r2t
                    };
                    ring2Borders[i] = r2;
                    ring2Tx[i] = r2t;
                    host.Children.Add(r2);
                }

                host.Children.Add(el);

                if (!c.It.IsSeparator)
                {
                    double fxCorner = po ? Math.Max(8, c.W * 0.07) : Math.Max(14, c.W * 0.35);

                    if (po)
                    {
                        var fb = new Border
                        {
                            Width = c.W,
                            Height = c.H,
                            CornerRadius = new CornerRadius(fxCorner),
                            BorderThickness = new Thickness(2.5),
                            Background = new LinearGradientBrush(Color.FromRgb(0x22, 0x28, 0x3C), Color.FromRgb(0x0E, 0x11, 0x1B), 45),
                            IsHitTestVisible = false,
                            Opacity = 0,
                            Visibility = Visibility.Collapsed
                        };
                        flipBacks[i] = fb;
                        host.Children.Add(fb);
                    }

                    var nRot = new RotateTransform(0, 0.5, 0.5);
                    var nCore = new Border
                    {
                        Margin = new Thickness(-3),
                        CornerRadius = new CornerRadius(po ? fxCorner + 3 : fxCorner + 6),
                        BorderThickness = new Thickness(po ? 3.5 : 3.0),
                        Background = Brushes.Transparent,
                        IsHitTestVisible = false,
                        Opacity = 0,
                        Visibility = Visibility.Collapsed
                    };
                    neonBorders[i] = nCore;
                    neonRots[i] = nRot;
                    host.Children.Add(nCore);

                    var etx = new ScaleTransform(1, 1);
                    var echo = new Border
                    {
                        Width = c.W,
                        Height = c.H,
                        IsHitTestVisible = false,
                        Opacity = 0,
                        Visibility = Visibility.Collapsed,
                        RenderTransformOrigin = new Point(0.5, 0.5),
                        RenderTransform = etx
                    };
                    echoHosts[i] = echo;
                    echoTx[i] = etx;
                    host.Children.Add(echo);
                }

                Canvas.SetLeft(host, curOx + c.X); Canvas.SetTop(host, curOy + c.Y);
                Panel.SetZIndex(host, 1 + i);

                scaleTx[i] = st;
                transTx[i] = tt;
                zCache[i] = 1 + i;
                hosts[c.It] = host;
                itemIdx[c.It] = i;
                hostList.Add(host);

                if (!c.It.IsSeparator)
                {
                    host.MouseRightButtonUp += (s, e) => { OpenMenu(c.It); e.Handled = true; };
                    host.MouseLeftButtonDown += (s, e) =>
                    {
                        if (!cfg.Locked && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; BeginMove(); return; }
                        pressed = host; dragItem = c.It; dragStart = e.GetPosition(root);
                        host.CaptureMouse();
                        e.Handled = true;
                    };
                    host.MouseMove += (s, e) =>
                    {
                        if (pressed != host || e.LeftButton != MouseButtonState.Pressed) return;
                        var p = e.GetPosition(root);
                        if (!dragging && !cfg.Locked && (Math.Abs(p.X - dragStart.X) > 5 || Math.Abs(p.Y - dragStart.Y) > 5)) StartDrag(host, idx, p);
                        if (dragging) UpdateDrag(p);
                    };
                    host.MouseLeftButtonUp += (s, e) =>
                    {
                        if (pressed != host) return;
                        pressed = null;
                        host.ReleaseMouseCapture();
                        if (dragging) EndDrag(e.GetPosition(root));
                        else if (new Rect(-8, -8, c.W + 16, c.H + 16).Contains(e.GetPosition(host)))
                        {
                            TriggerLaunch(idx);
                            Launcher.Run(c.It);
                        }
                    };
                    host.LostMouseCapture += (s, e) => { if (dragging && pressed == host) CancelDrag(); };
                }
                root.Children.Add(host);
            }

            labelText = new TextBlock
            {
                FontSize = 19, FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                MaxWidth = LabelW - 56, TextTrimming = TextTrimming.CharacterEllipsis
            };
            TextOptions.SetTextFormattingMode(labelText, TextFormattingMode.Display);
            TextOptions.SetTextHintingMode(labelText, TextHintingMode.Fixed);
            if (cfg.LabelFrame)
            {
                labelShadow = null;
                labelText.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
                var pill = new Border
                {
                    Child = labelText,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(14, 7, 14, 8),
                    UseLayoutRounding = true,
                    SnapsToDevicePixels = true
                };
                pill.SetResourceReference(Border.BackgroundProperty, "MenuBg");
                pill.SetResourceReference(Border.BorderBrushProperty, "Accent");
                var pillShadow = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Opacity = 0.85,
                    IsHitTestVisible = false,
                    Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.5, RenderingBias = RenderingBias.Performance }
                };
                pillShadow.SetResourceReference(Border.BackgroundProperty, "WinBg");
                var box = new Grid { UseLayoutRounding = true, SnapsToDevicePixels = true };
                box.Children.Add(pillShadow);
                box.Children.Add(pill);
                label = new Border { Child = box, UseLayoutRounding = true, SnapsToDevicePixels = true };
            }
            else
            {
                labelText.Foreground = Brushes.White;
                labelShadow = new TextBlock
                {
                    FontSize = 19, FontWeight = FontWeights.SemiBold,
                    FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                    MaxWidth = LabelW - 56, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Brushes.Black,
                    IsHitTestVisible = false,
                    Effect = new DropShadowEffect { BlurRadius = 7, ShadowDepth = 1, Opacity = 0.95, Color = Colors.Black, RenderingBias = RenderingBias.Performance }
                };
                TextOptions.SetTextFormattingMode(labelShadow, TextFormattingMode.Display);
                TextOptions.SetTextHintingMode(labelShadow, TextHintingMode.Fixed);
                var box = new Grid { UseLayoutRounding = true, SnapsToDevicePixels = true };
                box.Children.Add(labelShadow);
                box.Children.Add(labelText);
                label = new Border { Child = box, Padding = new Thickness(2), UseLayoutRounding = true, SnapsToDevicePixels = true };
            }

            double labelGrow = (Zoom() - 1) * cfg.IconSize / 2;
            labelTx = new TranslateTransform(0, 0);
            labelVisible = false;
            labelOpacity = 0;

            if (Horizontal)
            {
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.VerticalAlignment = cfg.LabelTop ? VerticalAlignment.Bottom : VerticalAlignment.Top;
                labelCross = Math.Round(cfg.LabelTop ? curOy - labelGrow - 8 - LabelH : curOy + contentH + labelGrow + 8);
            }
            else
            {
                label.VerticalAlignment = VerticalAlignment.Center;
                label.HorizontalAlignment = cfg.LabelRight ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                labelCross = Math.Round(cfg.LabelRight ? curOx + contentW + labelGrow + 12 : curOx - labelGrow - 12 - LabelW);
            }
            labelHost = new Grid { Width = LabelW, Height = LabelH, IsHitTestVisible = false, Opacity = 0, RenderTransform = labelTx };
            labelHost.Children.Add(label);
            Canvas.SetLeft(labelHost, Horizontal ? 0 : labelCross);
            Canvas.SetTop(labelHost, Horizontal ? labelCross : 0);
            Panel.SetZIndex(labelHost, 100000);
            root.Children.Add(labelHost);

            if (LabelsOn && count > 0)
            {
                if (Horizontal)
                {
                    double ry = Math.Max(0, labelCross - 12);
                    double rh = Math.Min(Height - ry, LabelH + 24);
                    labelBandRect = new Rect(0, ry, Width, Math.Max(0, rh));
                }
                else
                {
                    double rx = Math.Max(0, labelCross - 12);
                    double rw = Math.Min(Width - rx, LabelW + 24);
                    labelBandRect = new Rect(rx, 0, Math.Max(0, rw), Height);
                }
            }

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && !pausedForFullscreen)
            {
                applyingZ = true;
                try { SetWindowRgn(hwnd, IntPtr.Zero, false); }
                finally { applyingZ = false; }
                InvalidateVisual();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (gen == rebuildGen && IsLoaded && !pausedForFullscreen) UpdateRegion();
                }), DispatcherPriority.Loaded);
            }
        }

        public void PreviewLaunchEffect()
        {
            for (int i = 0; i < cells.Count; i++)
            {
                if (!cells[i].It.IsSeparator)
                {
                    TriggerLaunch(i);
                    return;
                }
            }
        }

        void TriggerLaunch(int i)
        {
            if (pausedForFullscreen || i < 0 || i >= cells.Count || cells[i].It.IsSeparator) return;
            ClearLaunchFx(i);
            string mode = cfg.LaunchEffect ?? (Posters ? "Neon" : "Press");
            if (mode == "None") return;

            var la = new LaunchAnim
            {
                Active = true,
                StartTicks = Stopwatch.GetTimestamp()
            };

            if (mode == "Bounce") { la.Bounce = true; la.Duration = 1.25; }
            else if (mode == "Glow") { la.Glow = true; la.Duration = 1.50; }
            else if (mode == "Ripple") { la.Ripple = true; la.Duration = 0.95; }
            else if (mode == "Press") { la.Press = true; la.Duration = 0.68; }
            else if (mode == "Neon") { la.Neon = true; la.Duration = 1.15; }
            else if (mode == "Echo") { la.Echo = true; la.Duration = 0.80; }
            else if (mode == "Pulse") { la.Pulse = true; la.Duration = 0.95; }
            else if (mode == "Flip") { la.Flip = true; la.Duration = 0.88; }
            else
            {
                if (Posters) { la.Glow = true; la.Ripple = true; la.Duration = 1.50; }
                else { la.Bounce = true; la.Ripple = true; la.Duration = 1.25; }
            }

            Color accent = GetAccentColor();
            if ((la.Glow || la.Pulse || la.Flip) && glowHosts[i] != null && glowCores[i] != null)
            {
                if (Posters)
                {
                    double glowSpread = Math.Clamp(cells[i].W * 0.16, 22, 32);
                    var gb = new SolidColorBrush(Color.FromArgb(235, accent.R, accent.G, accent.B));
                    gb.Freeze();
                    glowCores[i].Background = gb;
                    var eff = new DropShadowEffect { Color = accent, BlurRadius = glowSpread * 0.95, ShadowDepth = 0, Opacity = 1.0 };
                    eff.Freeze();
                    glowCores[i].Effect = eff;
                    if (glowHosts[i].CacheMode == null)
                    {
                        glowHosts[i].CacheMode = new BitmapCache { SnapsToDevicePixels = false };
                        contentEls.Add(glowHosts[i]);
                    }
                }
                else
                {
                    var gb = new RadialGradientBrush();
                    gb.GradientStops.Add(new GradientStop(Color.FromArgb(220, accent.R, accent.G, accent.B), 0.25));
                    gb.GradientStops.Add(new GradientStop(Color.FromArgb(125, accent.R, accent.G, accent.B), 0.60));
                    gb.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.0));
                    gb.Freeze();
                    glowCores[i].Background = gb;
                    glowCores[i].Effect = null;
                }
                glowHosts[i].Visibility = Visibility.Visible;
            }
            if (la.Flip && flipBacks[i] != null)
            {
                var ab = new SolidColorBrush(accent);
                ab.Freeze();
                flipBacks[i].BorderBrush = ab;
                var innerAb = new SolidColorBrush(Color.FromArgb(95, accent.R, accent.G, accent.B));
                innerAb.Freeze();
                var diaFill = new SolidColorBrush(Color.FromArgb(55, accent.R, accent.G, accent.B));
                diaFill.Freeze();
                double w = cells[i].W;
                double rad = Math.Max(6, w * 0.05);
                var dia = new Border
                {
                    Width = w * 0.26,
                    Height = w * 0.26,
                    CornerRadius = new CornerRadius(Math.Max(4, w * 0.04)),
                    BorderThickness = new Thickness(2.5),
                    BorderBrush = ab,
                    Background = diaFill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new RotateTransform(45)
                };
                var inner = new Border
                {
                    Margin = new Thickness(10),
                    CornerRadius = new CornerRadius(rad),
                    BorderThickness = new Thickness(1),
                    BorderBrush = innerAb,
                    Child = dia
                };
                flipBacks[i].Child = inner;
            }
            if (la.Ripple && ring1Borders[i] != null && ring2Borders[i] != null)
            {
                var rb = new SolidColorBrush(accent);
                rb.Freeze();
                ring1Borders[i].BorderBrush = rb;
                ring2Borders[i].BorderBrush = rb;
                ring1Borders[i].Visibility = Visibility.Visible;
                ring2Borders[i].Visibility = Visibility.Visible;
            }
            if (la.Neon && neonBorders[i] != null && neonRots[i] != null)
            {
                var nb = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 0),
                    RelativeTransform = neonRots[i]
                };
                nb.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0.00));
                nb.GradientStops.Add(new GradientStop(Color.FromArgb(45, accent.R, accent.G, accent.B), 0.32));
                nb.GradientStops.Add(new GradientStop(accent, 0.46));
                nb.GradientStops.Add(new GradientStop(Colors.White, 0.50));
                nb.GradientStops.Add(new GradientStop(accent, 0.54));
                nb.GradientStops.Add(new GradientStop(Color.FromArgb(45, accent.R, accent.G, accent.B), 0.68));
                nb.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.00));
                neonBorders[i].BorderBrush = nb;
                var neff = new DropShadowEffect { Color = accent, BlurRadius = 14, ShadowDepth = 0, Opacity = 1.0 };
                neff.Freeze();
                neonBorders[i].Effect = neff;
                neonBorders[i].Visibility = Visibility.Visible;
            }
            if (la.Echo && echoHosts[i] != null && echoSources[i] != null)
            {
                if (echoHosts[i].Background == null)
                    echoHosts[i].Background = new VisualBrush(echoSources[i]) { Stretch = Stretch.Uniform };
                echoHosts[i].Visibility = Visibility.Visible;
            }

            launches[i] = la;
            Memory.Touch();
            UpdateRegion();
            StartLoop();
        }

        void ClearLaunchFx(int i)
        {
            launches[i].Active = false;
            if (i < transTx.Length && transTx[i] != null) transTx[i].Y = 0;
            if (i < contentRawEls.Length && contentRawEls[i] != null) contentRawEls[i].Visibility = Visibility.Visible;
            if (i < flipBacks.Length && flipBacks[i] != null)
            {
                flipBacks[i].Opacity = 0;
                flipBacks[i].Visibility = Visibility.Collapsed;
                flipBacks[i].Child = null;
            }
            if (i < glowHosts.Length && glowHosts[i] != null)
            {
                glowHosts[i].Opacity = 0;
                glowHosts[i].Visibility = Visibility.Collapsed;
                glowHosts[i].CacheMode = null;
            }
            if (i < glowCores.Length && glowCores[i] != null)
            {
                glowCores[i].Effect = null;
                glowCores[i].Background = null;
            }
            if (i < ring1Borders.Length && ring1Borders[i] != null)
            {
                ring1Borders[i].Opacity = 0;
                ring1Borders[i].Visibility = Visibility.Collapsed;
            }
            if (i < ring2Borders.Length && ring2Borders[i] != null)
            {
                ring2Borders[i].Opacity = 0;
                ring2Borders[i].Visibility = Visibility.Collapsed;
            }
            if (i < neonBorders.Length && neonBorders[i] != null)
            {
                neonBorders[i].Opacity = 0;
                neonBorders[i].Visibility = Visibility.Collapsed;
                neonBorders[i].Effect = null;
                neonBorders[i].BorderBrush = null;
            }
            if (i < echoHosts.Length && echoHosts[i] != null)
            {
                echoHosts[i].Opacity = 0;
                echoHosts[i].Visibility = Visibility.Collapsed;
                echoHosts[i].Background = null;
            }
        }

        void OnRootMouseMove(object sender, MouseEventArgs e)
        {
            if (movingDock)
            {
                if (e.LeftButton != MouseButtonState.Pressed) { EndMove(); return; }
                var cp = System.Windows.Forms.Cursor.Position;
                double dpi = Dpi;
                var curDip = ToDip(new Point(cp.X, cp.Y));
                if (Math.Abs(dpi - moveDpi) > 0.01)
                {
                    moveDpi = dpi;
                    moveLastCursorDip = curDip;
                    dispX = cfg.X;
                    dispY = cfg.Y;
                    return;
                }
                double dx = curDip.X - moveLastCursorDip.X;
                double dy = curDip.Y - moveLastCursorDip.Y;
                moveLastCursorDip = curDip;
                if (Math.Abs(dx) > 0.01 || Math.Abs(dy) > 0.01)
                {
                    var wa = WorkAreaDip(System.Windows.Forms.Screen.FromPoint(cp));
                    double minX = wa.Left + ZoneMargin, maxX = wa.Right - contentW - ZoneMargin;
                    double minY = wa.Top + ZoneMargin, maxY = wa.Bottom - contentH - ZoneMargin;
                    dispX = maxX >= minX ? Math.Clamp(dispX + dx, minX, maxX) : minX;
                    dispY = maxY >= minY ? Math.Clamp(dispY + dy, minY, maxY) : minY;
                    cfg.X = dispX;
                    cfg.Y = dispY;
                    ApplyWindowPos();
                }
                return;
            }

            if (cells.Count == 0 || dragging || pressed != null) return;
            var p = e.GetPosition(root);

            if (Posters)
            {
                int hit = -1;
                for (int i = 0; i < cells.Count; i++)
                {
                    var c = cells[i];
                    if (p.X >= curOx + c.X && p.X <= curOx + c.X + c.W &&
                        p.Y >= curOy + c.Y && p.Y <= curOy + c.Y + c.H)
                    { hit = i; break; }
                }
                if (hit != hoverIdx)
                {
                    hoverIdx = hit;
                    if (hit >= 0)
                    {
                        Memory.Touch();
                        if (!hoverActive) { hoverActive = true; UpdateRegion(); }
                    }
                    else
                    {
                        hoverActive = false;
                    }
                    StartLoop();
                }
                return;
            }

            double S = cfg.IconSize;
            double crossGrow = (Zoom() - 1) * S / 2 + 6;
            double mainPos = Horizontal ? (p.X - curOx) : (p.Y - curOy);
            double crossPos = Horizontal ? (p.Y - curOy) : (p.X - curOx);
            double mainMax = Horizontal ? contentW : contentH;

            if (crossPos < -crossGrow || crossPos > S + crossGrow || mainPos < -crossGrow || mainPos > mainMax + crossGrow)
            {
                ClearHover();
                return;
            }

            Memory.Touch();
            int best = -1;
            double bestD = double.MaxValue;
            for (int i = 0; i < cells.Count; i++)
            {
                if (cells[i].It.IsSeparator) continue;
                double d = Math.Abs(mainPos - baseCenter[i]);
                if (d < bestD) { bestD = d; best = i; }
            }
            if (best >= 0 && bestD > S * 0.5 + Gap + 4) best = -1;
            if (best < 0)
            {
                ClearHover();
                return;
            }

            bool needRegion = !hoverActive;
            hoverActive = true;
            if (best != hoverIdx)
            {
                hoverIdx = best;
                ShowLabel(best);
            }
            if (needRegion) UpdateRegion();
            StartLoop();
        }

        void OnRootMouseLeave(object sender, MouseEventArgs e) => ClearHover();

        void ClearHover()
        {
            if (!hoverActive && hoverIdx < 0) return;
            hoverIdx = -1;
            hoverActive = false;
            HideLabel();
            StartLoop();
        }

        BitmapSource ShadowFor(double w, double h, double rad)
        {
            double dpi = Dpi;
            string key = $"{w:0.##}|{h:0.##}|{rad:0.##}|{dpi:0.##}";
            if (shadowCache.Key == key) return shadowCache.Img;
            double tw = w + 2 * ShadowMargin, th = h + 2 * ShadowMargin;
            var scene = new Grid { Width = tw, Height = th };
            scene.Children.Add(new Border
            {
                Width = w - 6, Height = h - 6, CornerRadius = new CornerRadius(rad), Background = Brushes.Black,
                Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 3, Opacity = 0.55, Color = Colors.Black }
            });
            scene.Measure(new Size(tw, th));
            scene.Arrange(new Rect(0, 0, tw, th));
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(tw * dpi), (int)Math.Ceiling(th * dpi), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
            rtb.Render(scene);
            rtb.Freeze();
            shadowCache = (key, rtb);
            return rtb;
        }

        FrameworkElement MakePoster(DockItem it, double w, double h)
        {
            double rad = Math.Max(8, w * 0.07);
            var g = new Grid { Width = w, Height = h };
            var shadow = new Image
            {
                Source = ShadowFor(w, h, rad),
                Width = w + 2 * ShadowMargin, Height = h + 2 * ShadowMargin,
                Stretch = Stretch.Fill, Margin = new Thickness(-ShadowMargin), IsHitTestVisible = false
            };
            var pic = new Border { CornerRadius = new CornerRadius(rad) };
            RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.Fant);
            var bmp = LoadBmp(it.PosterPath, PosterPixels());
            if (bmp != null)
            {
                var ib = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(ib, BitmapScalingMode.Fant);
                ib.Freeze();
                pic.Background = ib;
            }
            else
            {
                pic.Background = new LinearGradientBrush(Color.FromRgb(0x2A, 0x2D, 0x45), Color.FromRgb(0x12, 0x13, 0x1E), 90);
                var t = UI.T(it.Name, Math.Max(12, w * 0.11), false, true);
                t.TextAlignment = TextAlignment.Center;
                t.VerticalAlignment = VerticalAlignment.Center;
                t.Margin = new Thickness(10);
                pic.Child = t;
            }
            g.Children.Add(shadow);
            g.Children.Add(pic);
            return g;
        }

        static int NaturalWidth(string p)
        {
            try
            {
                using var fs = File.OpenRead(p);
                return BitmapFrame.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).PixelWidth;
            }
            catch { return int.MaxValue; }
        }

        static BitmapImage LoadBmp(string p, int decodeWidth)
        {
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) return null;
            try
            {
                string key = decodeWidth + "|" + File.GetLastWriteTimeUtc(p).Ticks + "|" + new FileInfo(p).Length;
                if (bmpCache.TryGetValue(p, out var hit) && hit.Key == key) return hit.Bmp;
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                b.DecodePixelWidth = Math.Min(decodeWidth, NaturalWidth(p));
                b.UriSource = new Uri(p);
                b.EndInit();
                b.Freeze();
                bmpCache[p] = (key, b);
                return b;
            }
            catch { return null; }
        }

        void StartLoop()
        {
            if (looping || pausedForFullscreen || isClosed || !IsVisible || cells.Count == 0) return;
            looping = true;
            lastTicks = Stopwatch.GetTimestamp();
            lastRt = TimeSpan.MinValue;
            CompositionTarget.Rendering += OnFrame;
        }

        void StopLoop()
        {
            if (!looping) return;
            looping = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        static bool StepSpring(ref double val, ref double vel, double target, double omega, double dt)
        {
            double d = val - target;
            if (Math.Abs(d) < 0.0005 && Math.Abs(vel) < 0.002)
            {
                val = target;
                vel = 0;
                return false;
            }
            double n = vel + omega * d;
            double exp = Math.Exp(-omega * dt);
            val = target + (d + n * dt) * exp;
            vel = (vel - omega * n * dt) * exp;
            return true;
        }

        void OnFrame(object sender, EventArgs e)
        {
            if (pausedForFullscreen || isClosed || !IsVisible) { StopLoop(); return; }
            var rt = ((RenderingEventArgs)e).RenderingTime;
            if (rt == lastRt) return;
            lastRt = rt;

            long now = Stopwatch.GetTimestamp();
            double dt = (double)(now - lastTicks) / Stopwatch.Frequency;
            lastTicks = now;
            if (dt <= 0) return;
            if (dt > 0.05) dt = 0.05;

            bool moving = false;
            double zoom = Zoom();
            double omega = Posters ? 26.0 : 32.0;

            for (int i = 0; i < cur.Length; i++)
            {
                double target = (i == hoverIdx && !cells[i].It.IsSeparator) ? zoom : 1.0;
                moving |= StepSpring(ref cur[i], ref vel[i], target, omega, dt);

                ref var la = ref launches[i];
                double scaleMultX = 1.0, scaleMultY = 1.0, bounceY = 0;

                if (la.Active)
                {
                    double elapsed = (double)(now - la.StartTicks) / Stopwatch.Frequency;
                    if (elapsed >= la.Duration)
                    {
                        ClearLaunchFx(i);
                    }
                    else
                    {
                        moving = true;
                        if (la.Bounce)
                        {
                            double bp = Math.Min(1.0, elapsed / 1.25);
                            double h = Math.Abs(Math.Sin(bp * Math.PI * 3.0)) * (1.0 - bp * 0.65);
                            bounceY = -h * (Posters ? 16.0 : 22.0);
                        }
                        if (la.Glow && glowHosts[i] != null)
                        {
                            double gp = Math.Min(1.0, elapsed / 1.50);
                            double pulse = 0.5 - 0.5 * Math.Cos(gp * Math.PI * 4.0);
                            double fade = 1.0 - gp * gp;
                            glowHosts[i].Opacity = (0.45 + 0.55 * pulse) * fade;
                            double gs = 1.0 + (Posters ? 0.06 : 0.14) * pulse;
                            glowTx[i].ScaleX = gs;
                            glowTx[i].ScaleY = gs;
                        }
                        if (la.Ripple && ring1Borders[i] != null && ring2Borders[i] != null)
                        {
                            double rStart = Posters ? 0.92 : 0.82;
                            double r1Span = Posters ? 0.34 : 0.66;
                            double r2Span = Posters ? 0.28 : 0.58;

                            double rp1 = Math.Min(1.0, elapsed / 0.85);
                            double e1 = 1.0 - Math.Pow(1.0 - rp1, 3.0);
                            double s1 = rStart + r1Span * e1;
                            ring1Tx[i].ScaleX = s1; ring1Tx[i].ScaleY = s1;
                            ring1Borders[i].Opacity = (1.0 - rp1) * 0.95;

                            double rp2 = Math.Clamp((elapsed - 0.14) / 0.81, 0.0, 1.0);
                            double e2 = 1.0 - Math.Pow(1.0 - rp2, 3.0);
                            double s2 = rStart + r2Span * e2;
                            ring2Tx[i].ScaleX = s2; ring2Tx[i].ScaleY = s2;
                            ring2Borders[i].Opacity = elapsed > 0.14 ? (1.0 - rp2) * 0.72 : 0;
                        }
                        if (la.Press)
                        {
                            double depth = Posters ? 0.12 : 0.16;
                            double offset;
                            if (elapsed < 0.12)
                                offset = -depth * Math.Sin((elapsed / 0.12) * (Math.PI * 0.5));
                            else
                            {
                                double u = Math.Min(1.0, (elapsed - 0.12) / 0.56);
                                offset = -depth * Math.Exp(-u * 3.8) * Math.Cos(u * Math.PI * 2.5) * (1.0 - u);
                            }
                            scaleMultX = scaleMultY = 1.0 + offset;
                        }
                        if (la.Neon && neonBorders[i] != null && neonRots[i] != null)
                        {
                            double np = Math.Min(1.0, elapsed / 1.15);
                            neonRots[i].Angle = -45.0 + 405.0 * np;
                            double fadeIn = Math.Min(1.0, elapsed / 0.12);
                            double fadeOut = Math.Clamp((1.15 - elapsed) / 0.28, 0.0, 1.0);
                            neonBorders[i].Opacity = fadeIn * fadeOut;
                        }
                        if (la.Echo && echoHosts[i] != null)
                        {
                            double ep = Math.Min(1.0, elapsed / 0.80);
                            double ee = 1.0 - Math.Pow(1.0 - ep, 3.0);
                            double es = 1.0 + (Posters ? 0.28 : 0.52) * ee;
                            echoTx[i].ScaleX = es;
                            echoTx[i].ScaleY = es;
                            echoHosts[i].Opacity = 0.72 * (1.0 - ep) * (1.0 - ep * 0.35);
                        }
                        if (la.Pulse)
                        {
                            double beat = 0;
                            if (elapsed < 0.30)
                                beat = Math.Sin((elapsed / 0.30) * Math.PI);
                            else if (elapsed >= 0.32 && elapsed < 0.68)
                                beat = Math.Sin(((elapsed - 0.32) / 0.36) * Math.PI) * 0.74;
                            double amp = Posters ? 0.11 : 0.18;
                            scaleMultX = scaleMultY = 1.0 + amp * beat;
                            if (glowHosts[i] != null)
                            {
                                double tail = elapsed >= 0.68 ? Math.Max(0, 1.0 - (elapsed - 0.68) / 0.27) * 0.35 : 0;
                                glowHosts[i].Opacity = Math.Min(1.0, beat * 0.95 + tail);
                                double gs = 1.0 + (Posters ? 0.05 : 0.10) * beat;
                                glowTx[i].ScaleX = gs; glowTx[i].ScaleY = gs;
                            }
                        }
                        if (la.Flip)
                        {
                            double fp = Math.Min(1.0, elapsed / 0.88);
                            double ease = fp < 0.5 ? 4.0 * fp * fp * fp : 1.0 - Math.Pow(-2.0 * fp + 2.0, 3.0) / 2.0;
                            double cos = Math.Cos(ease * Math.PI * 2.0);
                            if (Posters && flipBacks[i] != null && contentRawEls[i] != null)
                            {
                                if (cos >= 0)
                                {
                                    contentRawEls[i].Visibility = Visibility.Visible;
                                    flipBacks[i].Visibility = Visibility.Collapsed;
                                    scaleMultX = Math.Max(0.02, cos);
                                }
                                else
                                {
                                    contentRawEls[i].Visibility = Visibility.Hidden;
                                    flipBacks[i].Visibility = Visibility.Visible;
                                    flipBacks[i].Opacity = 1;
                                    scaleMultX = Math.Max(0.02, -cos);
                                }
                            }
                            else
                            {
                                scaleMultX = Math.Abs(cos) < 0.02 ? (cos >= 0 ? 0.02 : -0.02) : cos;
                            }
                            if (glowHosts[i] != null)
                            {
                                glowHosts[i].Opacity = 0.60 * Math.Sin(fp * Math.PI);
                            }
                        }
                    }
                }

                scaleTx[i].ScaleX = cur[i] * scaleMultX;
                scaleTx[i].ScaleY = cur[i] * scaleMultY;

                if (dragAnimating)
                {
                    double dragOmega = Posters ? 24.0 : 28.0;
                    bool mx = StepSpring(ref dragOffX[i], ref dragVelX[i], dragTgtX[i], dragOmega, dt);
                    bool my = StepSpring(ref dragOffY[i], ref dragVelY[i], dragTgtY[i], dragOmega, dt);
                    if (Math.Abs(dragOffX[i] - dragTgtX[i]) < 0.05 && Math.Abs(dragVelX[i]) < 0.5)
                    { dragOffX[i] = dragTgtX[i]; dragVelX[i] = 0; mx = false; }
                    if (Math.Abs(dragOffY[i] - dragTgtY[i]) < 0.05 && Math.Abs(dragVelY[i]) < 0.5)
                    { dragOffY[i] = dragTgtY[i]; dragVelY[i] = 0; my = false; }
                    moving |= mx | my;
                }
                if (transTx[i] != null)
                {
                    transTx[i].X = dragOffX[i];
                    transTx[i].Y = dragOffY[i] + bounceY;
                }

                int z = (la.Active || i == hoverIdx) ? 2000 : cur[i] > 1.002 ? 500 + i : 1 + i;
                if (zCache[i] != z) { zCache[i] = z; Panel.SetZIndex(hostList[i], z); }
            }

            if (LabelsOn && labelHost != null && labelTx != null)
            {
                double opTarget = labelVisible ? 1.0 : 0.0;
                if (Math.Abs(labelOpacity - opTarget) > 0.001)
                {
                    double rate = labelVisible ? dt / 0.075 : dt / 0.065;
                    labelOpacity = labelVisible
                        ? Math.Min(1.0, labelOpacity + rate)
                        : Math.Max(0.0, labelOpacity - rate);
                    labelHost.Opacity = labelOpacity;
                    moving = true;
                }
                else if (labelHost.Opacity != opTarget)
                {
                    labelOpacity = opTarget;
                    labelHost.Opacity = opTarget;
                }
            }

            if (!moving)
            {
                if (!dragging) dragAnimating = false;
                StopLoop();
                if (!hoverActive && hoverIdx < 0 && !AnyLaunching())
                {
                    UpdateRegion();
                }
            }
        }

        void Place()
        {
            for (int i = 0; i < hostList.Count; i++)
            {
                double s = cur[i];
                scaleTx[i].ScaleX = s;
                scaleTx[i].ScaleY = s;
                transTx[i].X = dragOffX[i];
                transTx[i].Y = dragOffY[i];
                int z = i == hoverIdx ? 2000 : s > 1.002 ? 500 + i : 1 + i;
                if (zCache[i] != z) { zCache[i] = z; Panel.SetZIndex(hostList[i], z); }
            }
        }

        void ShowLabel(int i)
        {
            if (!LabelsOn || labelHost == null || labelTx == null) return;
            string txt = cells[i].It.Name;
            if (labelText.Text != txt)
            {
                labelText.Text = txt;
                if (labelShadow != null) labelShadow.Text = txt;
            }
            var c = cells[i];
            double center = Horizontal ? (curOx + c.X + c.W / 2) : (curOy + c.Y + c.H / 2);
            double pos = Math.Round(center - (Horizontal ? LabelW : LabelH) / 2);
            if (Horizontal) labelTx.X = pos;
            else labelTx.Y = pos;
            labelVisible = true;
        }

        void HideLabel()
        {
            labelVisible = false;
        }

        void ResetLabel()
        {
            labelVisible = false;
            labelOpacity = 0;
            if (labelHost != null) labelHost.Opacity = 0;
        }

        void ResetDragOffsets()
        {
            dragAnimating = false;
            dragSlots = null;
            for (int i = 0; i < dragOffX.Length; i++)
            {
                dragOffX[i] = 0; dragOffY[i] = 0;
                dragVelX[i] = 0; dragVelY[i] = 0;
                dragTgtX[i] = 0; dragTgtY[i] = 0;
            }
        }

        void BeginMove()
        {
            if (cfg.Locked || movingDock) return;
            hoverIdx = -1;
            hoverActive = false;
            ResetLabel();
            for (int i = 0; i < cur.Length; i++)
            {
                cur[i] = 1; vel[i] = 0;
                ClearLaunchFx(i);
            }
            StopLoop();
            Place();
            UpdateRegion();

            if (!root.CaptureMouse()) return;
            movingDock = true;
            Memory.Touch();
            var cp = System.Windows.Forms.Cursor.Position;
            moveLastCursorDip = ToDip(new Point(cp.X, cp.Y));
            moveDpi = Dpi;
            dispX = cfg.X;
            dispY = cfg.Y;
        }

        void EndMove()
        {
            if (!movingDock) return;
            movingDock = false;
            if (root.IsMouseCaptured) root.ReleaseMouseCapture();
            cfg.X = dispX;
            cfg.Y = dispY;
            var cp = System.Windows.Forms.Cursor.Position;
            ClampToScreen(false, System.Windows.Forms.Screen.FromPoint(cp));
            app.Save();
        }

        void StartDrag(Grid host, int idx, Point p)
        {
            if (cfg.Locked) return;
            Memory.Touch();
            dragging = true;
            hoverIdx = -1;
            hoverActive = false;
            ResetLabel();

            ResetDragOffsets();
            for (int i = 0; i < cur.Length; i++)
            {
                cur[i] = 1; vel[i] = 0;
                ClearLaunchFx(i);
            }
            StopLoop();
            Place();
            UpdateRegion();

            host.Opacity = 0.25;
            var c = cells[idx];
            dragBase = Visible(cfg.Items);
            dragOrder = new List<DockItem>(dragBase);
            dragSlots = Compute(dragBase).Cells;
            dragOrigIdx = dragBase.IndexOf(c.It);
            dragIdx = dragOrigIdx;
            if (!c.It.IsSeparator)
            {
                FrameworkElement g;
                if (Posters) g = MakePoster(c.It, c.W * 1.08, c.H * 1.08);
                else
                {
                    var img = new Image { Source = IconLoader.Get(c.It.Path, IconPixels()), Width = c.W * 1.1, Height = c.H * 1.1 };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Fant);
                    g = img;
                }
                ghost = new DragGhost(g, g.Width, g.Height);
                ghost.Show();
                MoveGhost(p);
            }
        }

        void MoveGhost(Point p)
        {
            if (ghost == null) return;
            var sp = root.PointToScreen(p);
            var d = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(sp);
            ghost.Left = d.X - ghost.Width / 2;
            ghost.Top = d.Y - ghost.Height / 2;
        }

        void UpdateDrag(Point p)
        {
            MoveGhost(p);
            bool inside = zoneRect.Contains(p);
            if (ghost != null) ghost.Opacity = inside ? 1 : 0.7;
            if (!inside || dragSlots == null) return;

            int best = -1; double bd = double.MaxValue;
            for (int i = 0; i < dragSlots.Count; i++)
            {
                var c = dragSlots[i];
                double dx = curOx + c.X + c.W / 2 - p.X, dy = curOy + c.Y + c.H / 2 - p.Y;
                double dd = dx * dx + dy * dy;
                if (dd < bd) { bd = dd; best = i; }
            }
            if (best < 0 || best == dragIdx) return;
            dragIdx = best;

            var order = new List<DockItem>(dragBase);
            if (Posters)
            {
                var tmp = order[dragOrigIdx]; order[dragOrigIdx] = order[best]; order[best] = tmp;
            }
            else
            {
                order.RemoveAt(dragOrigIdx); order.Insert(best, dragItem);
            }
            dragOrder = order;
            foreach (var c in Compute(order).Cells)
            {
                if (itemIdx.TryGetValue(c.It, out int ci))
                {
                    dragTgtX[ci] = c.X - cells[ci].X;
                    dragTgtY[ci] = c.Y - cells[ci].Y;
                }
            }
            dragAnimating = true;
            StartLoop();
        }

        void EndDrag(Point p)
        {
            dragging = false;
            ResetDragOffsets();
            var sp = root.PointToScreen(p);
            ghost?.Close(); ghost = null;
            var it = dragItem; dragItem = null;

            if (zoneRect.Contains(p))
            {
                if (Posters)
                {
                    if (dragIdx != dragOrigIdx)
                    {
                        var other = dragBase[dragIdx];
                        int ia = cfg.Items.IndexOf(it), ib = cfg.Items.IndexOf(other);
                        if (ia >= 0 && ib >= 0) { cfg.Items[ia] = other; cfg.Items[ib] = it; }
                    }
                }
                else
                {
                    int ti = dragOrder.IndexOf(it);
                    var next = ti + 1 < dragOrder.Count ? dragOrder[ti + 1] : null;
                    cfg.Items.Remove(it);
                    int idx = next == null ? cfg.Items.Count : cfg.Items.IndexOf(next);
                    cfg.Items.Insert(idx, it);
                }
            }
            else if (Native.IsDesktopAt((int)sp.X, (int)sp.Y, new WindowInteropHelper(this).Handle))
            {
                var dropDip = ToDip(sp);
                if (app.RemoveItem(cfg, it))
                    PlayReturnEffect(it, dropDip);
            }
            app.Save();
            Rebuild();
        }

        Point ToDip(Point screenPx)
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
                return src.CompositionTarget.TransformFromDevice.Transform(screenPx);
            double dpi = Dpi;
            return new Point(screenPx.X / dpi, screenPx.Y / dpi);
        }

        public void PreviewReturnEffect()
        {
            var sample = cells.FirstOrDefault(x => !x.It.IsSeparator);
            Point pt = sample != null
                ? new Point(curOx + sample.X + sample.W / 2, curOy + sample.Y + sample.H / 2)
                : new Point(curOx + contentW / 2, curOy + contentH / 2);
            Point dip = PresentationSource.FromVisual(this) != null
                ? ToDip(root.PointToScreen(pt))
                : new Point(cfg.X + contentW / 2, cfg.Y + contentH / 2);
            var wa = WorkAreaDip(CurrentScreen());
            dip = new Point(
                Math.Clamp(dip.X, wa.Left + 110, Math.Max(wa.Left + 110, wa.Right - 110)),
                Math.Clamp(dip.Y, wa.Top + 110, Math.Max(wa.Top + 110, wa.Bottom - 110)));
            PlayReturnEffect(sample?.It, dip);
        }

        void PlayReturnEffect(DockItem it, Point dropDip)
        {
            ImageSource thumb = null;
            if (it != null && !it.IsSeparator)
            {
                if (Posters) thumb = LoadBmp(it.PosterPath, 160);
                if (thumb == null) thumb = IconLoader.Get(it.Path, Math.Max(48, cfg.IconSize));
            }
            double sz = Posters ? Math.Clamp(cfg.PosterWidth * 0.45, 42, 72) : Math.Clamp(cfg.IconSize, 40, 72);
            ReturnEffectOverlay.Play(dropDip, thumb, sz, Posters, GetAccentColor());
        }

        void CancelDrag()
        {
            dragging = false; pressed = null; dragItem = null;
            ResetDragOffsets();
            ghost?.Close(); ghost = null;
            Rebuild();
        }

        void OnDragOver(object s, DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent(DataFormats.FileDrop) || ShellDrop.Has(e.Data);
            e.Effects = ok ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        }

        void OnDrop(object s, DragEventArgs e)
        {
            string[] files = null;
            List<(string Parse, string Name)> shell = null;
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) files = (string[])e.Data.GetData(DataFormats.FileDrop);
            else if (ShellDrop.Has(e.Data)) shell = ShellDrop.Read(e.Data);
            e.Handled = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (files != null) AddPaths(files);
                else if (shell != null && shell.Count > 0) AddShell(shell, false);
            }), DispatcherPriority.Background);
        }

        void AddShell(IEnumerable<(string Parse, string Name)> items, bool hide)
        {
            foreach (var (parse, name) in items)
            {
                if (parse.Length > 1 && parse[1] == ':' && parse[0] != ':') { AddPaths(new[] { parse }); continue; }
                app.AddShellItem(cfg, parse, name, hide);
            }
            Rebuild();
        }

        void AddPaths(IEnumerable<string> paths)
        {
            var added = paths.Select(p => app.AddPath(cfg, p)).ToList();
            Rebuild();
            if (Posters) _ = ResolvePosters(added);
        }

        void SafeRebuild() { if (!dragging && !movingDock && IsLoaded) Rebuild(); }

        async Task ResolvePosters(IEnumerable<DockItem> items)
        {
            bool changed = false;
            foreach (var it in items.Where(i => !i.Path.StartsWith("::{")).ToList())
                changed |= await PosterService.ResolveAsync(it);
            if (changed) { app.Save(); SafeRebuild(); }
        }

        public void ResolveMissingPosters()
        {
            if (!Posters) return;
            _ = ResolvePosters(cfg.Items.Where(i => !i.IsSeparator && (string.IsNullOrEmpty(i.PosterPath) || !File.Exists(i.PosterPath))));
        }

        void PickFiles()
        {
            var d = new OpenFileDialog
            {
                Multiselect = true,
                Title = Posters ? Loc.T("Избери игри", "Choose games") : Loc.T("Избери програми или файлове", "Choose programs or files"),
                Filter = Posters ? Loc.T("Игри (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url|Всички файлове|*.*", "Games (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url|All files|*.*") : Loc.T("Всички файлове|*.*", "All files|*.*")
            };
            if (d.ShowDialog() == true) AddPaths(d.FileNames);
        }

        void PickPoster(DockItem it)
        {
            var d = new OpenFileDialog { Title = Loc.T("Избери постер", "Choose a poster"), Filter = Loc.T("Изображения|*.jpg;*.jpeg;*.png;*.webp;*.bmp", "Images|*.jpg;*.jpeg;*.png;*.webp;*.bmp") };
            if (d.ShowDialog() != true) return;
            try
            {
                Directory.CreateDirectory(PosterService.Dir);
                var dst = System.IO.Path.Combine(PosterService.Dir, it.Id + System.IO.Path.GetExtension(d.FileName));
                File.Copy(d.FileName, dst, true);
                it.PosterPath = dst;
                app.Save();
                Rebuild();
            }
            catch (Exception ex) { MessageWindow.Info(Loc.T("Грешка", "Error"), ex.Message); }
        }

        void RenameItem(DockItem it)
        {
            var n = PromptWindow.Ask(Loc.T("Преименуване", "Rename"), it.Name);
            if (string.IsNullOrWhiteSpace(n)) return;
            it.Name = n.Trim();
            app.Save();
            Rebuild();
        }

        void OpenMenu(DockItem it)
        {
            Memory.Touch();
            var m = BuildMenu(it);
            m.PlacementTarget = root;
            m.Placement = PlacementMode.MousePoint;
            m.IsOpen = true;
        }

        static string ShellIcon(string guid)
        {
            var g = guid?.ToUpperInvariant();
            if (g == "{645FF040-5081-101B-9F08-00AA002F954E}") return "trash";
            if (g == "{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}") return "sliders";
            if (g == "{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}") return "globe";
            if (g == "{59031A47-3F72-44A7-89C5-5595FE6B30EE}") return "user";
            return "monitor";
        }

        ContextMenu BuildMenu(DockItem it)
        {
            var m = new ContextMenu();
            if (it != null)
            {
                if (!it.IsSeparator)
                {
                    if (!Posters)
                        m.Items.Add(UI.Mi(Loc.T("Преименувай…", "Rename…"), () => RenameItem(it), false, "edit"));
                    else
                    {
                        m.Items.Add(UI.Mi(Loc.T("Смени постера…", "Change poster…"), () => PickPoster(it), false, "image"));
                        m.Items.Add(UI.Mi(Loc.T("Намери постера автоматично", "Find poster automatically"), () => { _ = ResolvePosters(new[] { it }); }, false, "sparkles"));
                    }
                }

                m.Items.Add(UI.Mi(
                    Loc.T("Премахни от дока", "Remove from dock"),
                    () =>
                    {
                        Point? spotDip = null;
                        var cell = cells.FirstOrDefault(x => x.It == it);
                        if (cell != null && PresentationSource.FromVisual(this) != null)
                            spotDip = ToDip(root.PointToScreen(new Point(curOx + cell.X + cell.W / 2, curOy + cell.Y + cell.H / 2)));
                        if (app.RemoveItem(cfg, it))
                        {
                            if (spotDip is Point sd) PlayReturnEffect(it, sd);
                            Rebuild();
                        }
                    }, false, "remove"));
                m.Items.Add(new Separator());
            }

            m.Items.Add(UI.Mi(Posters ? Loc.T("Добави игра…", "Add game…") : Loc.T("Добави икона / файл…", "Add icon / file…"), PickFiles, false, Posters ? "gamepad" : "file-plus"));
            if (!Posters)
            {
                m.Items.Add(UI.Mi(Loc.T("Добави папка…", "Add folder…"), () =>
                {
                    var f = new OpenFolderDialog();
                    if (f.ShowDialog() == true) AddPaths(new[] { f.FolderName });
                }, false, "folder-plus"));
                var sys = UI.Sub(Loc.T("Добави системна икона", "Add system icon"), "monitor");
                foreach (var k in ShellItems.Known)
                {
                    var guid = k.Guid;
                    sys.Items.Add(UI.Mi(ShellItems.Title(guid), () => AddShell(new[] { ("::" + guid, ShellItems.Title(guid)) }, false), false, ShellIcon(guid)));
                }
                m.Items.Add(sys);
                m.Items.Add(UI.Mi(Loc.T("Добави разделител", "Add separator"), () =>
                {
                    cfg.Items.Add(new DockItem { IsSeparator = true, Name = "—" });
                    app.Save(); Rebuild();
                }, false, "separator"));
            }
            m.Items.Add(new Separator());

            var orient = UI.Sub(Loc.T("Ориентация", "Orientation"), "orientation");
            orient.Items.Add(UI.Mi(Loc.T("Вертикална", "Vertical"), () => { cfg.Layout = "Vertical"; app.Save(); Rebuild(); }, !Horizontal, "vertical"));
            orient.Items.Add(UI.Mi(Loc.T("Хоризонтална", "Horizontal"), () => { cfg.Layout = "Horizontal"; app.Save(); Rebuild(); }, Horizontal, "horizontal"));
            m.Items.Add(orient);

            if (!Posters)
            {
                var align = UI.Sub(Loc.T("Подравняване", "Alignment"), "align");
                align.Items.Add(UI.Mi(Loc.T("Центрирай хоризонтално", "Center horizontally"), () => Align("CenterH"), false, "align-ch"));
                align.Items.Add(UI.Mi(Loc.T("Центрирай вертикално", "Center vertically"), () => Align("CenterV"), false, "align-cv"));
                align.Items.Add(UI.Mi(Loc.T("Горе в средата", "Top center"), () => Align("TopCenter"), false, "align-top"));
                align.Items.Add(UI.Mi(Loc.T("Долу в средата", "Bottom center"), () => Align("BottomCenter"), false, "align-bottom"));
                align.Items.Add(UI.Mi(Loc.T("Вляво в средата", "Left center"), () => Align("LeftCenter"), false, "align-left"));
                align.Items.Add(UI.Mi(Loc.T("Вдясно в средата", "Right center"), () => Align("RightCenter"), false, "align-right"));
                align.Items.Add(UI.Mi(Loc.T("Център на екрана", "Screen center"), () => Align("CenterScreen"), false, "align-screen"));
                m.Items.Add(align);
            }

            m.Items.Add(UI.Mi(Loc.T("Настройки на дока…", "Dock settings…"), () => app.OpenSettings(cfg), false, "settings"));
            m.Items.Add(UI.Mi(Loc.T("Заключи дока", "Lock dock"), () => { cfg.Locked = !cfg.Locked; app.Save(); Rebuild(); }, cfg.Locked, cfg.Locked ? "lock" : "unlock"));
            m.Items.Add(UI.Mi(Loc.T("Изтрий дока", "Delete dock"), () => app.DeleteDock(cfg), false, "trash"));
            UI.KeepOnTop(m);
            return m;
        }
    }

    internal sealed class DragGhost : Window
    {
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

        public DragGhost(FrameworkElement content, double w, double h)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000; Top = -10000;
            Width = w + 90; Height = h + 90;
            content.HorizontalAlignment = HorizontalAlignment.Center;
            content.VerticalAlignment = VerticalAlignment.Center;
            var g = new Grid();
            g.Children.Add(content);
            Content = g;
            SourceInitialized += (s, e) =>
            {
                var hw = new WindowInteropHelper(this).Handle;
                SetWindowLong(hw, -20, GetWindowLong(hw, -20) | 0x20 | 0x80 | 0x08000000);
            };
        }
    }

    internal sealed class ReturnEffectOverlay : Window
    {
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

        readonly Canvas root = new Canvas();
        const double Duration = 0.55;
        readonly long startTicks;
        readonly List<Action<double>> updaters = new List<Action<double>>();
        TimeSpan lastRt = TimeSpan.MinValue;
        bool running;

        public static void Play(Point dropDip, ImageSource thumb, double itemSize, bool poster, Color accent)
        {
            var w = new ReturnEffectOverlay(dropDip, thumb, itemSize, poster, accent);
            w.Show();
        }

        ReturnEffectOverlay(Point dropDip, ImageSource thumb, double itemSize, bool poster, Color accent)
        {
            const double W = 300, H = 300, cx = W / 2, cy = H / 2;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            IsHitTestVisible = false;
            Width = W; Height = H;
            Left = dropDip.X - cx;
            Top = dropDip.Y - cy;
            root.Width = W; root.Height = H;
            Content = root;

            SourceInitialized += (s, e) =>
            {
                var hw = new WindowInteropHelper(this).Handle;
                SetWindowLong(hw, -20, GetWindowLong(hw, -20) | 0x20 | 0x80 | 0x08000000);
            };

            BuildPoof(cx, cy, thumb, itemSize, poster, accent);

            startTicks = Stopwatch.GetTimestamp();
            running = true;
            CompositionTarget.Rendering += OnFrame;
            Closed += (s, e) => Stop();
        }

        void Stop()
        {
            if (!running) return;
            running = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        void OnFrame(object sender, EventArgs e)
        {
            var rt = ((RenderingEventArgs)e).RenderingTime;
            if (rt == lastRt) return;
            lastRt = rt;

            double elapsed = (double)(Stopwatch.GetTimestamp() - startTicks) / Stopwatch.Frequency;
            double t = Math.Clamp(elapsed / Duration, 0.0, 1.0);
            for (int i = 0; i < updaters.Count; i++) updaters[i](t);
            if (t >= 1.0)
            {
                Stop();
                Close();
            }
        }

        static FrameworkElement MakeThumb(ImageSource thumb, double itemSize, bool poster, Color accent, out double w, out double h)
        {
            w = Math.Clamp(itemSize, 38, 86);
            h = poster ? w * 1.42 : w;
            if (thumb != null)
            {
                if (poster)
                    return new Border
                    {
                        Width = w, Height = h,
                        CornerRadius = new CornerRadius(Math.Max(6, w * 0.08)),
                        Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill }
                    };
                var img = new Image { Source = thumb, Width = w, Height = h, Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Linear);
                return img;
            }
            var fill = new SolidColorBrush(Color.FromArgb(220, accent.R, accent.G, accent.B));
            fill.Freeze();
            return new Border
            {
                Width = w, Height = h,
                CornerRadius = new CornerRadius(poster ? 8 : 14),
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.White,
                Background = fill
            };
        }

        static void CenterAt(FrameworkElement el, double x, double y, double w, double h)
        {
            Canvas.SetLeft(el, x - w / 2);
            Canvas.SetTop(el, y - h / 2);
        }

        void BuildPoof(double cx, double cy, ImageSource thumb, double itemSize, bool poster, Color accent)
        {
            var el = MakeThumb(thumb, itemSize, poster, accent, out double tw, out double th);
            var est = new ScaleTransform(1, 1);
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            el.RenderTransform = est;
            CenterAt(el, cx, cy, tw, th);
            root.Children.Add(el);
            updaters.Add(t =>
            {
                double p = Math.Min(1.0, t / 0.24);
                est.ScaleX = est.ScaleY = 1.0 - 0.55 * p;
                el.Opacity = 1.0 - p;
            });

            var puffBrush = new RadialGradientBrush();
            puffBrush.GradientStops.Add(new GradientStop(Color.FromArgb(240, 255, 255, 255), 0.0));
            puffBrush.GradientStops.Add(new GradientStop(Color.FromArgb(165, accent.R, accent.G, accent.B), 0.55));
            puffBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.0));
            puffBrush.Freeze();

            var centerPuff = new Ellipse { Width = 52, Height = 52, Fill = puffBrush };
            var cst = new ScaleTransform(0.5, 0.5);
            centerPuff.RenderTransformOrigin = new Point(0.5, 0.5);
            centerPuff.RenderTransform = cst;
            CenterAt(centerPuff, cx, cy, 52, 52);
            root.Children.Add(centerPuff);
            updaters.Add(t =>
            {
                double e = 1.0 - Math.Pow(1.0 - t, 3.0);
                cst.ScaleX = cst.ScaleY = 0.55 + 1.15 * e;
                centerPuff.Opacity = Math.Pow(1.0 - t, 1.7) * 0.90;
            });

            const int count = 10;
            for (int i = 0; i < count; i++)
            {
                double ang = i * (Math.PI * 2.0 / count) + (i % 2 == 0 ? 0.14 : -0.11);
                double dist = 34.0 + (i % 3) * 14.0;
                double sz = 28.0 + (i % 3) * 9.0;
                var p = new Ellipse { Width = sz, Height = sz, Fill = puffBrush };
                var st = new ScaleTransform(0.4, 0.4);
                p.RenderTransformOrigin = new Point(0.5, 0.5);
                p.RenderTransform = st;
                root.Children.Add(p);
                double dx = Math.Cos(ang) * dist;
                double dy = Math.Sin(ang) * dist;
                updaters.Add(t =>
                {
                    double e = 1.0 - Math.Pow(1.0 - t, 3.0);
                    double s = 0.45 + 0.95 * e;
                    st.ScaleX = st.ScaleY = s;
                    CenterAt(p, cx + dx * e, cy + dy * e - 10.0 * e, sz, sz);
                    p.Opacity = Math.Pow(1.0 - t, 1.55) * 0.85;
                });
            }

            var sparkBrush = new SolidColorBrush(accent);
            sparkBrush.Freeze();
            for (int i = 0; i < 6; i++)
            {
                double ang = i * (Math.PI * 2.0 / 6.0) + 0.35;
                double dist = 54.0 + (i % 2) * 16.0;
                var sp = new Ellipse { Width = 6, Height = 6, Fill = i % 2 == 0 ? Brushes.White : sparkBrush };
                root.Children.Add(sp);
                double dx = Math.Cos(ang) * dist;
                double dy = Math.Sin(ang) * dist;
                updaters.Add(t =>
                {
                    double e = 1.0 - Math.Pow(1.0 - t, 4.0);
                    CenterAt(sp, cx + dx * e, cy + dy * e, 6, 6);
                    sp.Opacity = Math.Pow(1.0 - t, 1.8);
                });
            }
        }
    }
}
