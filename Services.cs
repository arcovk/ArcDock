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
    public static class Launcher
    {
        public static void Run(DockItem it)
        {
            try
            {
                string target = it.Path;
                if (string.IsNullOrEmpty(target) && !string.IsNullOrEmpty(it.SteamAppId))
                    target = "steam://rungameid/" + it.SteamAppId;
                if (target.StartsWith("::{"))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "shell:" + target) { UseShellExecute = true });
                    return;
                }
                var psi = new ProcessStartInfo(target) { UseShellExecute = true };
                if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                    psi.WorkingDirectory = Path.GetDirectoryName(target);
                Process.Start(psi);
            }
            catch (Exception ex) { MessageWindow.Info(Loc.T("Грешка при стартиране", "Launch error"), ex.Message); }
        }
    }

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

        static readonly StringBuilder classBuf = new StringBuilder(256);
        static string Class(IntPtr h) { classBuf.Clear(); GetClassName(h, classBuf, 256); return classBuf.ToString(); }

        public static bool IsDesktopAt(int x, int y, IntPtr ownWindow)
        {
            var h = WindowFromPoint(new POINT { X = x, Y = y });
            if (h == IntPtr.Zero) return false;
            var root = GetAncestor(h, 2);
            if (root == IntPtr.Zero) root = h;
            if (root == ownWindow) return true;
            var c = Class(root);
            return c == "Progman" || c == "WorkerW";
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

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
        public static IntPtr Hook(uint evMin, uint evMax, WinEventProc cb) => SetWinEventHook(evMin, evMax, IntPtr.Zero, cb, 0, 0, 0);

        public static bool AnyAppWindow()
        {
            uint me = (uint)Environment.ProcessId;
            bool any = false;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                int ex = GetWindowLong(h, -20);
                if ((ex & 0x80) != 0 && (ex & 0x40000) == 0) return true;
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

    public static class DesktopWatcher
    {
        public static event Action<bool> Changed;
        public static bool Shown { get; private set; }

        static readonly int[] delays = { 40, 120, 300 };
        static DispatcherTimer idle, burst;
        static Native.WinEventProc proc;
        static int step;

        public static void Start()
        {
            if (proc != null) return;
            proc = OnEvent;
            Native.Hook(0x0003, 0x0003, proc);
            Native.Hook(0x0016, 0x0017, proc);
            idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            idle.Tick += (s, e) => Check();
            idle.Start();
            burst = new DispatcherTimer();
            burst.Tick += OnBurst;
            Check();
        }

        static void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            Check();
            step = 0;
            burst.Stop();
            burst.Interval = TimeSpan.FromMilliseconds(delays[0]);
            burst.Start();
        }

        static void OnBurst(object sender, EventArgs e)
        {
            Check();
            if (++step < delays.Length) burst.Interval = TimeSpan.FromMilliseconds(delays[step]);
            else burst.Stop();
        }

        static void Check()
        {
            bool now = !Native.AnyAppWindow();
            if (now != Shown) { Shown = now; Changed?.Invoke(now); }
        }
    }

    public static class Memory
    {
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

        static DateTime last = DateTime.UtcNow;
        static bool dirty = true;

        public static void Touch() { last = DateTime.UtcNow; dirty = true; }

        public static void IdleTick()
        {
            if (dirty && (DateTime.UtcNow - last).TotalSeconds >= 30) Trim();
        }

        public static void Trim()
        {
            dirty = false;
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
            SetProcessWorkingSetSize(GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1));
        }
    }

    public static class IconLoader
    {
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbm); }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr fd, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int showCmd);
            void SetShowCmd(int showCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int cch, out int icon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int icon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        static readonly int[] buckets = { 32, 48, 64, 96, 128, 192, 256 };
        static readonly Dictionary<string, (int Size, BitmapSource Img)> cache = new Dictionary<string, (int, BitmapSource)>();

        static int Bucket(double pixels)
        {
            foreach (var b in buckets) if (pixels <= b) return b;
            return 256;
        }

        public static BitmapSource Get(string path, double pixels)
        {
            if (string.IsNullOrEmpty(path)) return null;
            int size = Bucket(pixels);
            if (cache.TryGetValue(path, out var hit) && hit.Size == size) return hit.Img;
            BitmapSource r = null;
            try { r = Shell(ResolveIconPath(path), size); } catch { }
            if (r == null) { try { r = Shell(path, size); } catch { } }
            if (r != null) cache[path] = (size, r);
            return r;
        }

        static BitmapSource Shell(string path, int size)
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var f);
            try
            {
                int hr = f.GetImage(new SIZE { cx = size, cy = size }, 0x4, out var h);
                if (hr != 0 || h == IntPtr.Zero) return null;
                try
                {
                    var src = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    return src;
                }
                finally { DeleteObject(h); }
            }
            finally { Marshal.ReleaseComObject(f); }
        }

        static void ReadLink(string lnk, out string target, out string icon)
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(lnk, 0);
                var sb = new StringBuilder(520);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                target = sb.ToString();
                sb.Clear();
                link.GetIconLocation(sb, sb.Capacity, out _);
                icon = sb.ToString();
            }
            finally { Marshal.ReleaseComObject(link); }
        }

        public static string ShortcutTarget(string lnk)
        {
            try { ReadLink(lnk, out var target, out _); return target; }
            catch { return null; }
        }

        static string ResolveIconPath(string p)
        {
            try
            {
                var ext = Path.GetExtension(p).ToLowerInvariant();
                if (ext == ".lnk")
                {
                    ReadLink(p, out var t, out var icon);
                    string ico = Environment.ExpandEnvironmentVariables(icon ?? "");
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

    public static class Desktop
    {
        static string U => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        static string C => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

        static bool Same(string a, string b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
            string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        public static bool Hide(string path)
        {
            try
            {
                File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden | FileAttributes.System);
                return true;
            }
            catch { return false; }
        }

        public static bool Show(string path)
        {
            try
            {
                File.SetAttributes(path, File.GetAttributes(path) & ~(FileAttributes.Hidden | FileAttributes.System));
                return true;
            }
            catch { return false; }
        }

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
                return items[0].GetProperty("id").GetInt32().ToString();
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
            foreach (var u in new[] {
                $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_600x900_2x.jpg",
                $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_600x900.jpg",
                $"https://cdn.akamai.steamstatic.com/steam/apps/{id}/library_600x900_2x.jpg",
                $"https://cdn.akamai.steamstatic.com/steam/apps/{id}/library_600x900.jpg" })
                if (await TryUrl(u, dst)) return true;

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

        public static async Task<bool> ResolveAsync(DockItem it)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string id = it.SteamAppId ?? AppIdFromUrl(it.Path) ?? AppIdFromInstall(it.Path);
                var ids = new List<string>();
                if (id != null) ids.Add(id);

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
                    var jpg = Path.Combine(Dir, cur + ".jpg");
                    if (await Download(cur, jpg)) { it.PosterPath = jpg; it.SteamAppId = cur; return true; }
                }
            }
            catch { }
            return false;
        }
    }

    public static class ShellItems
    {
        public static readonly (string Guid, string Bg, string En)[] Known =
        {
            ("{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "Този компютър", "This PC"),
            ("{645FF040-5081-101B-9F08-00AA002F954E}", "Кошче", "Recycle Bin"),
            ("{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", "Контролен панел", "Control Panel"),
            ("{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", "Мрежа", "Network"),
            ("{59031A47-3F72-44A7-89C5-5595FE6B30EE}", "Потребителски файлове", "User files"),
        };

        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";

        public static string GuidOf(string parse) =>
            parse != null && parse.StartsWith("::{") && parse.EndsWith("}") ? parse.Substring(2) : null;

        public static bool IsKnown(string guid) =>
            guid != null && Known.Any(k => k.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase));

        public static string Title(string guid)
        {
            var k = Known.First(x => x.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase));
            return Loc.T(k.Bg, k.En);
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
        static readonly Guid IID_IShellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        public static bool Has(IDataObject d) => d.GetDataPresent("Shell IDList Array");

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
                        it.GetDisplayName(0x80028000, out var parse);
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
