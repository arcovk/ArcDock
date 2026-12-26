using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ArcDock
{
    public static class Themes
    {
        public static readonly (string Key, string Bg, string En, string Accent, string Tint, bool Light)[] All =
        {
            ("Midnight", "Нощ",     "Night",   "#5AA2FF", "#1B1F2A", false),
            ("Aurora",   "Аврора",  "Aurora",  "#B08CFF", "#1F1A2D", false),
            ("Emerald",  "Смарагд", "Emerald", "#3DDBA4", "#14221F", false),
            ("Ocean",    "Океан",   "Ocean",   "#38BDF8", "#12212B", false),
            ("Sunset",   "Залез",   "Sunset",  "#FF8A5B", "#261A1D", false),
            ("Crimson",  "Рубин",   "Ruby",    "#F45B7A", "#25171F", false),
            ("Light",    "Светла",  "Light",   "#2563EB", "#F3F5F9", true),
            ("Pearl",    "Перла",   "Pearl",   "#D97706", "#F7F3EC", true),
        };

        public static string NameOf((string Key, string Bg, string En, string Accent, string Tint, bool Light) t) => Loc.T(t.Bg, t.En);

        static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        static byte Lerp(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
        static Color Mix(Color a, Color b, double t) => Color.FromRgb(Lerp(a.R, b.R, t), Lerp(a.G, b.G, t), Lerp(a.B, b.B, t));
        static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        public static bool IsLight { get; private set; }

        public static void Apply(string key)
        {
            var t = All.FirstOrDefault(x => x.Key == key);
            if (t.Key == null) t = All[0];
            var tint = C(t.Tint);
            var ac = C(t.Accent);
            IsLight = t.Light;
            double acLum = (0.299 * ac.R + 0.587 * ac.G + 0.114 * ac.B) / 255.0;
            var r = Application.Current.Resources;
            r["Accent"] = B(ac);
            r["OnAccent"] = B(C(acLum > 0.60 ? "#0B0D12" : "#FFFFFF"));
            r["WinBg"] = B(tint);
            r["MenuBg"] = B(tint);
            r["MenuStroke"] = B(t.Light ? Mix(tint, Colors.Black, 0.20) : Mix(tint, Colors.White, 0.22));
            var sheen = new LinearGradientBrush(
                t.Light ? Color.FromArgb(0x14, 255, 255, 255) : Color.FromArgb(0x0C, 255, 255, 255),
                Color.FromArgb(0x00, 255, 255, 255),
                55);
            sheen.Freeze();
            r["MenuSheen"] = sheen;
            r["Surface"] = B(t.Light ? Mix(tint, Colors.Black, 0.06) : Mix(tint, Colors.White, 0.07));
            r["Hover"] = B(t.Light ? Mix(tint, Colors.Black, 0.12) : Mix(tint, Colors.White, 0.14));
            r["Stroke"] = B(t.Light ? Mix(tint, Colors.Black, 0.18) : Mix(tint, Colors.White, 0.21));
            r["InputBg"] = B(t.Light ? Mix(tint, Colors.White, 0.80) : Mix(tint, Colors.Black, 0.30));
            r["Fg"] = B(C(t.Light ? "#141824" : "#F3F4F8"));
            r["FgMuted"] = B(C(t.Light ? "#5B6375" : "#A6ABBB"));
            UI.EnsureMenuTheme();
        }
    }

    public static class UI
    {
        static bool menuThemeInstalled;

        static readonly Dictionary<string, string> IconPaths = new Dictionary<string, string>
        {
            ["plus"] = "M12 5V19 M5 12H19",
            ["folder-plus"] = "M12 11V17 M9 14H15 M2 6C2 4.9 2.9 4 4 4H9L11 6.5H20C21.1 6.5 22 7.4 22 8.5V18.5C22 19.6 21.1 20.5 20 20.5H4C2.9 20.5 2 19.6 2 18.5Z",
            ["file-plus"] = "M14 2H6C4.9 2 4 2.9 4 4V20C4 21.1 4.9 22 6 22H18C19.1 22 20 21.1 20 20V8Z M14 2V8H20 M12 11V17 M9 14H15",
            ["gamepad"] = "M6 12H10 M8 10V14 M15 13H15.01 M18 11H18.01 M17.32 5H6.68C4.4 5 2.5 6.8 2.2 9.1L1.3 15.8C1 17.9 2.6 19.7 4.7 19.7C5.8 19.7 6.8 19.1 7.4 18.2L9 15.5H15L16.6 18.2C17.2 19.1 18.2 19.7 19.3 19.7C21.4 19.7 23 17.9 22.7 15.8L21.8 9.1C21.5 6.8 19.6 5 17.32 5Z",
            ["edit"] = "M12 20H21 M16.5 3.5C17.3 2.7 18.7 2.7 19.5 3.5C20.3 4.3 20.3 5.7 19.5 6.5L7 19L3 20L4 16Z",
            ["image"] = "M5 3H19C20.1 3 21 3.9 21 5V19C21 20.1 20.1 21 19 21H5C3.9 21 3 20.1 3 19V5C3 3.9 3.9 3 5 3Z M8.5 10C9.3 10 10 9.3 10 8.5C10 7.7 9.3 7 8.5 7C7.7 7 7 7.7 7 8.5C7 9.3 7.7 10 8.5 10Z M21 15L16 10L5 21",
            ["sparkles"] = "M12 3L13.8 8.2L19 10L13.8 11.8L12 17L10.2 11.8L5 10L10.2 8.2Z M19 16L19.8 18.2L22 19L19.8 19.8L19 22L18.2 19.8L16 19L18.2 18.2Z",
            ["remove"] = "M9 14L4 9L9 4 M4 9H14.5C17.5 9 20 11.5 20 14.5C20 17.5 17.5 20 14.5 20H11",
            ["trash"] = "M3 6H21 M19 6V20C19 21.1 18.1 22 17 22H7C5.9 22 5 21.1 5 20V6 M8 6V4C8 2.9 8.9 2 10 2H14C15.1 2 16 2.9 16 4V6 M10 11V17 M14 11V17",
            ["monitor"] = "M3 4H21C22.1 4 23 4.9 23 6V16C23 17.1 22.1 18 21 18H3C1.9 18 1 17.1 1 16V6C1 4.9 1.9 4 3 4Z M8 22H16 M12 18V22",
            ["sliders"] = "M4 21V14 M4 10V3 M12 21V12 M12 8V3 M20 21V16 M20 12V3 M1 14H7 M9 8H15 M17 16H23",
            ["globe"] = "M12 22C17.5 22 22 17.5 22 12C22 6.5 17.5 2 12 2C6.5 2 2 6.5 2 12C2 17.5 6.5 22 12 22Z M2 12H22 M12 2C14.5 4.7 15.9 8.3 16 12C15.9 15.7 14.5 19.3 12 22C9.5 19.3 8.1 15.7 8 12C8.1 8.3 9.5 4.7 12 2Z",
            ["user"] = "M20 21V19C20 16.8 18.2 15 16 15H8C5.8 15 4 16.8 4 19V21 M12 11C14.2 11 16 9.2 16 7C16 4.8 14.2 3 12 3C9.8 3 8 4.8 8 7C8 9.2 9.8 11 12 11Z",
            ["separator"] = "M12 4V20 M4 8H8 M4 16H8 M16 8H20 M16 16H20",
            ["separator-off"] = "M4 4L20 20 M12 4V8 M12 16V20 M4 12H8 M16 12H20",
            ["orientation"] = "M4 4H10V10H4Z M14 4H20V10H14Z M4 14H20V20H4Z",
            ["vertical"] = "M5 3H11V21H5Z M14 6H19 M14 12H19 M14 18H19",
            ["horizontal"] = "M3 13H21V19H3Z M6 6V10 M12 6V10 M18 6V10",
            ["align"] = "M5 4H19C20.1 4 21 4.9 21 6V18C21 19.1 20.1 20 19 20H5C3.9 20 3 19.1 3 18V6C3 4.9 3.9 4 5 4Z M8 10H16 M8 14H16",
            ["align-ch"] = "M5 4H19C20.1 4 21 4.9 21 6V18C21 19.1 20.1 20 19 20H5C3.9 20 3 19.1 3 18V6C3 4.9 3.9 4 5 4Z M8 12H16",
            ["align-cv"] = "M5 4H19C20.1 4 21 4.9 21 6V18C21 19.1 20.1 20 19 20H5C3.9 20 3 19.1 3 18V6C3 4.9 3.9 4 5 4Z M12 8V16",
            ["align-top"] = "M5 4H19C20.1 4 21 4.9 21 6V18C21 19.1 20.1 20 19 20H5C3.9 20 3 19.1 3 18V6C3 4.9 3.9 4 5 4Z M8 8H16",
            ["align-bottom"] = "M5 4H19C20.1 4 21 4.9 21 6V18C21 19.1 20.1 20 19 20H5C3.9 20 3 19.1 3 18V6C3 4.9 3.9 4 5 4Z M8 16H16",
            ["align-left"] = "M5 4H19C20.1 4 21 4.9 21 6V18C21 19.1 20.1 20 19 20H5C3.9 20 3 19.1 3 18V6C3 4.9 3.9 4 5 4Z M7 8V16",
            ["align-right"] = "M5 4H19C20.1 4 21 4.9 21 6V18C21 19.1 20.1 20 19 20H5C3.9 20 3 19.1 3 18V6C3 4.9 3.9 4 5 4Z M17 8V16",
            ["align-screen"] = "M5 4H19C20.1 4 21 4.9 21 6V18C21 19.1 20.1 20 19 20H5C3.9 20 3 19.1 3 18V6C3 4.9 3.9 4 5 4Z M8.5 12H15.5 M12 8.5V15.5",
            ["settings"] = "M12 3.5L19.4 7.75V16.25L12 20.5L4.6 16.25V7.75Z M12 15C13.7 15 15 13.7 15 12C15 10.3 13.7 9 12 9C10.3 9 9 10.3 9 12C9 13.7 10.3 15 12 15Z",
            ["lock"] = "M5 11H19C20.1 11 21 11.9 21 13V20C21 21.1 20.1 22 19 22H5C3.9 22 3 21.1 3 20V13C3 11.9 3.9 11 5 11Z M7 11V7C7 4.2 9.2 2 12 2C14.8 2 17 4.2 17 7V11",
            ["unlock"] = "M5 11H19C20.1 11 21 11.9 21 13V20C21 21.1 20.1 22 19 22H5C3.9 22 3 21.1 3 20V13C3 11.9 3.9 11 5 11Z M7 11V7C7 4.2 9.2 2 12 2C14.2 2 16 3.4 16.7 5.3",
            ["dock"] = "M4 4H10V10H4Z M14 4H20V10H14Z M4 14H10V20H4Z M14 14H20V20H14Z",
            ["pin"] = "M12 21C12 21 18 15.4 18 10C18 6.7 15.3 4 12 4C8.7 4 6 6.7 6 10C6 15.4 12 21 12 21Z M12 12.5C13.4 12.5 14.5 11.4 14.5 10C14.5 8.6 13.4 7.5 12 7.5C10.6 7.5 9.5 8.6 9.5 10C9.5 11.4 10.6 12.5 12 12.5Z",
            ["palette"] = "M12 22C6.5 22 2 17.5 2 12C2 6.5 6.5 2 12 2C17.5 2 22 6 22 10.5C22 12.8 20.2 14.5 18 14.5H16.2C14.9 14.5 14 15.5 14 16.7C14 17.3 14.2 17.9 14.6 18.4C15.1 19.1 15.1 20.2 14.4 20.9C13.7 21.6 12.9 22 12 22Z M7.5 12C8.3 12 9 11.3 9 10.5C9 9.7 8.3 9 7.5 9C6.7 9 6 9.7 6 10.5C6 11.3 6.7 12 7.5 12Z M10.5 7.5C11.3 7.5 12 6.8 12 6C12 5.2 11.3 4.5 10.5 4.5C9.7 4.5 9 5.2 9 6C9 6.8 9.7 7.5 10.5 7.5Z M15.5 8.5C16.3 8.5 17 7.8 17 7C17 6.2 16.3 5.5 15.5 5.5C14.7 5.5 14 6.2 14 7C14 7.8 14.7 8.5 15.5 8.5Z",
            ["power"] = "M18.4 6.6C20 8.2 21 10.5 21 13C21 18 17 22 12 22C7 22 3 18 3 13C3 10.5 4 8.2 5.6 6.6 M12 2V12",
            ["exit"] = "M9 21H5C3.9 21 3 20.1 3 19V5C3 3.9 3.9 3 5 3H9 M16 17L21 12L16 7 M21 12H9",
            ["cloud"] = "M17.5 19H7C4.8 19 3 17.2 3 15C3 13 4.5 11.3 6.5 11C7.1 7.6 10 5 13.5 5C17.4 5 20.5 8.1 20.5 12C21.9 12.4 23 13.7 23 15.2C23 17.3 21.3 19 19.2 19Z",
            ["off"] = "M12 21C17 21 21 17 21 12C21 7 17 3 12 3C7 3 3 7 3 12C3 17 7 21 12 21Z M5.6 5.6L18.4 18.4",
            ["tag"] = "M20.6 13.4L13.4 20.6C12.6 21.4 11.4 21.4 10.6 20.6L3 13V4C3 3.4 3.4 3 4 3H13L20.6 10.6C21.4 11.4 21.4 12.6 20.6 13.4Z M7.5 8.5C8.1 8.5 8.5 8.1 8.5 7.5C8.5 6.9 8.1 6.5 7.5 6.5C6.9 6.5 6.5 6.9 6.5 7.5C6.5 8.1 6.9 8.5 7.5 8.5Z",
            ["frame"] = "M4 6H20C21.1 6 22 6.9 22 8V16C22 17.1 21.1 18 20 18H4C2.9 18 2 17.1 2 16V8C2 6.9 2.9 6 4 6Z M7 12H17",
            ["grid"] = "M3 3H10V10H3Z M14 3H21V10H14Z M3 14H10V21H3Z M14 14H21V21H14Z",
            ["size"] = "M15 3H21V9 M9 21H3V15 M21 3L14 10 M3 21L10 14",
            ["check"] = "M4 12.5L9.5 18L20 6.5",
            ["fx-bounce"] = "M4 17C6 9 9 9 11 17C13 11 16 11 18 17 M20 17H21",
            ["fx-glow"] = "M12 16C14.2 16 16 14.2 16 12C16 9.8 14.2 8 12 8C9.8 8 8 9.8 8 12C8 14.2 9.8 16 12 16Z M12 2V4 M12 20V22 M4.9 4.9L6.3 6.3 M17.7 17.7L19.1 19.1 M2 12H4 M20 12H22 M4.9 19.1L6.3 17.3 M17.7 6.3L19.1 4.9",
            ["fx-ripple"] = "M12 15C13.7 15 15 13.7 15 12C15 10.3 13.7 9 12 9C10.3 9 9 10.3 9 12C9 13.7 10.3 15 12 15Z M12 20C16.4 20 20 16.4 20 12C20 7.6 16.4 4 12 4C7.6 4 4 7.6 4 12C4 16.4 7.6 20 12 20Z",
            ["fx-press"] = "M12 4V14 M8 10L12 14L16 10 M5 19H19",
            ["fx-neon"] = "M13 2L4 14H12L11 22L20 10H12Z",
            ["fx-echo"] = "M12 2L2 7L12 12L22 7Z M2 12L12 17L22 12 M2 17L12 22L22 17",
            ["fx-pulse"] = "M3 12H7L9.5 5L14.5 19L17 12H21",
            ["fx-flip"] = "M21 12C21 16.4 17 20 12 20C7.8 20 4.3 17.4 3.3 13.8 M3 12C3 7.6 7 4 12 4C16.2 4 19.7 6.6 20.7 10.2 M17 10.5H21V6.5 M7 13.5H3V17.5",
        };
        static readonly Dictionary<string, Geometry> geoCache = new Dictionary<string, Geometry>();

        static Geometry GetGeo(string data)
        {
            if (!geoCache.TryGetValue(data, out var g))
            {
                g = Geometry.Parse(data);
                if (g.CanFreeze) g.Freeze();
                geoCache[data] = g;
            }
            return g;
        }

        public static FrameworkElement Icon(string key, double size = 15, string colorResource = null)
        {
            if (string.IsNullOrEmpty(key) || !IconPaths.TryGetValue(key, out var data)) return null;
            var p = new System.Windows.Shapes.Path
            {
                Data = GetGeo(data),
                Width = 24,
                Height = 24,
                StrokeThickness = 1.85,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent,
                ClipToBounds = false,
                SnapsToDevicePixels = false
            };
            if (colorResource != null)
                p.SetResourceReference(Shape.StrokeProperty, colorResource);
            else
                p.SetBinding(Shape.StrokeProperty, new Binding
                {
                    Path = new PropertyPath(TextElement.ForegroundProperty),
                    RelativeSource = new RelativeSource(RelativeSourceMode.Self)
                });

            return new Viewbox
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Child = p,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsHitTestVisible = false
            };
        }

        public static FrameworkElement Swatch(string hex, double size = 11)
        {
            Color c;
            try { c = (Color)ColorConverter.ConvertFromString(hex); }
            catch { c = Colors.DodgerBlue; }
            var fill = new SolidColorBrush(c);
            fill.Freeze();
            var stroke = new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255));
            stroke.Freeze();
            return new Ellipse
            {
                Width = size,
                Height = size,
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = 1,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsHitTestVisible = false
            };
        }

        const string MenuThemeXaml = @"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
