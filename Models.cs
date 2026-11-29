using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ArcDock
{
    public class DockItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";          // показвано име (може да се преименува)
        public string SourceName { get; set; }          // оригинално име на файла - с него се търси постер
        public string Path { get; set; } = "";
        public string OriginalPath { get; set; }        // къде е бил на десктопа
        public bool IsSeparator { get; set; }
        public bool HidDesktopIcon { get; set; }        // системна икона (Този компютър...), скрита от десктопа
        public string PosterPath { get; set; }
        public string SteamAppId { get; set; }
    }

    public class DockConfig
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "Dock";
        public string Type { get; set; } = "Icons";        // Icons | Posters
        public string Layout { get; set; } = "Vertical";   // Vertical | Horizontal
        public bool LabelRight { get; set; } = true;       // за вертикален: отдясно/отляво
        public bool LabelTop { get; set; } = false;        // за хоризонтален: отгоре/отдолу
        public bool ShowLabels { get; set; } = true;        // надписи при посочване (икони и постери)
        public bool LabelFrame { get; set; } = false;      // рамка/фон около надписа (по подразбиране без)
        public int SeparatorSize { get; set; } = 32;       // ширина на разделителя (px)
        public int IconSize { get; set; } = 64;
        public int Columns { get; set; } = 2;              // колони (вертикален) или редове (хоризонтален)
        public int PosterWidth { get; set; } = 140;
        public bool Locked { get; set; }
        public double X { get; set; } = 100;
        public double Y { get; set; } = 100;
        public List<DockItem> Items { get; set; } = new List<DockItem>();
    }

    public class AppConfig
    {
        public List<DockConfig> Docks { get; set; } = new List<DockConfig>();
        public bool AllowOnline { get; set; } = true;
        public bool DesktopPeekFix { get; set; } = true;   // докове видими при Win+D
        public string Theme { get; set; } = "Midnight";

        static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static string Dir => System.IO.Path.Combine(AppData, "ArcDock");
        static string OldDir => System.IO.Path.Combine(AppData, "VeBest");
        static string ConfigFile => System.IO.Path.Combine(Dir, "config.json");

        public static AppConfig Load()
        {
            bool migrated = false;
            try
            {
                // миграция от старата версия (VeBest -> ArcDock)
                if (!Directory.Exists(Dir) && Directory.Exists(OldDir)) { Directory.Move(OldDir, Dir); migrated = true; }
                if (File.Exists(ConfigFile))
                {
                    var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigFile)) ?? new AppConfig();
                    if (migrated)
                    {
                        foreach (var d in cfg.Docks)
                            foreach (var it in d.Items)
                            {
                                it.Path = it.Path?.Replace(OldDir, Dir, StringComparison.OrdinalIgnoreCase);
                                it.PosterPath = it.PosterPath?.Replace(OldDir, Dir, StringComparison.OrdinalIgnoreCase);
                            }
                        cfg.Save();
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
    }
}
