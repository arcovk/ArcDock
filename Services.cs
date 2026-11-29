using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ArcDock
{
    // ---------- Стартиране ----------
    public static class Launcher
    {
        public static void Run(DockItem it)
        {
            try
            {
                string target = it.Path;
                if (string.IsNullOrEmpty(target) && !string.IsNullOrEmpty(it.SteamAppId))
                    target = "steam://rungameid/" + it.SteamAppId;
                if (target.StartsWith("::{"))   // системна икона (Този компютър, Кошче...)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "shell:" + target) { UseShellExecute = true });
                    return;
                }
                var psi = new ProcessStartInfo(target) { UseShellExecute = true };
                if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                    psi.WorkingDirectory = Path.GetDirectoryName(target);
                Process.Start(psi);
            }
            catch (Exception ex) { MessageWindow.Info("Грешка при стартиране", ex.Message); }
        }
    }

    // ---------- Win32 помощници ----------
    public static class Native
    {
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);

        static string Class(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }

        // Дали точката (в пиксели) е върху самия десктоп? Прозрачните зони на собствения ни док се броят за десктоп.
        public static bool IsDesktopAt(int x, int y, IntPtr ownWindow)
        {
            var h = WindowFromPoint(new POINT { X = x, Y = y });
            if (h == IntPtr.Zero) return false;
            var root = GetAncestor(h, 2 /* GA_ROOT */);
            if (root == IntPtr.Zero) root = h;
            if (root == ownWindow) return true;
            var c = Class(root);
            return c == "Progman" || c == "WorkerW";
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

        // Опреснява иконите на десктопа (като F5)
        public static void RefreshDesktop()
        {
            try
            {
                IntPtr def = FindWindowEx(FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
                if (def == IntPtr.Zero)
                {
                    IntPtr w = IntPtr.Zero;
                    while ((w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
                    {
                        def = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
                        if (def != IntPtr.Zero) break;
                    }
                }
                if (def != IntPtr.Zero) PostMessage(def, 0x111, (IntPtr)0x7103, IntPtr.Zero);
            }
            catch { }
        }

        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint evMin, uint evMax, IntPtr mod, WinEventProc cb, uint pid, uint tid, uint flags);
        public static IntPtr Hook(uint evMin, uint evMax, WinEventProc cb) => SetWinEventHook(evMin, evMax, IntPtr.Zero, cb, 0, 0, 0 /* OUTOFCONTEXT */);

        // Има ли видим, неминимизиран прозорец на друго приложение?
        public static bool AnyAppWindow()
        {
            uint me = (uint)Environment.ProcessId;
            bool any = false;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                int ex = GetWindowLong(h, -20);
                if ((ex & 0x80) != 0 && (ex & 0x40000) == 0) return true;   // tool window
                if (GetWindowTextLength(h) == 0) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == me) return true;
                if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
                var c = Class(h);
                if (c == "Progman" || c == "WorkerW" || c.StartsWith("Shell_") || c == "Windows.UI.Core.CoreWindow") return true;
                any = true;
                return false;
            }, IntPtr.Zero);
            return any;
        }
    }

    // ---------- Win+D: когато десктопът е показан, докът се вдига над него ----------
    // Реагира веднага на събития на Windows (смяна на фокус, минимизиране), затова премигването е минимално.
    public static class DesktopWatcher
    {
        public static event Action<bool> Changed;
        public static bool Shown { get; private set; }
        public static bool Enabled { get; set; } = true;
        static DispatcherTimer timer;
        static Native.WinEventProc proc;   // държим го жив

        public static void Start()
        {
            if (timer != null) return;
            proc = OnEvent;
            Native.Hook(0x0003, 0x0003, proc);   // EVENT_SYSTEM_FOREGROUND
            Native.Hook(0x0016, 0x0017, proc);   // MINIMIZESTART..MINIMIZEEND
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };   // резервна проверка
            timer.Tick += (s, e) => Check();
            timer.Start();
        }

        static void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            Check();
            foreach (var ms in new[] { 40, 120, 300 })   // прозорците се минимизират последователно
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                t.Tick += (s, e) => { t.Stop(); Check(); };
                t.Start();
            }
        }

        public static void Recheck() => Check();

        static void Check()
        {
            bool now = Enabled && !Native.AnyAppWindow();
            if (now != Shown) { Shown = now; Changed?.Invoke(now); }
        }
    }

    // ---------- Икони с висока резолюция (до 256px) през Windows Shell ----------
    public static class IconLoader
    {
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbm); }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        static readonly Dictionary<string, BitmapSource> cache = new Dictionary<string, BitmapSource>();

        public static BitmapSource Get(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (cache.TryGetValue(path, out var c)) return c;
            BitmapSource r = null;
            try { r = Shell(ResolveIconPath(path)); } catch { }
            if (r == null) { try { r = Shell(path); } catch { } }
            if (r != null) cache[path] = r;
            return r;
        }

        static BitmapSource Shell(string path)
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var f);
            int hr = f.GetImage(new SIZE { cx = 256, cy = 256 }, 0x4 /* ICONONLY */, out var h);
            if (hr != 0 || h == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally { DeleteObject(h); }
        }

        public static string ShortcutTarget(string lnk)
        {
            try
            {
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic l = sh.CreateShortcut(lnk);
                return (string)l.TargetPath;
            }
            catch { return null; }
        }

        static string ResolveIconPath(string p)
        {
            try
            {
                var ext = Path.GetExtension(p).ToLowerInvariant();
                if (ext == ".lnk")
                {
                    dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                    dynamic l = sh.CreateShortcut(p);
                    string ico = Environment.ExpandEnvironmentVariables((string)l.IconLocation ?? "");
                    string t = (string)l.TargetPath;
                    if (!string.IsNullOrEmpty(ico))
                    {
                        var ip = ico.Split(',')[0].Trim();
                        if (ip.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) && File.Exists(ip)) return ip;
                    }
                    if (!string.IsNullOrEmpty(t) && (File.Exists(t) || Directory.Exists(t))) return t;
                }
                else if (ext == ".url")
                {
                    foreach (var line in File.ReadLines(p))
                        if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
                        {
                            var f = line.Substring(9).Trim();
                            if (File.Exists(f)) return f;
                        }
                }
            }
            catch { }
            return p;
        }
    }

    // ---------- Десктоп: местене към/от "склад" ----------
    public static class Desktop
    {
        static string U => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        static string C => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

        static bool Same(string a, string b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
            string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        public static bool IsOnDesktop(string p)
        {
            try
            {
                var d = Path.GetDirectoryName(Path.GetFullPath(p).TrimEnd('\\'));
                return Same(d, U) || Same(d, C);
            }
            catch { return false; }
        }

        static string Unique(string dir, string name)
        {
            var dst = Path.Combine(dir, name);
            int i = 1;
            string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
            while (File.Exists(dst) || Directory.Exists(dst)) dst = Path.Combine(dir, $"{stem} ({i++}){ext}");
            return dst;
        }

        public static string Move(string src, string destDir)
        {
            try
            {
                Directory.CreateDirectory(destDir);
                var dst = Unique(destDir, Path.GetFileName(src.TrimEnd('\\')));
                if (Directory.Exists(src)) Directory.Move(src, dst); else File.Move(src, dst);
                return dst;
            }
            catch { return null; }
        }
    }

    // ---------- Постери: Steam локално -> търсене по име в Steam -> сваляне от CDN ----------
    public static class PosterService
    {
        static readonly HttpClient http = CreateClient();
        static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 ArcDock/2.0");
            return c;
        }

        public static string Dir => Path.Combine(AppConfig.Dir, "Posters");

        static string SteamPath()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                return (k?.GetValue("SteamPath") as string)?.Replace('/', '\\');
            }
            catch { return null; }
        }

        static string AppIdFromUrl(string path)
        {
            try
            {
                if (path != null && path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                    foreach (var l in File.ReadLines(path))
                        if (l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                        {
                            var m = Regex.Match(l, @"rungameid/(\d+)");
                            if (m.Success) return m.Groups[1].Value;
                        }
            }
            catch { }
            return null;
        }

        static string AppIdFromInstall(string path)
        {
            try
            {
                var p = path;
                if (p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) p = IconLoader.ShortcutTarget(p) ?? p;
                var m = Regex.Match(p, @"^(.*\\steamapps)\\common\\([^\\]+)\\", RegexOptions.IgnoreCase);
                if (!m.Success) return null;
                foreach (var f in Directory.EnumerateFiles(m.Groups[1].Value, "appmanifest_*.acf"))
                    if (Regex.IsMatch(File.ReadAllText(f), "\"installdir\"\\s+\"" + Regex.Escape(m.Groups[2].Value) + "\"", RegexOptions.IgnoreCase))
                        return Regex.Match(Path.GetFileName(f), @"\d+").Value;
            }
            catch { }
            return null;
        }

        // Търси локално в Steam: librarycache (вкл. всички подпапки) и потребителските "grid" постери
        static string LocalFor(string id)
        {
            var sp = SteamPath();
            if (sp == null) return null;
            try
            {
                var cache = Path.Combine(sp, "appcache", "librarycache");
                if (Directory.Exists(cache))
                {
                    var d = Path.Combine(cache, id);
                    if (Directory.Exists(d))
                    {
                        var f = Directory.EnumerateFiles(d, "library_600x900*.jpg", SearchOption.AllDirectories).FirstOrDefault()
                             ?? Directory.EnumerateFiles(d, "library_600x900*.png", SearchOption.AllDirectories).FirstOrDefault();
                        if (f != null) return f;
                    }
                    var flat = Path.Combine(cache, id + "_library_600x900.jpg");
                    if (File.Exists(flat)) return flat;
                }
                var ud = Path.Combine(sp, "userdata");
                if (Directory.Exists(ud))
                    foreach (var user in Directory.EnumerateDirectories(ud))
                    {
                        var grid = Path.Combine(user, "config", "grid");
                        if (!Directory.Exists(grid)) continue;
                        var g = Directory.EnumerateFiles(grid, id + "p.*").FirstOrDefault();
                        if (g != null) return g;
                    }
            }
            catch { }
            return null;
        }

        // Почиства името на пряк път за търсене
        static IEnumerable<string> Candidates(DockItem it)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in new[] { it.SourceName, it.Name })
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var s = raw.Replace("™", "").Replace("®", "").Replace("©", "").Replace('_', ' ');
                s = Regex.Replace(s, @"\s*[-–]\s*Shortcut\b", "", RegexOptions.IgnoreCase);
                s = Regex.Replace(s, @"\bShortcut\b", "", RegexOptions.IgnoreCase);
                s = Regex.Replace(s, @"\s*\(\d+\)\s*$", "");
                s = Regex.Replace(s, @"\s+", " ").Trim();
                if (s.Length == 0) continue;
                var noParens = Regex.Replace(s, @"\s*[\(\[].*?[\)\]]", "").Trim();
                var plain = Regex.Replace(s, @"[^\p{L}\p{N}]+", " ").Trim();
                foreach (var c in new[] { s, noParens, plain })
                    if (c.Length > 0 && seen.Add(c)) yield return c;
            }
        }

        static async Task<string> SearchAppId(string name)
        {
            var url = "https://store.steampowered.com/api/storesearch/?term=" + Uri.EscapeDataString(name) + "&l=english&cc=us";
            var json = await http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("items", out var items) && items.GetArrayLength() > 0)
                return items[0].GetProperty("id").GetInt32().ToString();   // първия резултат
            return null;
        }

        static async Task<bool> TryUrl(string url, string dst)
        {
            try
            {
                var r = await http.GetAsync(url);
                if (!r.IsSuccessStatusCode) return false;
                var bytes = await r.Content.ReadAsByteArrayAsync();
                if (bytes.Length < 2000) return false;
                File.WriteAllBytes(dst, bytes);
                return true;
            }
            catch { return false; }
        }

        static async Task<bool> Download(string id, string dst)
        {
            // 1) класическите адреси на CDN
            foreach (var u in new[] {
                $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_600x900_2x.jpg",
                $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_600x900.jpg",
                $"https://cdn.akamai.steamstatic.com/steam/apps/{id}/library_600x900_2x.jpg",
                $"https://cdn.akamai.steamstatic.com/steam/apps/{id}/library_600x900.jpg" })
                if (await TryUrl(u, dst)) return true;

            // 2) по-новите игри имат хеширани пътища - взимаме ги от Steam Store API
            try
            {
                var input = "{\"ids\":[{\"appid\":" + id + "}],\"context\":{\"language\":\"english\",\"country_code\":\"US\"},\"data_request\":{\"include_assets\":true}}";
                var js = await http.GetStringAsync("https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json=" + Uri.EscapeDataString(input));
                using var doc = JsonDocument.Parse(js);
                var item = doc.RootElement.GetProperty("response").GetProperty("store_items")[0];
                var assets = item.GetProperty("assets");
                var fmt = assets.GetProperty("asset_url_format").GetString();
                foreach (var key in new[] { "library_capsule_2x", "library_capsule" })
                {
                    if (!assets.TryGetProperty(key, out var f)) continue;
                    var rel = fmt.Replace("${FILENAME}", f.GetString());
                    foreach (var host in new[] { "https://shared.cloudflare.steamstatic.com/store_item_assets/", "https://shared.akamai.steamstatic.com/store_item_assets/" })
                        if (await TryUrl(host + rel, dst)) return true;
                }
            }
            catch { }
            return false;
        }

        public static async Task<bool> ResolveAsync(DockItem it, bool online)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string id = it.SteamAppId ?? AppIdFromUrl(it.Path) ?? AppIdFromInstall(it.Path);
                var ids = new List<string>();
                if (id != null) ids.Add(id);

                if (online)
                    foreach (var cand in Candidates(it))
                    {
                        try
                        {
                            var found = await SearchAppId(cand);
                            if (found != null && !ids.Contains(found)) ids.Add(found);
                            if (ids.Count > 0 && id == null) break;
                        }
                        catch { }
                    }

                foreach (var cur in ids)
                {
                    var local = LocalFor(cur);
                    if (local != null)
                    {
                        var dst = Path.Combine(Dir, cur + Path.GetExtension(local));
                        File.Copy(local, dst, true);
                        it.PosterPath = dst; it.SteamAppId = cur;
                        return true;
                    }
                    if (online)
                    {
                        var dst = Path.Combine(Dir, cur + ".jpg");
                        if (await Download(cur, dst)) { it.PosterPath = dst; it.SteamAppId = cur; return true; }
                    }
                }
            }
            catch { }
            return false;
        }
    }

    // ---------- Системни икони (Този компютър, Кошче...) ----------
    public static class ShellItems
    {
        public static readonly (string Guid, string Title)[] Known =
        {
            ("{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "Този компютър"),
            ("{645FF040-5081-101B-9F08-00AA002F954E}", "Кошче"),
            ("{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", "Контролен панел"),
            ("{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", "Мрежа"),
            ("{59031A47-3F72-44A7-89C5-5595FE6B30EE}", "Потребителски файлове"),
        };

        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";
        static readonly Dictionary<string, string> titles = new Dictionary<string, string>();

        public static string GuidOf(string parse) =>
            parse != null && parse.StartsWith("::{") && parse.EndsWith("}") ? parse.Substring(2) : null;

        public static bool IsKnown(string guid) =>
            guid != null && Known.Any(k => k.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase));

        public static string Title(string guid)
        {
            if (titles.TryGetValue(guid, out var t)) return t;
            t = ShellDrop.DisplayName("::" + guid) ?? Known.First(k => k.Guid == guid).Title;
            titles[guid] = t;
            return t;
        }

        public static bool IsHiddenOnDesktop(string guid)
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(guid) is int v && v == 1; }
            catch { return false; }
        }

        public static void SetDesktopIconHidden(string guid, bool hidden)
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(Key);
                k.SetValue(guid, hidden ? 1 : 0, RegistryValueKind.DWord);
                Native.RefreshDesktop();
            }
            catch { }
        }
    }

    // ---------- Пускане на виртуални елементи (без файлов път) ----------
    public static class ShellDrop
    {
        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attr);
            void Compare(IShellItem psi, uint hint, out int order);
        }

        [DllImport("shell32.dll")] static extern IntPtr ILCombine(IntPtr a, IntPtr b);
        [DllImport("shell32.dll")] static extern void ILFree(IntPtr pidl);
        [DllImport("shell32.dll", PreserveSig = false)]
        static extern void SHCreateItemFromIDList(IntPtr pidl, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false, EntryPoint = "SHCreateItemFromParsingName")]
        static extern void SHCreateItemFromParsingNameItem(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

        static readonly Guid IID_IShellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        public static string DisplayName(string parsing)
        {
            try
            {
                var iid = IID_IShellItem;
                SHCreateItemFromParsingNameItem(parsing, IntPtr.Zero, ref iid, out var it);
                it.GetDisplayName(0, out var n);
                return n;
            }
            catch { return null; }
        }

        public static bool Has(IDataObject d) => d.GetDataPresent("Shell IDList Array");

        // Чете виртуалните елементи от влаченето (напр. "Този компютър" от десктопа)
        public static List<(string Parse, string Name)> Read(IDataObject d)
        {
            var res = new List<(string, string)>();
            try
            {
                if (!(d.GetData("Shell IDList Array") is MemoryStream ms)) return res;
                var b = ms.ToArray();
                int cidl = BitConverter.ToInt32(b, 0);
                var off = new int[cidl + 1];
                for (int i = 0; i <= cidl; i++) off[i] = BitConverter.ToInt32(b, 4 + 4 * i);

                IntPtr Alloc(int o)
                {
                    int len = b.Length - o;
                    var p = Marshal.AllocHGlobal(len);
                    Marshal.Copy(b, o, p, len);
                    return p;
                }

                var folder = Alloc(off[0]);
                for (int k = 1; k <= cidl; k++)
                {
                    var child = Alloc(off[k]);
                    var abs = ILCombine(folder, child);
                    try
                    {
                        var iid = IID_IShellItem;
                        SHCreateItemFromIDList(abs, ref iid, out var it);
                        it.GetDisplayName(0x80028000 /* DESKTOPABSOLUTEPARSING */, out var parse);
                        it.GetDisplayName(0, out var name);
                        if (!string.IsNullOrEmpty(parse)) res.Add((parse, name));
                    }
                    catch { }
                    finally { if (abs != IntPtr.Zero) ILFree(abs); Marshal.FreeHGlobal(child); }
                }
                Marshal.FreeHGlobal(folder);
            }
            catch { }
            return res;
        }
    }
}
