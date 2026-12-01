using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ArcDock
{
    sealed class Cell { public DockItem It; public double X, Y, W, H; }
    sealed class LayoutResult { public List<Cell> Cells = new List<Cell>(); public double Cw, Ch; }

    public class DockWindow : Window
    {
        const double LabelW = 360, Gap = 8, ZoneMargin = 14;
        const double Tau = 0.050;

        static readonly Brush Hit = MakeHit();
        static Brush MakeHit() { var b = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); b.Freeze(); return b; }

        readonly DockConfig cfg;
        readonly AppController app;
        readonly Canvas root = new Canvas();
        readonly Dictionary<DockItem, Grid> hosts = new Dictionary<DockItem, Grid>();
        readonly List<Grid> hostList = new List<Grid>();
        static readonly Dictionary<string, (string Key, BitmapImage Bmp)> bmpCache = new Dictionary<string, (string, BitmapImage)>();

        List<Cell> cells = new List<Cell>();
        double[] cur = new double[0];
        double zoomX = 1, zoomY = 1;
        static readonly IEasingFunction posterEase = MakeEase();

        static IEasingFunction MakeEase()
        {
            var e = new CubicEase { EasingMode = EasingMode.EaseOut };
            e.Freeze();
            return e;
        }
        double curOx, curOy;
        Rect zoneRect;
        bool topMode;

        bool looping;
        TimeSpan lastT = TimeSpan.Zero;
        int hoverIdx = -1;
        Grid labelHost;
        Border label;
        TextBlock labelText;
        double contentW, contentH;
        const double LabelH = 48;

        FrameworkElement pressed;
        DockItem dragItem;
        Point dragStart;
        bool dragging;
        List<DockItem> dragOrder, dragBase;
        int dragIdx, dragOrigIdx;
        DragGhost ghost;

        bool Posters => cfg.Type == "Posters";
        bool LabelsOn => !Posters && cfg.ShowLabels;
        bool Horizontal => cfg.Layout == "Horizontal";

        public DockWindow(DockConfig c, AppController a)
        {
            cfg = c; app = a;
            Title = c.Name;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            UseLayoutRounding = true;

            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (!vs.Contains(new Point(c.X + 20, c.Y + 20))) { c.X = 100; c.Y = 100; }
            Left = c.X; Top = c.Y;

            root.AllowDrop = true;
            root.DragEnter += OnDragOver;
            root.DragOver += OnDragOver;
            root.Drop += OnDrop;
            Content = root;
            Loaded += (s, e) => { if (Math.Abs(Dpi - builtDpi) > 0.01) Rebuild(); };

            topMode = DesktopWatcher.Shown;
            DesktopWatcher.Changed += OnDesktopShown;
            Closed += (s, e) => { StopLoop(); DesktopWatcher.Changed -= OnDesktopShown; };
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        bool applyingZ;

        void SetZ(bool top)
        {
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
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x80);
            HwndSource.FromHwnd(h).AddHook(WndProc);
            SetZ(topMode);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x0046 && !applyingZ)
            {
                var p = Marshal.PtrToStructure<WINDOWPOS>(l);
                if (topMode) p.flags |= 0x0004u;
                else { p.hwndInsertAfter = HWND_BOTTOM; p.flags &= ~0x0004u; }
                Marshal.StructureToPtr(p, l, false);
            }
            return IntPtr.Zero;
        }

        void OnDesktopShown(bool shown)
        {
            topMode = shown;
            SetZ(shown);
        }

        double Zoom() => Posters ? 1.15 : 1.45;

        static readonly int[] posterBuckets = { 160, 240, 320, 400, 520, 640, 800 };
        double builtDpi;

        double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;
        double IconPixels() => cfg.IconSize * Zoom() * Dpi;

        int PosterPixels()
        {
            double need = cfg.PosterWidth * Zoom() * Dpi;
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

            if (r.Cells.Count == 0) { r.Cw = Math.Max(r.Cw, 140); r.Ch = Math.Max(r.Ch, po ? 210 : 140); }
            return r;
        }

        public void Rebuild()
        {
            StopLoop();
            hoverIdx = -1;
            builtDpi = Dpi;
            ComputeZoomScale();
            root.Children.Clear();
            hosts.Clear(); hostList.Clear();

            bool po = Posters;
            double S = po ? cfg.PosterWidth : cfg.IconSize;
            double zoom = Zoom();
            var lr = Compute(Visible(cfg.Items));
            cells = lr.Cells;
            double cw = lr.Cw, ch = lr.Ch;
            contentW = cw; contentH = ch;
            cur = Enumerable.Repeat(1.0, cells.Count).ToArray();

            double cellW = S, cellH = po ? S * 1.5 : S;
            double shadow = po ? 36 : 14;
            double g = zoom - 1;
            double padX = shadow + g * cellW / 2 + 4;
            double padY = shadow + g * cellH / 2 + 4;
            double eL = 0, eR = 0, eT = 0, eB = 0;
            if (LabelsOn)
            {
                if (Horizontal) { eL = eR = LabelW / 2; if (cfg.LabelTop) eT = 44; else eB = 44; }
                else if (cfg.LabelRight) eR = LabelW; else eL = LabelW;
            }
            curOx = padX + eL; curOy = padY + eT;
            Width = cw + 2 * padX + eL + eR;
            Height = ch + 2 * padY + eT + eB;
            root.Width = Width; root.Height = Height;
            zoneRect = new Rect(curOx - ZoneMargin, curOy - ZoneMargin, cw + 2 * ZoneMargin, ch + 2 * ZoneMargin);

            var zone = new Border
            {
                Width = zoneRect.Width, Height = zoneRect.Height,
                Background = Hit, CornerRadius = new CornerRadius(16)
            };
            if (cells.Count == 0)
            {
                zone.BorderThickness = new Thickness(2);
                zone.SetResourceReference(Border.BorderBrushProperty, "Accent");
                var hint = UI.T(Loc.T("Пусни файлове тук\nили десен бутон за меню", "Drop files here\nor right-click for the menu"), 14);
                hint.TextAlignment = TextAlignment.Center;
                hint.VerticalAlignment = VerticalAlignment.Center;
                hint.HorizontalAlignment = HorizontalAlignment.Center;
                zone.Child = hint;
            }
            zone.MouseLeftButtonDown += (s, e) => BeginMove();
            zone.MouseRightButtonUp += (s, e) => { OpenMenu(null); e.Handled = true; };
            Canvas.SetLeft(zone, zoneRect.X); Canvas.SetTop(zone, zoneRect.Y);
            root.Children.Add(zone);

            for (int i = 0; i < cells.Count; i++)
            {
                int idx = i;
                var c = cells[i];
                FrameworkElement el;
                if (c.It.IsSeparator) el = new Border();
                else if (po) el = MakePoster(c.It, c.W, c.H);
                else
                {
                    var img = new Image { Source = IconLoader.Get(c.It.Path, IconPixels()), Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    el = img;
                }

                var host = new Grid
                {
                    Width = c.W, Height = c.H, Background = Hit,
                    Cursor = c.It.IsSeparator ? Cursors.SizeAll : Cursors.Hand
                };
                host.RenderTransformOrigin = new Point(0.5, 0.5);
                host.RenderTransform = new ScaleTransform(1, 1);
                host.Children.Add(el);
                Canvas.SetLeft(host, curOx + c.X); Canvas.SetTop(host, curOy + c.Y);
                if (po) AlignPoster(host, c);
                Panel.SetZIndex(host, 1 + i);
                hosts[c.It] = host;
                hostList.Add(host);
                host.MouseRightButtonUp += (s, e) => { OpenMenu(c.It); e.Handled = true; };

                host.MouseEnter += (s, e) =>
                {
                    if (dragging || pressed != null || c.It.IsSeparator) return;
                    Memory.Touch();
                    hoverIdx = idx;
                    ShowLabel(idx);
                    if (Posters) HoverPoster(idx, true); else StartLoop();
                };
                host.MouseLeave += (s, e) =>
                {
                    if (hoverIdx == idx) { hoverIdx = -1; HideLabel(); if (Posters) HoverPoster(idx, false); else StartLoop(); }
                };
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
                    if (!dragging && (Math.Abs(p.X - dragStart.X) > 5 || Math.Abs(p.Y - dragStart.Y) > 5)) StartDrag(host, idx, p);
                    if (dragging) UpdateDrag(p);
                };
                host.MouseLeftButtonUp += (s, e) =>
                {
                    if (pressed != host) return;
                    pressed = null;
                    host.ReleaseMouseCapture();
                    if (dragging) EndDrag(e.GetPosition(root));
                    else if (!c.It.IsSeparator) Launcher.Run(c.It);
                };
                host.LostMouseCapture += (s, e) => { if (dragging && pressed == host) CancelDrag(); };
                root.Children.Add(host);
            }

            labelText = new TextBlock
            {
                FontSize = 19, FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                MaxWidth = LabelW - 80, TextTrimming = TextTrimming.CharacterEllipsis
            };
            labelText.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            label = new Border { Child = labelText };
            if (cfg.LabelFrame)
            {
                label.BorderThickness = new Thickness(1);
                label.CornerRadius = new CornerRadius(10);
                label.Padding = new Thickness(14, 7, 14, 8);
                label.SetResourceReference(Border.BackgroundProperty, "MenuBg");
                label.SetResourceReference(Border.BorderBrushProperty, "Accent");
                label.Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.5 };
            }
            else
            {
                label.Padding = new Thickness(2);
                label.Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 1, Color = Colors.Black };
            }

            if (Horizontal)
            {
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.VerticalAlignment = cfg.LabelTop ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            }
            else
            {
                label.VerticalAlignment = VerticalAlignment.Center;
                label.HorizontalAlignment = cfg.LabelRight ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            }
            labelHost = new Grid { Width = LabelW, Height = LabelH, IsHitTestVisible = false, Opacity = 0 };
            labelHost.Children.Add(label);
            Panel.SetZIndex(labelHost, 100000);
            root.Children.Add(labelHost);
        }

        FrameworkElement MakePoster(DockItem it, double w, double h)
        {
            double rad = Math.Max(8, w * 0.07);
            var g = new Grid { Width = w, Height = h };
            var shadow = new Border
            {
                CornerRadius = new CornerRadius(rad), Background = Brushes.Black, Margin = new Thickness(3),
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 5, Opacity = 0.55, Color = Colors.Black },
                CacheMode = new BitmapCache()
            };
            var pic = new Border { CornerRadius = new CornerRadius(rad), SnapsToDevicePixels = true, CacheMode = new BitmapCache(Zoom() * Dpi) };
            RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality);
            var bmp = LoadBmp(it.PosterPath, PosterPixels());
            if (bmp != null) pic.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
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
                string key = decodeWidth + "|" + File.GetLastWriteTimeUtc(p).Ticks;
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
            if (looping || cells.Count == 0) return;
            looping = true; lastT = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }

        void StopLoop()
        {
            if (!looping) return;
            looping = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        void OnFrame(object sender, EventArgs e)
        {
            var rt = ((RenderingEventArgs)e).RenderingTime;
            double dt = lastT == TimeSpan.Zero ? 0.016 : (rt - lastT).TotalSeconds;
            if (dt <= 0) return;
            lastT = rt;
            double k = 1 - Math.Exp(-Math.Min(dt, 0.05) / Tau);

            bool moving = false;
            for (int i = 0; i < cur.Length; i++)
            {
                double target = i == hoverIdx ? Zoom() : 1;
                if (Math.Abs(target - cur[i]) > 0.002) { cur[i] += (target - cur[i]) * k; moving = true; }
                else cur[i] = target;
            }
            Place();
            if (!moving) StopLoop();
        }

        void AlignPoster(Grid h, Cell c)
        {
            double dpi = Dpi;
            h.Width = Math.Round(c.W * dpi) / dpi;
            h.Height = Math.Round(c.H * dpi) / dpi;
            Canvas.SetLeft(h, Math.Round((curOx + c.X) * dpi) / dpi);
            Canvas.SetTop(h, Math.Round((curOy + c.Y) * dpi) / dpi);
        }

        void ComputeZoomScale()
        {
            zoomX = zoomY = Zoom();
            if (!Posters) return;
            double dpi = Dpi, g = Zoom() - 1;
            double w0 = Math.Round(cfg.PosterWidth * dpi), h0 = Math.Round(cfg.PosterWidth * 1.5 * dpi);
            zoomX = 1 + 2 * Math.Round(g * w0 / 2) / w0;
            zoomY = 1 + 2 * Math.Round(g * h0 / 2) / h0;
        }

        void Place()
        {
            for (int i = 0; i < hostList.Count; i++)
            {
                double s = cur[i];
                var st = (ScaleTransform)hostList[i].RenderTransform;
                st.ScaleX = s; st.ScaleY = s;
                Panel.SetZIndex(hostList[i], i == hoverIdx ? 2000 : s > 1.0001 ? 500 + i : 1 + i);
            }
        }

        void HoverPoster(int i, bool on)
        {
            var h = hostList[i];
            var st = (ScaleTransform)h.RenderTransform;
            var dur = TimeSpan.FromMilliseconds(190);
            var ax = new DoubleAnimation(on ? zoomX : 1, dur) { EasingFunction = posterEase };
            var ay = new DoubleAnimation(on ? zoomY : 1, dur) { EasingFunction = posterEase };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, ax);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, ay);
        }

        void ResetPosters()
        {
            if (!Posters) return;
            foreach (var h in hostList)
            {
                var st = (ScaleTransform)h.RenderTransform;
                st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            }
        }

        void ShowLabel(int i)
        {
            if (!LabelsOn) return;
            labelText.Text = cells[i].It.Name;
            var c = cells[i];
            double cx = curOx + c.X + c.W / 2, cy = curOy + c.Y + c.H / 2;
            double grow = (Zoom() - 1) * cfg.IconSize / 2;
            double left, top;
            if (Horizontal)
            {
                left = cx - LabelW / 2;
                top = cfg.LabelTop ? curOy - grow - 8 - LabelH : curOy + contentH + grow + 8;
            }
            else
            {
                top = cy - LabelH / 2;
                left = cfg.LabelRight ? curOx + contentW + grow + 12 : curOx - grow - 12 - LabelW;
            }
            Canvas.SetLeft(labelHost, left);
            Canvas.SetTop(labelHost, top);
            labelHost.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(110)));
        }

        void HideLabel() =>
            labelHost?.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(90)));

        static void AnimateTo(UIElement el, DependencyProperty p, double to)
        {
            el.BeginAnimation(p, new DoubleAnimation(to, TimeSpan.FromMilliseconds(150)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        void BeginMove()
        {
            if (cfg.Locked) return;
            try { DragMove(); } catch { }
            cfg.X = Left; cfg.Y = Top;
            app.Save();
        }

        void StartDrag(Grid host, int idx, Point p)
        {
            Memory.Touch();
            dragging = true;
            hoverIdx = -1; HideLabel();

            for (int i = 0; i < cur.Length; i++) cur[i] = 1;
            StopLoop();
            ResetPosters();
            Place();

            host.Opacity = 0.25;
            var c = cells[idx];
            dragBase = Visible(cfg.Items);
            dragOrder = new List<DockItem>(dragBase);
            dragOrigIdx = dragBase.IndexOf(c.It);
            dragIdx = dragOrigIdx;
            if (!c.It.IsSeparator)
            {
                FrameworkElement g = Posters
                    ? MakePoster(c.It, c.W * 1.08, c.H * 1.08)
                    : new Image { Source = IconLoader.Get(c.It.Path, IconPixels()), Width = c.W * 1.1, Height = c.H * 1.1 };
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
            if (!inside) return;

            var slots = Compute(dragBase).Cells;
            int best = -1; double bd = double.MaxValue;
            for (int i = 0; i < slots.Count; i++)
            {
                var c = slots[i];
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
                if (hosts.TryGetValue(c.It, out var h))
                {
                    AnimateTo(h, Canvas.LeftProperty, curOx + c.X);
                    AnimateTo(h, Canvas.TopProperty, curOy + c.Y);
                }
        }

        void EndDrag(Point p)
        {
            dragging = false;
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
                app.RemoveItem(cfg, it);
            }
            app.Save();
            Rebuild();
        }

        void CancelDrag()
        {
            dragging = false; pressed = null; dragItem = null;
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
                else if (shell != null && shell.Count > 0) AddShell(shell, true);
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

        void SafeRebuild() { if (!dragging) Rebuild(); }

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

        ContextMenu BuildMenu(DockItem it)
        {
            var m = new ContextMenu();
            if (it != null)
            {
                if (!it.IsSeparator)
                {
                    m.Items.Add(UI.Mi(Loc.T("Преименувай…", "Rename…"), () => RenameItem(it)));
                    if (Posters)
                    {
                        m.Items.Add(UI.Mi(Loc.T("Смени постера…", "Change poster…"), () => PickPoster(it)));
                        m.Items.Add(UI.Mi(Loc.T("Намери постера автоматично", "Find poster automatically"), () => { _ = ResolvePosters(new[] { it }); }));
                    }
                }

                if (it.OriginalPath == null && !it.HidDesktopIcon)
                    m.Items.Add(UI.Mi(Loc.T("Премахни от дока", "Remove from dock"), () => { app.RemoveItem(cfg, it); Rebuild(); }));
                m.Items.Add(new Separator());
            }

            m.Items.Add(UI.Mi(Posters ? Loc.T("Добави игра…", "Add game…") : Loc.T("Добави икона / файл…", "Add icon / file…"), PickFiles));
            if (!Posters)
            {
                m.Items.Add(UI.Mi(Loc.T("Добави папка…", "Add folder…"), () =>
                {
                    var f = new OpenFolderDialog();
                    if (f.ShowDialog() == true) AddPaths(new[] { f.FolderName });
                }));
                var sys = new MenuItem { Header = Loc.T("Добави системна икона", "Add system icon") };
                foreach (var k in ShellItems.Known)
                {
                    var guid = k.Guid;
                    sys.Items.Add(UI.Mi(ShellItems.Title(guid), () => AddShell(new[] { ("::" + guid, ShellItems.Title(guid)) }, false)));
                }
                m.Items.Add(sys);
                m.Items.Add(UI.Mi(Loc.T("Добави разделител", "Add separator"), () =>
                {
                    cfg.Items.Add(new DockItem { IsSeparator = true, Name = "—" });
                    app.Save(); Rebuild();
                }));
            }
            m.Items.Add(new Separator());

            var orient = new MenuItem { Header = Loc.T("Ориентация", "Orientation") };
            orient.Items.Add(UI.Mi(Loc.T("Вертикална", "Vertical"), () => { cfg.Layout = "Vertical"; app.Save(); Rebuild(); }, !Horizontal));
            orient.Items.Add(UI.Mi(Loc.T("Хоризонтална", "Horizontal"), () => { cfg.Layout = "Horizontal"; app.Save(); Rebuild(); }, Horizontal));
            m.Items.Add(orient);
            m.Items.Add(UI.Mi(Loc.T("Настройки на дока…", "Dock settings…"), () => app.OpenSettings(cfg)));
            m.Items.Add(UI.Mi(Loc.T("Преименувай дока…", "Rename dock…"), () => app.RenameDock(cfg)));
            m.Items.Add(UI.Mi(Loc.T("Заключи дока", "Lock dock"), () => { cfg.Locked = !cfg.Locked; app.Save(); Rebuild(); }, cfg.Locked));
            m.Items.Add(UI.Mi(Loc.T("Изтрий дока", "Delete dock"), () => app.DeleteDock(cfg)));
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
            Width = w + 50; Height = h + 50;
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
}