<Style x:Key='ArcMenuSep' TargetType='{x:Type Separator}'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'>
        <Setter.Value>
            <ControlTemplate TargetType='{x:Type Separator}'>
                <Border Height='1' Margin='10,5,10,5' Background='{DynamicResource Stroke}' Opacity='0.55' SnapsToDevicePixels='True'/>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>
<Style x:Key='ArcContextMenu' TargetType='{x:Type ContextMenu}'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='HasDropShadow' Value='False'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Padding' Value='0'/>
    <Setter Property='Foreground' Value='{DynamicResource Fg}'/>
    <Setter Property='FontFamily' Value='Segoe UI Variable Text, Segoe UI'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
        <Setter.Value>
            <ControlTemplate TargetType='{x:Type ContextMenu}'>
                <Border x:Name='MenuBorder' Margin='0' CornerRadius='10' BorderThickness='1' Background='{DynamicResource MenuBg}' BorderBrush='{DynamicResource MenuStroke}'>
                    <Grid>
                        <Border CornerRadius='9' Background='{DynamicResource MenuSheen}' IsHitTestVisible='False'/>
                        <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' CanContentScroll='True' Margin='6'>
                            <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle'/>
                        </ScrollViewer>
                    </Grid>
                </Border>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>
<Style x:Key='ArcMenuItem' TargetType='{x:Type MenuItem}'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Fg}'/>
    <Setter Property='FontFamily' Value='Segoe UI Variable Text, Segoe UI'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
        <Setter.Value>
            <ControlTemplate TargetType='{x:Type MenuItem}'>
                <Grid>
                    <Border x:Name='Pill' CornerRadius='8' Background='Transparent' Padding='10,7,10,7' Margin='0,1,0,1'>
                        <Grid>
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width='22'/>
                                <ColumnDefinition Width='*'/>
                                <ColumnDefinition Width='Auto'/>
                            </Grid.ColumnDefinitions>
                            <ContentPresenter Grid.Column='0' ContentSource='Icon' Width='16' Height='16'
                                              TextElement.Foreground='{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}'
                                              HorizontalAlignment='Center' VerticalAlignment='Center'/>
                            <Path x:Name='LeftCheck' Grid.Column='0' Data='M4 12.5L9.5 18L20 6.5' Width='12' Height='12' Stretch='Uniform'
                                  Stroke='{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}'
                                  StrokeThickness='2.2' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'
                                  HorizontalAlignment='Center' VerticalAlignment='Center' Visibility='Collapsed'/>
                            <ContentPresenter Grid.Column='1' ContentSource='Header' RecognizesAccessKey='True' VerticalAlignment='Center' Margin='8,0,14,0'/>
                            <Path x:Name='RightCheck' Grid.Column='2' Data='M4 12.5L9.5 18L20 6.5' Width='12' Height='12' Stretch='Uniform'
                                  Stroke='{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}'
                                  StrokeThickness='2.2' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'
                                  HorizontalAlignment='Right' VerticalAlignment='Center' Margin='4,0,2,0' Visibility='Collapsed'/>
                            <Path x:Name='Arrow' Grid.Column='2' Data='M9 6L15 12L9 18' Width='11' Height='11' Stretch='Uniform'
                                  Stroke='{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}'
                                  StrokeThickness='2.0' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'
                                  HorizontalAlignment='Right' VerticalAlignment='Center' Margin='6,0,2,0' Visibility='Collapsed'/>
                        </Grid>
                    </Border>
                    <Popup x:Name='PART_Popup' AllowsTransparency='True' Focusable='False' Placement='Custom' HorizontalOffset='0' VerticalOffset='0'
                           IsOpen='{TemplateBinding IsSubmenuOpen}' PopupAnimation='None'>
                        <Border x:Name='SubBorder' Margin='0' CornerRadius='10' BorderThickness='1' Background='{DynamicResource MenuBg}' BorderBrush='{DynamicResource MenuStroke}'>
                            <Grid>
                                <Border CornerRadius='9' Background='{DynamicResource MenuSheen}' IsHitTestVisible='False'/>
                                <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' CanContentScroll='True' Margin='6'>
                                    <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle'/>
                                </ScrollViewer>
                            </Grid>
                        </Border>
                    </Popup>
                </Grid>
                <ControlTemplate.Triggers>
                    <Trigger Property='HasItems' Value='True'>
                        <Setter TargetName='Arrow' Property='Visibility' Value='Visible'/>
                    </Trigger>
                    <MultiTrigger>
                        <MultiTrigger.Conditions>
                            <Condition Property='IsChecked' Value='True'/>
                            <Condition Property='HasItems' Value='False'/>
                        </MultiTrigger.Conditions>
                        <Setter TargetName='RightCheck' Property='Visibility' Value='Visible'/>
                    </MultiTrigger>
                    <MultiTrigger>
                        <MultiTrigger.Conditions>
                            <Condition Property='IsChecked' Value='True'/>
                            <Condition Property='Icon' Value='{x:Null}'/>
                        </MultiTrigger.Conditions>
                        <Setter TargetName='RightCheck' Property='Visibility' Value='Collapsed'/>
                        <Setter TargetName='LeftCheck' Property='Visibility' Value='Visible'/>
                    </MultiTrigger>
                    <Trigger Property='IsSubmenuOpen' Value='True'>
                        <Setter TargetName='Pill' Property='Background' Value='{DynamicResource Hover}'/>
                    </Trigger>
                    <Trigger Property='IsHighlighted' Value='True'>
                        <Setter TargetName='Pill' Property='Background' Value='{DynamicResource Accent}'/>
                        <Setter Property='Foreground' Value='{DynamicResource OnAccent}'/>
                    </Trigger>
                    <Trigger Property='IsEnabled' Value='False'>
                        <Setter TargetName='Pill' Property='Opacity' Value='0.45'/>
                    </Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>
