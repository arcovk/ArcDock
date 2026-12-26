using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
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
            Loc.Lang = Config.Language == "bg" ? "bg" : "en";
            Themes.Apply(Config.Theme);
            DesktopWatcher.Start();

            if (!Config.Initialized && Config.Docks.Count == 0)
            {
                Config.Docks.Add(new DockConfig
                {
                    Type = "Icons",
                    Name = Loc.T("Програми 1", "Programs 1"),
                    Layout = "Vertical",
                    LaunchEffect = "Press",
                    X = 80, Y = 100, Anchored = true
                });
                Config.Docks.Add(new DockConfig
                {
                    Type = "Posters",
                    Name = Loc.T("Игри 1", "Games 1"),
                    Layout = "Horizontal",
                    LaunchEffect = "Neon",
                    X = 280, Y = 100, Anchored = true
                });
                Config.Initialized = true;
                Save();
            }

            foreach (var d in Config.Docks.ToList()) Open(d);
            BuildTray();
            tray.ShowBalloonTip(3000, "ArcDock", Loc.T("Работи в System Tray. Кликни иконата за меню.", "Running in the system tray. Click the icon for the menu."), WF.ToolTipIcon.Info);

            var warmup = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            warmup.Tick += (s, e) => { warmup.Stop(); if (DesktopWatcher.FullscreenMon == IntPtr.Zero) Memory.Trim(); };
            warmup.Start();

            var idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            idle.Tick += (s, e) => Memory.IdleTick();
            idle.Start();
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
                Layout = type == "Posters" ? "Horizontal" : "Vertical",
                LaunchEffect = type == "Posters" ? "Neon" : "Press",
                Name = (type == "Icons" ? Loc.T("Програми ", "Programs ") : Loc.T("Игри ", "Games ")) + n,
                X = 100 + off, Y = 100 + off, Anchored = true
            };
            Config.Docks.Add(d);
            Save();
            Open(d);
        }

        public DockItem AddPath(DockConfig d, string p)
        {
            IconLoader.Invalidate(p);
            bool dir = Directory.Exists(p);
            string baseName = dir ? Path.GetFileName(p.TrimEnd('\\')) : Path.GetFileNameWithoutExtension(p);
            var it = new DockItem { Name = baseName, SourceName = baseName, Path = p };
            if (Desktop.IsOnDesktop(p) && Desktop.Hide(p))
            {
                it.OriginalPath = p;
                Native.RefreshDesktop();
            }
            d.Items.Add(it);
            Save();
            return it;
        }

        bool RestoreToDesktop(DockItem it)
        {
            IconLoader.Invalidate(it.Path);
            if (it.HidDesktopIcon)
            {
                var g = ShellItems.GuidOf(it.Path);
                if (g != null) ShellItems.SetDesktopIconHidden(g, false);
                it.HidDesktopIcon = false;
                return true;
            }
            if (it.OriginalPath == null || string.IsNullOrEmpty(it.Path)) return true;
            if (!File.Exists(it.Path) && !Directory.Exists(it.Path)) return true;

            bool inPlace = string.Equals(it.Path, it.OriginalPath, StringComparison.OrdinalIgnoreCase);
            bool ok = inPlace
                ? Desktop.Show(it.Path)
                : Desktop.Move(it.Path, Path.GetDirectoryName(it.OriginalPath)) != null;
            if (!ok)
            {
                MessageWindow.Info(Loc.T("Не успях да върна елемента", "Couldn't restore the item"), "\"" + it.Name + "\" " + Loc.T("не можа да се върне на десктопа (може да е отворен или заключен). Затвори го и опитай пак.", "could not be returned to the desktop (it may be open or locked). Close it and try again."));
                return false;
            }
            Native.RefreshDesktop();
            return true;
        }

        public bool RemoveItem(DockConfig d, DockItem it)
        {
            if (!RestoreToDesktop(it)) return false;
            d.Items.Remove(it);
            Save();
            return true;
        }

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

        public void DeleteDock(DockConfig d)
        {
            if (!MessageWindow.Ask(Loc.T("Изтриване на дока", "Delete dock"),
                Loc.T($"Да изтрия ли \"{d.Name}\"?\nИконите, които са били на десктопа, ще се върнат там.",
                      $"Delete \"{d.Name}\"?\nIcons that came from the desktop will be returned there."),
                Loc.T("Изтрий", "Delete"), Loc.T("Отказ", "Cancel"))) return;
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
            var n = PromptWindow.Ask(Loc.T("Преименуване на дока", "Rename dock"), d.Name);
            if (string.IsNullOrWhiteSpace(n)) return;
            d.Name = n.Trim();
            wins[d.Id].Title = d.Name;
            Save();
        }

        void SetLanguage(string lang)
        {
            Loc.Lang = lang;
            Config.Language = lang;
            Save();
            foreach (var sw in settings.Values.ToList()) sw.Close();
            foreach (var w in wins.Values) w.Rebuild();
        }

        void ReturnAll()
        {
            if (!MessageWindow.Ask(Loc.T("Върни всички икони", "Return all icons"),
                Loc.T("Всички икони, взети от десктопа, ще се върнат там и ще се махнат от доковете. Продължаваш ли?",
                      "All icons taken from the desktop will return there and be removed from the docks. Continue?"),
                Loc.T("Върни", "Return"), Loc.T("Отказ", "Cancel"))) return;
            foreach (var d in Config.Docks)
                foreach (var it in d.Items.Where(i => i.OriginalPath != null || i.HidDesktopIcon).ToList())
                    if (RestoreToDesktop(it)) d.Items.Remove(it);
            Save();
            foreach (var w in wins.Values) w.Rebuild();
        }

        void LockAll(bool v)
        {
            foreach (var d in Config.Docks) { d.Locked = v; wins[d.Id].Rebuild(); }
            Save();
        }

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
            m.Items.Add(UI.Mi(Loc.T("Създай нов док за програми и папки", "Create a new program & folder dock"), () => NewDock("Icons"), false, "dock"));
            m.Items.Add(UI.Mi(Loc.T("Създай нов гейминг док (постери)", "Create a new gaming dock (posters)"), () => NewDock("Posters"), false, "gamepad"));
            m.Items.Add(new Separator());

            foreach (var d in Config.Docks.ToList())
            {
                var sub = UI.Sub(d.Name, d.Type == "Posters" ? "gamepad" : "dock");
                sub.Items.Add(UI.Mi(Loc.T("Настройки…", "Settings…"), () => OpenSettings(d), false, "settings"));
                sub.Items.Add(UI.Mi(Loc.T("Преименувай…", "Rename…"), () => RenameDock(d), false, "edit"));
                sub.Items.Add(UI.Mi(Loc.T("Заключен", "Locked"), () => { d.Locked = !d.Locked; Save(); wins[d.Id].Rebuild(); }, d.Locked, d.Locked ? "lock" : "unlock"));
                sub.Items.Add(UI.Mi(Loc.T("Върни на видимо място", "Move to a visible spot"), () => { d.X = 100; d.Y = 100; Save(); wins[d.Id].Rebuild(); }, false, "pin"));
                m.Items.Add(sub);
            }
            if (Config.Docks.Count > 0) m.Items.Add(new Separator());

            m.Items.Add(UI.Mi(Loc.T("Заключи всички докове", "Lock all docks"), () => LockAll(true), false, "lock"));
            m.Items.Add(UI.Mi(Loc.T("Отключи всички докове", "Unlock all docks"), () => LockAll(false), false, "unlock"));

            m.Items.Add(UI.Mi(Loc.T("Върни всички икони на десктопа", "Return all icons to desktop"), ReturnAll, false, "remove"));

            var theme = UI.Sub(Loc.T("Цветова тема", "Color theme"), "palette");
            foreach (var t in Themes.All)
            {
                var key = t.Key;
                theme.Items.Add(UI.Mi(Themes.NameOf(t), () => { Config.Theme = key; Themes.Apply(key); Save(); }, Config.Theme == key, null, UI.Swatch(t.Accent, 11)));
            }
            m.Items.Add(theme);

            var lang = UI.Sub(Loc.T("Език", "Language"), "globe");
            lang.Items.Add(UI.Mi("English", () => SetLanguage("en"), Loc.Lang == "en", "globe"));
            lang.Items.Add(UI.Mi("Български", () => SetLanguage("bg"), Loc.Lang == "bg", "globe"));
            m.Items.Add(lang);
            m.Items.Add(new Separator());

            m.Items.Add(UI.Mi(Loc.T("Стартирай с Windows", "Start with Windows"), () => Autostart.Set(!Autostart.Get()), Autostart.Get(), "power"));
            m.Items.Add(new Separator());
            m.Items.Add(UI.Mi(Loc.T("Изход", "Exit"), Exit, false, "exit"));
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
    }
}
