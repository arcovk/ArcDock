using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ArcDock
{
    public static class Themes
    {
        public static readonly (string Key, string Bg, string En, string Accent, string Tint)[] All =
        {
            ("Midnight", "Нощ",     "Night",   "#5AA2FF", "#1B1F2A"),
            ("Aurora",   "Аврора",  "Aurora",  "#B08CFF", "#1F1A2D"),
            ("Emerald",  "Смарагд", "Emerald", "#3DDBA4", "#14221F"),
        };

        public static string NameOf((string Key, string Bg, string En, string Accent, string Tint) t) => Loc.T(t.Bg, t.En);

        static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        static byte Lerp(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
        static Color Mix(Color a, Color b, double t) => Color.FromRgb(Lerp(a.R, b.R, t), Lerp(a.G, b.G, t), Lerp(a.B, b.B, t));
        static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        public static void Apply(string key)
        {
            var t = All.FirstOrDefault(x => x.Key == key);
            if (t.Key == null) t = All[0];
            var tint = C(t.Tint);
            var r = Application.Current.Resources;
            r["Accent"] = B(C(t.Accent));
            r["OnAccent"] = B(C("#0B0D12"));
            r["WinBg"] = B(tint);
            r["MenuBg"] = B(Color.FromArgb(0xF4, tint.R, tint.G, tint.B));
            r["Surface"] = B(Mix(tint, Colors.White, 0.07));
            r["Hover"] = B(Mix(tint, Colors.White, 0.14));
            r["Stroke"] = B(Mix(tint, Colors.White, 0.21));
            r["InputBg"] = B(Mix(tint, Colors.Black, 0.30));
            r["Fg"] = B(C("#F3F4F8"));
            r["FgMuted"] = B(C("#A6ABBB"));
        }
    }

    public static class UI
    {
        public static Style Style(string key) => (Style)Application.Current.FindResource(key);

        public static MenuItem Mi(string header, Action a, bool chk = false)
        {
            var m = new MenuItem { Header = header, IsChecked = chk };
            if (a != null) m.Click += (s, e) => a();
            return m;
        }

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);

        static void Raise(Visual v)
        {
            if (v != null && PresentationSource.FromVisual(v) is HwndSource src)
                SetWindowPos(src.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013);
        }

        public static void KeepOnTop(ContextMenu m)
        {
            m.Opened += (s, e) => m.Dispatcher.BeginInvoke(new Action(() => Raise(m)), DispatcherPriority.Loaded);
            void Hook(ItemsControl ic)
            {
                foreach (var o in ic.Items)
                    if (o is MenuItem mi && mi.HasItems)
                    {
                        mi.SubmenuOpened += (s, e) =>
                            mi.Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (mi.Template?.FindName("PART_Popup", mi) is Popup p) Raise(p.Child);
                            }), DispatcherPriority.Loaded);
                        Hook(mi);
                    }
            }
            Hook(m);
        }

        public static TextBlock T(string text, double size = 13, bool muted = false, bool bold = false)
        {
            var t = new TextBlock
            {
                Text = text, FontSize = size,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap
            };
            t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "FgMuted" : "Fg");
            return t;
        }

        public static void Chrome(Window w, string title, UIElement body)
        {
            w.WindowStyle = WindowStyle.None;
            w.AllowsTransparency = true;
            w.Background = Brushes.Transparent;
            w.ResizeMode = ResizeMode.NoResize;
            try { w.Icon = BitmapFrame.Create(new Uri("pack://application:,,,/ArcDock.ico")); } catch { }

            var close = new Button { Content = "✕", Padding = new Thickness(9, 3, 9, 3), Background = Brushes.Transparent, BorderBrush = Brushes.Transparent };
            close.Click += (s, e) => w.Close();
            var head = new DockPanel { Margin = new Thickness(20, 14, 12, 0), LastChildFill = true, Background = Brushes.Transparent };
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            head.Children.Add(T(title, 15, false, true));
            head.MouseLeftButtonDown += (s, e) => { try { w.DragMove(); } catch { } };

            var stack = new StackPanel();
            stack.Children.Add(head);
            stack.Children.Add(body);

            var outer = new Border
            {
                CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
                Margin = new Thickness(16), Child = stack,
                Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5 }
            };
            outer.SetResourceReference(Border.BackgroundProperty, "WinBg");
            outer.SetResourceReference(Border.BorderBrushProperty, "Stroke");
            w.Content = outer;
        }

        public static Slider MakeSlider(double min, double max, double val, double tick, Action<double> on)
        {
            var s = new Slider { Minimum = min, Maximum = max, Value = val, TickFrequency = tick, IsSnapToTickEnabled = true, Margin = new Thickness(0, 4, 0, 12) };
            s.ValueChanged += (a, b) => on(s.Value);
            return s;
        }

        public static Grid LabelRow(string label, out TextBlock value)
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            g.Children.Add(T(label, 12, true));
            value = T("", 12, false, true);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            g.Children.Add(value);
            return g;
        }

        public static FrameworkElement Segmented(string[] titles, string[] values, Func<string> get, Action<string> set)
        {
            var grid = new UniformGrid { Rows = 1, Margin = new Thickness(0, 4, -6, 14) };
            var btns = new List<Button>();
            void Paint() { for (int i = 0; i < btns.Count; i++) btns[i].Tag = values[i] == get() ? "on" : null; }
            for (int i = 0; i < titles.Length; i++)
            {
                var v = values[i];
                var b = new Button { Content = titles[i], Style = Style("SegButton") };
                b.Click += (s, e) => { set(v); Paint(); };
                btns.Add(b);
                grid.Children.Add(b);
            }
            Paint();
            return grid;
        }
    }

    public class PromptWindow : Window
    {
        readonly TextBox box;
        string result;

        PromptWindow(string title, string initial)
        {
            Width = 400;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            ShowInTaskbar = false;
            Title = "ArcDock";

            box = new TextBox { Text = initial, Margin = new Thickness(0, 0, 0, 16) };
            var ok = new Button { Content = Loc.T("Запази", "Save"), Style = UI.Style("AccentButton"), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
            var cancel = new Button { Content = Loc.T("Отказ", "Cancel"), IsCancel = true };
            ok.Click += (s, e) => { result = box.Text; Close(); };
            cancel.Click += (s, e) => Close();
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(cancel);
            row.Children.Add(ok);
            var body = new StackPanel { Margin = new Thickness(20, 12, 20, 20) };
            body.Children.Add(box);
            body.Children.Add(row);
            UI.Chrome(this, title, body);
            Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
        }

        public static string Ask(string title, string initial)
        {
            var w = new PromptWindow(title, initial);
            w.ShowDialog();
            return w.result;
        }
    }

    public class SettingsWindow : Window
    {
        readonly AppController app;
        readonly DockConfig cfg;
        readonly DockWindow dock;
        readonly StackPanel body = new StackPanel { Margin = new Thickness(20, 12, 20, 20) };
        readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        bool rebuildPending;

        public SettingsWindow(AppController a, DockConfig c, DockWindow d)
        {
            app = a; cfg = c; dock = d;
            Title = "ArcDock – " + c.Name;
            Topmost = true;
            Width = 410;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            UI.Chrome(this, Loc.T("Настройки на дока", "Dock settings"), body);
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); app.Save(); };
            Closed += (s, e) => { if (saveTimer.IsEnabled) { saveTimer.Stop(); app.Save(); } };
            Build();
        }

        void Apply() { app.Save(); dock.Rebuild(); }

        void ApplyLive()
        {
            saveTimer.Stop();
            saveTimer.Start();
            if (rebuildPending) return;
            rebuildPending = true;
            Dispatcher.BeginInvoke(new Action(() => { rebuildPending = false; dock.Rebuild(); }), DispatcherPriority.Render);
        }

        void SeparateAll(bool add)
        {
            var icons = cfg.Items.Where(i => !i.IsSeparator).ToList();
            var list = new List<DockItem>();
            for (int i = 0; i < icons.Count; i++)
            {
                if (add && i > 0) list.Add(new DockItem { IsSeparator = true, Name = "—" });
                list.Add(icons[i]);
            }
            cfg.Items = list;
            Apply();
        }

        void Build()
        {
            body.Children.Clear();
            bool posters = cfg.Type == "Posters";

            body.Children.Add(UI.T(Loc.T("Име", "Name"), 12, true));
            var name = new TextBox { Text = cfg.Name, Margin = new Thickness(0, 4, 0, 14) };
            name.TextChanged += (s, e) => { cfg.Name = name.Text; dock.Title = cfg.Name; app.Save(); };
            body.Children.Add(name);

            body.Children.Add(UI.T(Loc.T("Ориентация", "Orientation"), 12, true));
            body.Children.Add(UI.Segmented(new[] { Loc.T("Вертикален", "Vertical"), Loc.T("Хоризонтален", "Horizontal") }, new[] { "Vertical", "Horizontal" },
                () => cfg.Layout == "Horizontal" ? "Horizontal" : "Vertical", v => { cfg.Layout = v; Apply(); Build(); }));

            body.Children.Add(UI.LabelRow(posters ? Loc.T("Ширина на постера", "Poster width") : Loc.T("Размер на иконите", "Icon size"), out var sizeVal));
            double cur = posters ? cfg.PosterWidth : cfg.IconSize;
            sizeVal.Text = $"{cur:0} px";
            body.Children.Add(UI.MakeSlider(posters ? 80 : 32, posters ? 360 : 256, cur, 2, v =>
            {
                if (posters) cfg.PosterWidth = (int)v; else cfg.IconSize = (int)v;
                sizeVal.Text = $"{v:0} px";
                ApplyLive();
            }));

            if (posters)
            {
                body.Children.Add(UI.LabelRow(cfg.Layout == "Horizontal" ? Loc.T("Редове", "Rows") : Loc.T("Колони", "Columns"), out var linesVal));
                linesVal.Text = cfg.Columns.ToString();
                body.Children.Add(UI.MakeSlider(1, 3, Math.Clamp(cfg.Columns, 1, 3), 1, v =>
                {
                    cfg.Columns = (int)v; linesVal.Text = ((int)v).ToString(); ApplyLive();
                }));
            }
            else
            {
                body.Children.Add(UI.LabelRow(Loc.T("Ширина на разделителя", "Separator width"), out var sepVal));
                sepVal.Text = $"{cfg.SeparatorSize} px";
                body.Children.Add(UI.MakeSlider(4, 200, Math.Clamp(cfg.SeparatorSize, 4, 200), 2, v =>
                {
                    cfg.SeparatorSize = (int)v; sepVal.Text = $"{(int)v} px"; ApplyLive();
                }));
                var addAll = new Button { Content = Loc.T("Добави разделител между всички икони", "Add a separator between all icons"), Margin = new Thickness(0, 0, 0, 8) };
                addAll.Click += (s, e) => SeparateAll(true);
                var clearAll = new Button { Content = Loc.T("Махни всички разделители", "Remove all separators"), Margin = new Thickness(0, 0, 0, 14) };
                clearAll.Click += (s, e) => SeparateAll(false);
                body.Children.Add(addAll);
                body.Children.Add(clearAll);

                body.Children.Add(UI.T(Loc.T("Надписи при посочване", "Labels on hover"), 12, true));
                body.Children.Add(UI.Segmented(new[] { Loc.T("Включени", "On"), Loc.T("Изключени", "Off") }, new[] { "1", "0" },
                    () => cfg.ShowLabels ? "1" : "0", v => { cfg.ShowLabels = v == "1"; Apply(); Build(); }));
                if (cfg.ShowLabels)
                {
                    body.Children.Add(UI.T(Loc.T("Позиция на надписа", "Label position"), 12, true));
                    if (cfg.Layout == "Horizontal")
                        body.Children.Add(UI.Segmented(new[] { Loc.T("Отгоре", "Top"), Loc.T("Отдолу", "Bottom") }, new[] { "T", "B" },
                            () => cfg.LabelTop ? "T" : "B", v => { cfg.LabelTop = v == "T"; Apply(); }));
                    else
                        body.Children.Add(UI.Segmented(new[] { Loc.T("Отляво", "Left"), Loc.T("Отдясно", "Right") }, new[] { "L", "R" },
                            () => cfg.LabelRight ? "R" : "L", v => { cfg.LabelRight = v == "R"; Apply(); }));

                    body.Children.Add(UI.T(Loc.T("Рамка на надписа", "Label frame"), 12, true));
                    body.Children.Add(UI.Segmented(new[] { Loc.T("Без рамка", "No frame"), Loc.T("С рамка", "Framed") }, new[] { "0", "1" },
                        () => cfg.LabelFrame ? "1" : "0", v => { cfg.LabelFrame = v == "1"; Apply(); }));
                }
            }

            body.Children.Add(UI.T(Loc.T("Позиция", "Position"), 12, true));
            body.Children.Add(UI.Segmented(new[] { Loc.T("Свободен", "Free"), Loc.T("Заключен", "Locked") }, new[] { "0", "1" },
                () => cfg.Locked ? "1" : "0", v => { cfg.Locked = v == "1"; Apply(); }));

            body.Children.Add(UI.T(Loc.T("Цветова тема (за всички докове)", "Color theme (all docks)"), 12, true));
            body.Children.Add(UI.Segmented(Themes.All.Select(t => Themes.NameOf(t)).ToArray(), Themes.All.Select(t => t.Key).ToArray(),
                () => app.Config.Theme, v => { app.Config.Theme = v; Themes.Apply(v); app.Save(); }));

            var del = new Button { Content = Loc.T("Изтрий дока", "Delete dock") };
            del.Click += (s, e) => { Close(); app.DeleteDock(cfg); };
            var done = new Button { Content = Loc.T("Готово", "Done"), Style = UI.Style("AccentButton") };
            done.Click += (s, e) => Close();
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0), LastChildFill = false };
            DockPanel.SetDock(del, Dock.Left);
            DockPanel.SetDock(done, Dock.Right);
            row.Children.Add(del);
            row.Children.Add(done);
            body.Children.Add(row);
        }
    }

    public class MessageWindow : Window
    {
        bool result;

        MessageWindow(string title, string message, string yes, string no)
        {
            Width = 420;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            ShowInTaskbar = false;
            Title = "ArcDock";

            var text = UI.T(message, 14);
            text.Margin = new Thickness(0, 0, 0, 20);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            if (no != null)
            {
                var cancel = new Button { Content = no, IsCancel = true };
                cancel.Click += (s, e) => Close();
                row.Children.Add(cancel);
            }
            var ok = new Button { Content = yes, Style = UI.Style("AccentButton"), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
            ok.Click += (s, e) => { result = true; Close(); };
            row.Children.Add(ok);

            var body = new StackPanel { Margin = new Thickness(20, 12, 20, 20) };
            body.Children.Add(text);
            body.Children.Add(row);
            UI.Chrome(this, title, body);
        }

        public static bool Ask(string title, string message, string yes, string no)
        {
            var w = new MessageWindow(title, message, yes, no);
            w.ShowDialog();
            return w.result;
        }

        public static void Info(string title, string message) => new MessageWindow(title, message, "OK", null).ShowDialog();
    }
}
