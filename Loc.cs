namespace ArcDock
{
    public static class Loc
    {
        public static string Lang = "en";
        public static string T(string bg, string en) => Lang == "bg" ? bg : en;
    }
}