</ResourceDictionary>";

        static Style ctxMenuStyle, menuItemStyle;
        static readonly DependencyProperty PopupWiredProp = DependencyProperty.RegisterAttached("PopupWired", typeof(bool), typeof(UI));

        public static void EnsureMenuTheme()
        {
            if (menuThemeInstalled || Application.Current == null) return;
            menuThemeInstalled = true;
            try
            {
                var rd = (ResourceDictionary)XamlReader.Parse(MenuThemeXaml);
                ctxMenuStyle = (Style)rd["ArcContextMenu"];
                menuItemStyle = (Style)rd["ArcMenuItem"];
                var r = Application.Current.Resources;
                r[typeof(ContextMenu)] = ctxMenuStyle;
                r[typeof(MenuItem)] = menuItemStyle;
                r[MenuItem.SeparatorStyleKey] = rd["ArcMenuSep"];
                EventManager.RegisterClassHandler(typeof(MenuItem), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler((s, e) => { if (s is MenuItem mi && mi.HasItems) ConfigureSubmenuPopup(mi); }));
            }
            catch { menuThemeInstalled = false; }
        }

        public static Style Style(string key) => (Style)Application.Current.FindResource(key);

        public static MenuItem Mi(string header, Action a, bool chk = false, string iconKey = null, FrameworkElement customIcon = null)
        {
            EnsureMenuTheme();
            var m = new MenuItem { Header = header, IsChecked = chk };
            if (menuItemStyle != null) m.Style = menuItemStyle;
            if (customIcon != null) m.Icon = customIcon;
            else if (!string.IsNullOrEmpty(iconKey)) m.Icon = Icon(iconKey, 15);
            if (a != null) m.Click += (s, e) => a();
            return m;
        }

        public static MenuItem Sub(string header, string iconKey = null, FrameworkElement customIcon = null)
        {
            EnsureMenuTheme();
            var m = new MenuItem { Header = header };
            if (menuItemStyle != null) m.Style = menuItemStyle;
            if (customIcon != null) m.Icon = customIcon;
            else if (!string.IsNullOrEmpty(iconKey)) m.Icon = Icon(iconKey, 15);
            ConfigureSubmenuPopup(m);
            m.Loaded += (s, e) => ConfigureSubmenuPopup(m);
            return m;
        }

        static void BringPopupOnTop(Visual v)
        {
            if (v != null && PresentationSource.FromVisual(v) is HwndSource hs)
                SetWindowPos(hs.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013);
        }

        static void ConfigureSubmenuPopup(MenuItem mi)
        {
            if (mi == null) return;
            mi.ApplyTemplate();
            if (mi.Template?.FindName("PART_Popup", mi) is Popup p)
            {
                if (p.Placement != PlacementMode.Custom || p.CustomPopupPlacementCallback == null)
                {
                    p.Placement = PlacementMode.Custom;
                    p.HorizontalOffset = 0;
                    p.VerticalOffset = 0;
                    p.CustomPopupPlacementCallback = (popupSize, targetSize, offset) =>
                    {
                        double dpi = 1.0;
                        if (PresentationSource.FromVisual(mi)?.CompositionTarget is CompositionTarget ct)
                            dpi = ct.TransformToDevice.M11;
                        double y = -7.0 * dpi;
                        return new[]
                        {
                            new CustomPopupPlacement(new Point(targetSize.Width + 13.0 * dpi, y), PopupPrimaryAxis.Vertical),
                            new CustomPopupPlacement(new Point(-popupSize.Width - 13.0 * dpi, y), PopupPrimaryAxis.Vertical)
                        };
                    };
                }
                if (!(bool)p.GetValue(PopupWiredProp))
                {
                    p.SetValue(PopupWiredProp, true);
                    p.Opened += (s, e) =>
                    {
                        BringPopupOnTop(p.Child);
                        p.Dispatcher.BeginInvoke(new Action(() => BringPopupOnTop(p.Child)), DispatcherPriority.Loaded);
                    };
                }
            }
        }

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);

        public static void KeepOnTop(ContextMenu m)
        {
            EnsureMenuTheme();
            if (ctxMenuStyle != null) m.Style = ctxMenuStyle;
            void WireAll(ItemsControl ic)
            {
                foreach (var o in ic.Items)
                    if (o is MenuItem mi && mi.HasItems)
                    {
                        ConfigureSubmenuPopup(mi);
                        WireAll(mi);
                    }
            }
            WireAll(m);
            m.Opened += (s, e) =>
            {
                WireAll(m);
                BringPopupOnTop(m);
                m.Dispatcher.BeginInvoke(new Action(() =>
                {
                    WireAll(m);
                    BringPopupOnTop(m);
                }), DispatcherPriority.Loaded);
            };
            m.Closed += (s, e) => Memory.Touch();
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

        public static FrameworkElement Section(string iconKey, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var ic = Icon(iconKey, 13, "FgMuted");
            if (ic != null)
            {
                ic.Margin = new Thickness(0, 0, 6, 0);
                sp.Children.Add(ic);
            }
            sp.Children.Add(T(text, 12, true));
            return sp;
        }

        public static FrameworkElement BtnContent(string iconKey, string text, double iconSize = 14, double fontSize = 13)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var ic = Icon(iconKey, iconSize);
            if (ic != null)
            {
                ic.Margin = new Thickness(0, 0, 6, 0);
                sp.Children.Add(ic);
            }
            sp.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center
            });
            return sp;
        }

        public static FrameworkElement BtnSwatchContent(string hex, string text, double fontSize = 12)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var sw = Swatch(hex, 9);
            sw.Margin = new Thickness(0, 0, 5, 0);
            sp.Children.Add(sw);
            sp.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center
            });
            return sp;
        }

        public static void Chrome(Window w, string title, UIElement body, string iconKey = null)
        {
            w.WindowStyle = WindowStyle.None;
            w.AllowsTransparency = true;
            w.Background = Brushes.Transparent;
            w.ResizeMode = ResizeMode.NoResize;
            try { w.Icon = BitmapFrame.Create(new Uri("pack://application:,,,/ArcDock.ico")); } catch { }

            var close = new Button { Content = "✕", Padding = new Thickness(9, 3, 9, 3), Background = Brushes.Transparent, BorderBrush = Brushes.Transparent };
            close.Click += (s, e) => w.Close();

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var headIcon = Icon(iconKey, 16, "Accent");
            if (headIcon != null)
            {
                headIcon.Margin = new Thickness(0, 0, 8, 0);
                titleRow.Children.Add(headIcon);
            }
            titleRow.Children.Add(T(title, 15, false, true));

            var head = new DockPanel { Margin = new Thickness(20, 14, 12, 0), LastChildFill = true, Background = Brushes.Transparent };
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            head.Children.Add(titleRow);
            head.MouseLeftButtonDown += (s, e) => { try { w.DragMove(); } catch { } };

            var stack = new StackPanel();
            stack.Children.Add(head);
            stack.Children.Add(body);

            var sheen = new Border
            {
                CornerRadius = new CornerRadius(9),
                IsHitTestVisible = false
            };
            sheen.SetResourceReference(Border.BackgroundProperty, "MenuSheen");

            var inner = new Grid();
            inner.Children.Add(sheen);
            inner.Children.Add(stack);

            var outer = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0),
                Child = inner,
                UseLayoutRounding = true
            };
            TextOptions.SetTextFormattingMode(outer, TextFormattingMode.Display);
            outer.SetResourceReference(Border.BackgroundProperty, "MenuBg");
            outer.SetResourceReference(Border.BorderBrushProperty, "MenuStroke");
            w.Content = outer;
        }

        public static Slider MakeSlider(double min, double max, double val, double tick, Action<double> on)
        {
            var s = new Slider { Minimum = min, Maximum = max, Value = val, TickFrequency = tick, IsSnapToTickEnabled = true, Margin = new Thickness(0, 4, 0, 12) };
            s.ValueChanged += (a, b) => on(s.Value);
            return s;
        }

        public static Grid LabelRow(string label, out TextBlock value, string iconKey = null)
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            g.Children.Add(iconKey != null ? Section(iconKey, label) : T(label, 12, true));
            value = T("", 12, false, true);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            g.Children.Add(value);
            return g;
        }

        public static FrameworkElement Segmented(string[] titles, string[] values, Func<string> get, Action<string> set,
            int columns = 0, string[] icons = null, string[] swatches = null)
        {
            var grid = columns > 0
                ? new UniformGrid { Columns = columns, Margin = new Thickness(0, 4, -6, 8) }
                : new UniformGrid { Rows = 1, Margin = new Thickness(0, 4, -6, 14) };
            var btns = new List<Button>();
            void Paint() { for (int i = 0; i < btns.Count; i++) btns[i].Tag = values[i] == get() ? "on" : null; }
            for (int i = 0; i < titles.Length; i++)
            {
                var v = values[i];
                object content;
                if (swatches != null && i < swatches.Length && swatches[i] != null)
                    content = BtnSwatchContent(swatches[i], titles[i], columns > 0 ? 12 : 13);
                else if (icons != null && i < icons.Length && icons[i] != null)
                    content = BtnContent(icons[i], titles[i], 13, columns > 0 ? 12 : 13);
                else
                    content = titles[i];

                var b = new Button { Content = content, Style = Style("SegButton") };
                if (columns > 0)
                {
                    b.Margin = new Thickness(0, 0, 6, 6);
                    b.Padding = new Thickness(4, 6, 4, 6);
                    b.HorizontalContentAlignment = HorizontalAlignment.Center;
                }
                b.Click += (s, e) => { set(v); Paint(); };
                btns.Add(b);
                grid.Children.Add(b);
            }
            Paint();
            return grid;
        }

        public static FrameworkElement Dropdown(string[] titles, string[] values, Func<string> get, Action<string> set,
            string actionPrompt = null, string[] itemIcons = null)
        {
            bool actionMode = actionPrompt != null;
            int FindIdx()
            {
                if (actionMode || get == null) return 0;
                string cur = get();
                int idx = Array.IndexOf(values, cur);
                return idx >= 0 ? idx : 0;
            }

            int initIdx = FindIdx();
            var label = T(actionMode ? actionPrompt : titles[initIdx], 13);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;

            var arrow = T("▾", 12, true);
            arrow.VerticalAlignment = VerticalAlignment.Center;
            arrow.Margin = new Thickness(10, 0, 0, 0);

            var row = new DockPanel { LastChildFill = true, HorizontalAlignment = HorizontalAlignment.Stretch };
            DockPanel.SetDock(arrow, Dock.Right);
            row.Children.Add(arrow);
            row.Children.Add(label);

            var btn = new Button
            {
                Content = row,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(0, 4, 0, 14)
            };
            btn.SizeChanged += (s, e) =>
            {
                if (btn.ActualWidth > 32)
                    row.Width = Math.Max(120, btn.ActualWidth - btn.Padding.Left - btn.Padding.Right - 4);
            };
            btn.Click += (s, e) =>
            {
                string cur = (!actionMode && get != null) ? get() : null;
                var menu = new ContextMenu
                {
                    MinWidth = btn.ActualWidth,
                    HorizontalOffset = 0,
                    VerticalOffset = 4
                };
                for (int i = 0; i < titles.Length; i++)
                {
                    int idx = i;
                    var v = values[idx];
                    string ik = itemIcons != null && idx < itemIcons.Length ? itemIcons[idx] : null;
                    menu.Items.Add(Mi(titles[idx], () =>
                    {
                        if (!actionMode) label.Text = titles[idx];
                        set(v);
                    }, !actionMode && v == cur, ik));
                }
                KeepOnTop(menu);
                menu.PlacementTarget = btn;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
            };
            return btn;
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
            UI.Chrome(this, title, body, "edit");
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
            Width = 800;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 110),
                Content = body
            };
            UI.Chrome(this, Loc.T("Настройки на дока", "Dock settings"), scroll, "settings");
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); app.Save(); };
            Closed += (s, e) => { if (saveTimer.IsEnabled) { saveTimer.Stop(); app.Save(); } Memory.Touch(); };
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

            var cols = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new StackPanel();
            var right = new StackPanel();
            Grid.SetColumn(left, 0);
            Grid.SetColumn(right, 2);
            cols.Children.Add(left);
            cols.Children.Add(right);

            left.Children.Add(UI.Section("edit", Loc.T("Име", "Name")));
            var name = new TextBox { Text = cfg.Name, Margin = new Thickness(0, 4, 0, 14) };
            name.TextChanged += (s, e) => { cfg.Name = name.Text; dock.Title = cfg.Name; app.Save(); };
            left.Children.Add(name);

            left.Children.Add(UI.Section("orientation", Loc.T("Ориентация", "Orientation")));
            left.Children.Add(UI.Segmented(
                new[] { Loc.T("Вертикален", "Vertical"), Loc.T("Хоризонтален", "Horizontal") },
                new[] { "Vertical", "Horizontal" },
                () => cfg.Layout == "Horizontal" ? "Horizontal" : "Vertical",
                v => { cfg.Layout = v; Apply(); Build(); }));

            left.Children.Add(UI.LabelRow(posters ? Loc.T("Ширина на постера", "Poster width") : Loc.T("Размер на иконите", "Icon size"), out var sizeVal, "size"));
            double cur = posters ? cfg.PosterWidth : cfg.IconSize;
            sizeVal.Text = $"{cur:0} px";
            left.Children.Add(UI.MakeSlider(posters ? 80 : 32, posters ? 360 : 256, cur, 2, v =>
            {
                if (posters) cfg.PosterWidth = (int)v; else cfg.IconSize = (int)v;
                sizeVal.Text = $"{v:0} px";
                ApplyLive();
            }));

            var launchDropdown = UI.Dropdown(
                new[] {
                    Loc.T("Подскачане", "Bounce"),
                    Loc.T("Ореол", "Glow"),
                    Loc.T("Вълна", "Ripple"),
                    Loc.T("Потъване", "Press"),
                    Loc.T("Неонов кант", "Neon edge"),
                    Loc.T("Фантомно ехо", "Phantom echo"),
                    Loc.T("Пулс", "Double pulse"),
                    Loc.T("Карта 360°", "Card 360°"),
                    Loc.T("Комбо", "Combo"),
                    Loc.T("Без ефект", "Off")
                },
                new[] { "Bounce", "Glow", "Ripple", "Press", "Neon", "Echo", "Pulse", "Flip", "Combo", "None" },
                () => { var m = cfg.LaunchEffect ?? (posters ? "Neon" : "Press"); return (m == "Shimmer" || m == "Tilt") ? (posters ? "Neon" : "Press") : m; },
                v => { cfg.LaunchEffect = v; app.Save(); dock.PreviewLaunchEffect(); },
                null,
                new[] { "fx-bounce", "fx-glow", "fx-ripple", "fx-press", "fx-neon", "fx-echo", "fx-pulse", "fx-flip", "sparkles", "off" });

            if (posters)
            {
                left.Children.Add(UI.LabelRow(cfg.Layout == "Horizontal" ? Loc.T("Редове", "Rows") : Loc.T("Колони", "Columns"), out var linesVal, "grid"));
                linesVal.Text = cfg.Columns.ToString();
                left.Children.Add(UI.MakeSlider(1, 3, Math.Clamp(cfg.Columns, 1, 3), 1, v =>
                {
                    cfg.Columns = (int)v; linesVal.Text = ((int)v).ToString(); ApplyLive();
                }));
                left.Children.Add(UI.Section("sparkles", Loc.T("Ефект при стартиране", "Launch effect")));
                left.Children.Add(launchDropdown);
            }
            else
            {
                var addAll = new Button { Content = Loc.T("Добави разделител между всички икони", "Add a separator between all icons"), Margin = new Thickness(0, 0, 0, 8) };
                addAll.Click += (s, e) => SeparateAll(true);
                var clearAll = new Button { Content = Loc.T("Махни всички разделители", "Remove all separators"), Margin = new Thickness(0, 0, 0, 12) };
                clearAll.Click += (s, e) => SeparateAll(false);
                left.Children.Add(addAll);
                left.Children.Add(clearAll);

                left.Children.Add(UI.LabelRow(Loc.T("Ширина на разделителя", "Separator width"), out var sepVal, "sliders"));
                sepVal.Text = $"{cfg.SeparatorSize} px";
                left.Children.Add(UI.MakeSlider(4, 200, Math.Clamp(cfg.SeparatorSize, 4, 200), 2, v =>
                {
                    cfg.SeparatorSize = (int)v; sepVal.Text = $"{(int)v} px"; ApplyLive();
                }));

                left.Children.Add(UI.Section("tag", Loc.T("Надписи при посочване", "Labels on hover")));
                left.Children.Add(UI.Segmented(
                    new[] { Loc.T("Включени", "On"), Loc.T("Изключени", "Off") },
                    new[] { "1", "0" },
                    () => cfg.ShowLabels ? "1" : "0",
                    v => { cfg.ShowLabels = v == "1"; Apply(); Build(); }));

                if (cfg.ShowLabels)
                {
                    right.Children.Add(UI.Section("pin", Loc.T("Позиция на надписа", "Label position")));
                    if (cfg.Layout == "Horizontal")
                        right.Children.Add(UI.Segmented(
                            new[] { Loc.T("Отгоре", "Top"), Loc.T("Отдолу", "Bottom") },
                            new[] { "T", "B" },
                            () => cfg.LabelTop ? "T" : "B",
                            v => { cfg.LabelTop = v == "T"; Apply(); }));
                    else
                        right.Children.Add(UI.Segmented(
                            new[] { Loc.T("Отляво", "Left"), Loc.T("Отдясно", "Right") },
                            new[] { "L", "R" },
                            () => cfg.LabelRight ? "R" : "L",
                            v => { cfg.LabelRight = v == "R"; Apply(); }));

                    right.Children.Add(UI.Section("frame", Loc.T("Рамка на надписа", "Label frame")));
                    right.Children.Add(UI.Segmented(
                        new[] { Loc.T("Без рамка", "No frame"), Loc.T("С рамка", "Framed") },
                        new[] { "0", "1" },
                        () => cfg.LabelFrame ? "1" : "0",
                        v => { cfg.LabelFrame = v == "1"; Apply(); }));
                }

                right.Children.Add(UI.Section("sparkles", Loc.T("Ефект при стартиране", "Launch effect")));
                right.Children.Add(launchDropdown);
            }

            right.Children.Add(UI.Section("lock", Loc.T("Позиция", "Position")));
            right.Children.Add(UI.Segmented(
                new[] { Loc.T("Свободен", "Free"), Loc.T("Заключен", "Locked") },
                new[] { "0", "1" },
                () => cfg.Locked ? "1" : "0",
                v => { cfg.Locked = v == "1"; Apply(); }));

            right.Children.Add(UI.Section("align", Loc.T("Подравняване", "Alignment")));
            right.Children.Add(UI.Dropdown(
                new[] {
                    Loc.T("Центрирай хоризонтално", "Center horizontally"),
                    Loc.T("Центрирай вертикално", "Center vertically"),
                    Loc.T("Горе в средата", "Top center"),
                    Loc.T("Долу в средата", "Bottom center"),
                    Loc.T("Вляво в средата", "Left center"),
                    Loc.T("Вдясно в средата", "Right center"),
                    Loc.T("Център на екрана", "Screen center")
                },
                new[] { "CenterH", "CenterV", "TopCenter", "BottomCenter", "LeftCenter", "RightCenter", "CenterScreen" },
                null,
                v => dock.Align(v),
                Loc.T("Избери позиция…", "Align dock…"),
                new[] { "align-ch", "align-cv", "align-top", "align-bottom", "align-left", "align-right", "align-screen" }));

            var screens = System.Windows.Forms.Screen.AllScreens;
            if (screens.Length > 1)
            {
                right.Children.Add(UI.Section("monitor", Loc.T("Монитор", "Monitor")));
                right.Children.Add(UI.Dropdown(
                    screens.Select((s, idx) => Loc.T($"Екран {idx + 1}", $"Display {idx + 1}") + (s.Primary ? Loc.T(" (главен)", " (primary)") : "")).ToArray(),
                    Enumerable.Range(0, screens.Length).Select(idx => idx.ToString()).ToArray(),
                    () => dock.CurrentScreenIndex().ToString(),
                    v => { if (int.TryParse(v, out int mi)) dock.Align("Monitor", mi); },
                    null,
                    Enumerable.Repeat("monitor", screens.Length).ToArray()));
            }

            right.Children.Add(UI.Section("palette", Loc.T("Цветова тема (за всички докове)", "Color theme (all docks)")));
            right.Children.Add(UI.Segmented(
                Themes.All.Select(t => Themes.NameOf(t)).ToArray(),
                Themes.All.Select(t => t.Key).ToArray(),
                () => app.Config.Theme,
                v => { app.Config.Theme = v; Themes.Apply(v); app.Save(); },
                4,
                null,
                Themes.All.Select(t => t.Accent).ToArray()));

            body.Children.Add(cols);

            var del = new Button { Content = UI.BtnContent("trash", Loc.T("Изтрий дока", "Delete dock")) };
            del.Click += (s, e) => { Close(); app.DeleteDock(cfg); };
            var done = new Button { Content = Loc.T("Готово", "Done"), Style = UI.Style("AccentButton") };
            done.Click += (s, e) => Close();
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = false };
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
