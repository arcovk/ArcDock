using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ArcDock
{
    public class DockItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string SourceName { get; set; }
        public string Path { get; set; } = "";
        public string OriginalPath { get; set; }
        public bool IsSeparator { get; set; }
        public bool HidDesktopIcon { get; set; }
        public string PosterPath { get; set; }
        public string SteamAppId { get; set; }
    }

    public class DockConfig
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "Dock";
        public string Type { get; set; } = "Icons";
        public string Layout { get; set; } = "Vertical";
        public bool LabelRight { get; set; } = true;
        public bool LabelTop { get; set; } = false;
        public bool ShowLabels { get; set; } = true;
        public bool LabelFrame { get; set; } = false;
        public string LaunchEffect { get; set; } = "Press";
        public string ReturnEffect { get; set; } = "Poof";
        public int SeparatorSize { get; set; } = 32;
        public int IconSize { get; set; } = 64;
        public int Columns { get; set; } = 1;
        public int PosterWidth { get; set; } = 140;
        public bool Locked { get; set; }
        public bool Anchored { get; set; }
        public double X { get; set; } = 100;
        public double Y { get; set; } = 100;
        public List<DockItem> Items { get; set; } = new List<DockItem>();
    }

    public class AppConfig
    {
        public List<DockConfig> Docks { get; set; } = new List<DockConfig>();
        public string Theme { get; set; } = "Midnight";
        public string Language { get; set; } = "en";
        public bool Initialized { get; set; }

        public static string Dir { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "Data");
        static string ConfigFile => System.IO.Path.Combine(Dir, "config.json");

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(ConfigFile))
                {
                    var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigFile)) ?? new AppConfig();
                    if (cfg.Docks.Count > 0) cfg.Initialized = true;
                    foreach (var d in cfg.Docks)
                        foreach (var it in d.Items)
                        {
                            it.Path = Rebase(it.Path);
                            it.PosterPath = Rebase(it.PosterPath);
                        }
                    return cfg;
                }
            }
            catch { }
            return new AppConfig();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(ConfigFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        static string Rebase(string p)
        {
            if (string.IsNullOrEmpty(p) || File.Exists(p) || Directory.Exists(p)) return p;
            var m = Regex.Match(p, @"\\(?:ArcDock|Data)\\(Stash|Posters)\\(.+)$");
            if (!m.Success) return p;
            var moved = System.IO.Path.Combine(Dir, m.Groups[1].Value, m.Groups[2].Value);
            return File.Exists(moved) || Directory.Exists(moved) ? moved : p;
        }
    }
}
