using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace ArcDock
{
    public class AppController
    {
        public AppConfig Config { get; private set; }
        readonly Dictionary<string, DockWindow> wins = new Dictionary<string, DockWindow>();
        readonly Dictionary<string, SettingsWindow> settings = new Dictionary<string, SettingsWindow>();
        WF.NotifyIcon tray;
        Window helper;

        public void Start()
        {
            Config = AppConfig.Load();
            Config.AllowOnline = true;       // сваляне на постери - винаги включено
            Config.DesktopPeekFix = true;    // докове видими при Win+D - винаги включено
            Themes.Apply(Config.Theme);
            Autostart.MigrateFromOld();
            DesktopWatcher.Enabled = Config.DesktopPeekFix;
            DesktopWatcher.Start();
            DesktopWatcher.Recheck();

            foreach (var d in Config.Docks.ToList()) Open(d);
            BuildTray();
            tray.ShowBalloonTip(3000, "ArcDock", "Работи в System Tray. Кликни иконата за меню.", WF.ToolTipIcon.Info);
        }

        void Open(DockConfig d)
        {
            var w = new DockWindow(d, this);
            wins[d.Id] = w;
            w.Rebuild();
            w.Show();
            w.ResolveMissingPosters();
        }

        public void Save() => Config.Save();

        public void NewDock(string type)
        {
            int n = Config.Docks.Count(x => x.Type == type) + 1;
            int off = 30 * Config.Docks.Count;
            var d = new DockConfig
            {
                Type = type,
                Name = (type == "Icons" ? "Програми " : "Игри ") + n,
                X = 100 + off, Y = 100 + off
            };
            Config.Docks.Add(d);
            Save();
            Open(d);
        }

        public DockItem AddPath(DockConfig d, string p)
        {
            bool dir = Directory.Exists(p);
            string baseName = dir ? Path.GetFileName(p.TrimEnd('\\')) : Path.GetFileNameWithoutExtension(p);
            var it = new DockItem { Name = baseName, SourceName = baseName, Path = p };
            if (Desktop.IsOnDesktop(p))
            {
                var np = Desktop.Move(p, Path.Combine(AppConfig.Dir, "Stash", d.Id));
                if (np != null) { it.OriginalPath = p; it.Path = np; }
            }
            d.Items.Add(it);
            Save();
            return it;
        }

        // Връща елемента на десктопа (файл на мястото му / системна икона отново видима)
        bool RestoreToDesktop(DockItem it)
        {
            if (it.HidDesktopIcon)
            {
                var g = ShellItems.GuidOf(it.Path);
                if (g != null) ShellItems.SetDesktopIconHidden(g, false);
                it.HidDesktopIcon = false;
                return true;
            }
            if (it.OriginalPath == null || string.IsNullOrEmpty(it.Path)) return true;
            if (File.Exists(it.Path) || Directory.Exists(it.Path))
            {
                var back = Desktop.Move(it.Path, Path.GetDirectoryName(it.OriginalPath));
                if (back == null)
                {
                    MessageWindow.Info("Не успях да върна елемента", "\"" + it.Name + "\" не можа да се върне на десктопа (може да е отворен или заключен). Затвори го и опитай пак.");
                    return false;
                }
            }
            return true;
        }

        // Маха елемента от дока; ако е бил взет от десктопа, го връща на същото място.
        public bool RemoveItem(DockConfig d, DockItem it)
        {
            if (!RestoreToDesktop(it)) return false;
            d.Items.Remove(it);
            Save();
            return true;
        }

        // Системна икона (Този компютър, Кошче...). hide=true -> скрива я от десктопа
        public DockItem AddShellItem(DockConfig d, string parse, string name, bool hide)
        {
            if (d.Items.Any(i => i.Path == parse)) return null;
            var it = new DockItem { Name = name ?? parse, SourceName = name ?? parse, Path = parse };
            var g = ShellItems.GuidOf(parse);
            if (hide && ShellItems.IsKnown(g) && !ShellItems.IsHiddenOnDesktop(g))
            {
                ShellItems.SetDesktopIconHidden(g, true);
                it.HidDesktopIcon = true;
            }
            d.Items.Add(it);
            Save();
            return it;
        }

        public void Move(DockConfig d, DockItem it, int dir)
        {
            int i = d.Items.IndexOf(it), j = i + dir;
            if (i < 0 || j < 0 || j >= d.Items.Count) return;
            d.Items.RemoveAt(i);
            d.Items.Insert(j, it);
            Save();
        }

        public void DeleteDock(DockConfig d)
        {
            if (!MessageWindow.Ask("Изтриване на дока",
                $"Да изтрия ли \"{d.Name}\"?\nИконите, които са били на десктопа, ще се върнат там.", "Изтрий", "Отказ")) return;
            foreach (var it in d.Items) RestoreToDesktop(it);
            if (settings.TryGetValue(d.Id, out var sw)) sw.Close();
            if (wins.TryGetValue(d.Id, out var w)) { w.Close(); wins.Remove(d.Id); }
            Config.Docks.Remove(d);
            Save();
        }

        public void OpenSettings(DockConfig d)
        {
            if (settings.TryGetValue(d.Id, out var s)) { s.Activate(); return; }
            var w = new SettingsWindow(this, d, wins[d.Id]);
            settings[d.Id] = w;
            w.Closed += (a, b) => settings.Remove(d.Id);
            w.Show();
        }

        public void RenameDock(DockConfig d)
        {
            var n = PromptWindow.Ask("Преименуване на дока", d.Name);
            if (string.IsNullOrWhiteSpace(n)) return;
            d.Name = n.Trim();
            wins[d.Id].Title = d.Name;
            Save();
        }

        void LockAll(bool v)
        {
            foreach (var d in Config.Docks) { d.Locked = v; wins[d.Id].Rebuild(); }
            Save();
        }

        // ---------- System Tray (модерно WPF меню) ----------
        System.Drawing.Icon LoadTrayIcon()
        {
            try
            {
                var sri = Application.GetResourceStream(new Uri("pack://application:,,,/ArcDock.ico"));
                return new System.Drawing.Icon(sri.Stream, WF.SystemInformation.SmallIconSize);
            }
            catch { return System.Drawing.SystemIcons.Application; }
        }

        void BuildTray()
        {
            helper = new Window
            {
                Width = 1, Height = 1, WindowStyle = WindowStyle.None, AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent, ShowInTaskbar = false, Topmost = true
            };
            tray = new WF.NotifyIcon { Icon = LoadTrayIcon(), Text = "ArcDock", Visible = true };
            tray.MouseUp += (s, e) =>
            {
                if (e.Button == WF.MouseButtons.Left || e.Button == WF.MouseButtons.Right) ShowTrayMenu();
            };
        }

        void ShowTrayMenu()
        {
            var pos = WF.Cursor.Position;
            helper.Left = 0; helper.Top = 0;
            helper.Show();
            var src = PresentationSource.FromVisual(helper);
            var dip = src.CompositionTarget.TransformFromDevice.Transform(new Point(pos.X, pos.Y));
            helper.Left = dip.X; helper.Top = dip.Y;
            helper.Activate();

            var m = BuildTrayMenu();
            m.PlacementTarget = helper;
            m.Placement = PlacementMode.Bottom;
            m.Closed += (s, e) => helper.Hide();
            m.IsOpen = true;
        }

        ContextMenu BuildTrayMenu()
        {
            var m = new ContextMenu();
            m.Items.Add(UI.Mi("Създай нов док за програми и папки", () => NewDock("Icons")));
            m.Items.Add(UI.Mi("Създай нов гейминг док (постери)", () => NewDock("Posters")));
            m.Items.Add(new Separator());

            foreach (var d in Config.Docks.ToList())
            {
                var sub = new MenuItem { Header = d.Name };
                sub.Items.Add(UI.Mi("Настройки…", () => OpenSettings(d)));
                sub.Items.Add(UI.Mi("Преименувай…", () => RenameDock(d)));
                sub.Items.Add(UI.Mi("Заключен", () => { d.Locked = !d.Locked; Save(); wins[d.Id].Rebuild(); }, d.Locked));
                sub.Items.Add(UI.Mi("Върни на видимо място", () => { d.X = 100; d.Y = 100; wins[d.Id].Left = 100; wins[d.Id].Top = 100; Save(); }));
                m.Items.Add(sub);
            }
            if (Config.Docks.Count > 0) m.Items.Add(new Separator());

            m.Items.Add(UI.Mi("Заключи всички докове", () => LockAll(true)));
            m.Items.Add(UI.Mi("Отключи всички докове", () => LockAll(false)));

            var theme = new MenuItem { Header = "Цветова тема" };
            foreach (var t in Themes.All)
            {
                var key = t.Key;
                theme.Items.Add(UI.Mi(t.Title, () => { Config.Theme = key; Themes.Apply(key); Save(); }, Config.Theme == key));
            }
            m.Items.Add(theme);
            m.Items.Add(new Separator());

            m.Items.Add(UI.Mi("Стартирай с Windows", () => Autostart.Set(!Autostart.Get()), Autostart.Get()));
            m.Items.Add(new Separator());
            m.Items.Add(UI.Mi("Изход", Exit));
            UI.KeepOnTop(m);
            return m;
        }

        void Exit()
        {
            tray.Visible = false;
            tray.Dispose();
            Application.Current.Shutdown();
        }
    }

    static class Autostart
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool Get()
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key);
            return k?.GetValue("ArcDock") != null;
        }

        public static void Set(bool on)
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key, true);
            if (on) k.SetValue("ArcDock", "\"" + Environment.ProcessPath + "\"");
            else k.DeleteValue("ArcDock", false);
        }

        // ако старата версия е била в автостарт - прехвърляме към ArcDock
        public static void MigrateFromOld()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key, true);
                if (k?.GetValue("VeBest") != null)
                {
                    k.DeleteValue("VeBest", false);
                    k.SetValue("ArcDock", "\"" + Environment.ProcessPath + "\"");
                }
            }
            catch { }
        }
    }
}
