using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using UeLaunch.Core;

namespace UeLaunch.App.Services;

public static class TimeText
{
    public static string Relative(DateTime utc)
    {
        var age = DateTime.UtcNow - utc;
        if (age.TotalMinutes < 1) return "just now";
        if (age.TotalMinutes < 60) return $"{(int)age.TotalMinutes} min ago";
        var local = utc.ToLocalTime();
        var days = (DateTime.Today - local.Date).Days;
        if (days <= 0) return $"{(int)age.TotalHours} h ago";
        if (days == 1) return "yesterday";
        if (days < 7) return $"{days} days ago";
        return local.ToString(local.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture);
    }
}

public sealed record Theme(string Name, string Window, string Panel, string Raised, string Line, string Text, string Muted, string Accent, bool IsLight = false);

public static class Themes
{
    private const string FirstDefaultAccent = "#2D8CFF";

    public static IReadOnlyList<Theme> All { get; } =
    [
        new("Launchpad", "#141416", "#1B1B1F", "#29292E", "#38383F", "#F2F0EE", "#A3A1A6", "#D9302C"), // the app icon
        new("Blueprint", "#0B1B33", "#10243F", "#193455", "#284A73", "#E6F0FC", "#95B0CF", "#3FA9F5"), // drafting paper
        new("Landscape", "#121814", "#18201B", "#243029", "#35443B", "#EAF0E9", "#9DAD9F", "#7DB84A"), // moss and grass
        new("Unlit", "#000000", "#0A0A0A", "#1A1A1A", "#2E2E2E", "#F5F5F5", "#9A9A9A", "#F2A33A"), // the editor's selection outline
        new("Daylight", "#F3F2F0", "#FFFFFF", "#E6E4E1", "#CFCCC7", "#1C1B1A", "#5F5C58", "#C62828", IsLight: true),
    ];

    public static IReadOnlyList<string> Accents { get; } = ["#D9302C", "#F2A33A", "#7DB84A", "#3FA9F5", "#8B6CF0", "#E0559A"];

    public static Theme Find(string name) => All.FirstOrDefault(t => t.Name == name) ?? All[0];

    /// <summary>Settings from before these themes existed get the default theme. An accent the user picked is kept.</summary>
    public static void Upgrade(AppSettings settings)
    {
        if (All.Any(t => t.Name == settings.Theme)) return;
        settings.Theme = All[0].Name;
        if (settings.Accent == FirstDefaultAccent) settings.Accent = "";
    }

    /// <param name="accent">Empty for the theme's own accent.</param>
    public static void Apply(string themeName, string accent)
    {
        var theme = Find(themeName);
        if (!Color.TryParse(accent, out var accentColor)) accentColor = Color.Parse(theme.Accent);
        var app = Application.Current!;
        app.RequestedThemeVariant = theme.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;
        var resources = app.Resources;
        void Set(string key, Color color) => resources[key] = new SolidColorBrush(color);
        Set("WindowBrush", Color.Parse(theme.Window));
        Set("PanelBrush", Color.Parse(theme.Panel));
        Set("RaisedBrush", Color.Parse(theme.Raised));
        Set("LineBrush", Color.Parse(theme.Line));
        Set("TextBrush", Color.Parse(theme.Text));
        Set("MutedBrush", Color.Parse(theme.Muted));
        Set("WarningBrush", Color.Parse(theme.IsLight ? "#8F5F00" : "#E0B050"));
        Set("DangerBrush", Color.Parse(theme.IsLight ? "#B3261E" : "#F0776B"));
        Set("OnDangerBrush", Color.Parse(theme.IsLight ? "#FFFFFF" : "#1A0705"));
        Set("GoodBrush", Color.Parse(theme.IsLight ? "#1F7A4D" : "#5FC08F"));
        Set("TabItemHeaderForegroundUnselected", Color.Parse(theme.Muted));
        Set("TabItemHeaderForegroundUnselectedPointerOver", Color.Parse(theme.Text));
        Set("AccentBrush", accentColor);
        Set("AccentSoftBrush", new Color(0x33, accentColor.R, accentColor.G, accentColor.B));
        // Dark or light label, whichever is readable on the accent.
        var luminance = (0.299 * accentColor.R + 0.587 * accentColor.G + 0.114 * accentColor.B) / 255;
        Set("OnAccentBrush", luminance > 0.5 ? Color.Parse("#0B0B0B") : Colors.White);
        foreach (var control in (string[])["TextControl", "ComboBox"])
        {
            Set(control + "BorderBrush", Color.Parse(theme.Line));
            Set(control + "BorderBrushPointerOver", Color.Parse(theme.Muted));
            Set(control + "Background", Color.Parse(theme.Panel));
            Set(control + "BackgroundPointerOver", Color.Parse(theme.Panel));
        }
        Set("TextControlBackgroundFocused", Color.Parse(theme.Panel));
        Set("TextControlPlaceholderForeground", Color.Parse(theme.Muted));
        Set("TextControlPlaceholderForegroundPointerOver", Color.Parse(theme.Muted));
        Set("TextControlPlaceholderForegroundFocused", Color.Parse(theme.Muted));
        resources["SystemAccentColor"] = accentColor;
        foreach (var shade in (string[])["Dark1", "Dark2", "Dark3", "Light1", "Light2", "Light3"]) resources["SystemAccentColor" + shade] = accentColor;
    }
}
