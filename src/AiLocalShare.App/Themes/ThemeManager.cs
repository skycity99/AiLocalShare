using System.Windows;
using System.Windows.Media;
using AiLocalShare.App.Localization;
using WpfApp = System.Windows.Application;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;

namespace AiLocalShare.App.Themes;

public sealed record AccentPreset(string Key, string Hex, SolidColorBrush SwatchBrush)
{
    public string Name => LocalizationService.Instance[Key];
}

public static class ThemeManager
{
    public static readonly string[] AvailableThemes = ["TeamsDark", "ModernLight", "MidnightBlue", "WarmSlate"];

    public static readonly AccentPreset[] AccentPresets =
    [
        CreatePreset("Settings.AccentTeamsIndigo", "#5B5FC7"),
        CreatePreset("Settings.AccentFluentBlue", "#0078D4"),
        CreatePreset("Settings.AccentEmeraldTeal", "#0D9488"),
        CreatePreset("Settings.AccentRoyalViolet", "#7C3AED"),
        CreatePreset("Settings.AccentAmberGold", "#D97706"),
        CreatePreset("Settings.AccentRoseCrimson", "#E11D48")
    ];

    private static AccentPreset CreatePreset(string key, string hex)
    {
        var color = (WpfColor)WpfColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return new AccentPreset(key, hex, brush);
    }

    public static void ApplyTheme(string themeName, string accentHex)
    {
        var app = WpfApp.Current;
        if (app is null) return;

        string normalized = AvailableThemes.Contains(themeName, StringComparer.OrdinalIgnoreCase)
            ? AvailableThemes.First(t => t.Equals(themeName, StringComparison.OrdinalIgnoreCase))
            : "TeamsDark";

        var uri = new Uri($"Themes/{normalized}.xaml", UriKind.Relative);
        var newDict = new ResourceDictionary { Source = uri };

        // Remove ALL existing theme dictionaries (including the initial one from App.xaml)
        var toRemove = app.Resources.MergedDictionaries
            .Where(d => d.Source is not null &&
                        AvailableThemes.Any(t => d.Source.OriginalString.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        foreach (var old in toRemove)
            app.Resources.MergedDictionaries.Remove(old);

        app.Resources.MergedDictionaries.Insert(0, newDict);
        ApplyAccent(accentHex);
    }

    public static void ApplyAccent(string accentHex)
    {
        var app = WpfApp.Current;
        if (app is null) return;

        WpfColor baseColor;
        try
        {
            baseColor = (WpfColor)WpfColorConverter.ConvertFromString(accentHex);
        }
        catch
        {
            baseColor = (WpfColor)WpfColorConverter.ConvertFromString("#5B5FC7");
        }

        var hoverColor = WpfColor.FromRgb(
            (byte)Math.Min(255, baseColor.R + 20),
            (byte)Math.Min(255, baseColor.G + 20),
            (byte)Math.Min(255, baseColor.B + 20));

        var softColor = WpfColor.FromArgb(46, baseColor.R, baseColor.G, baseColor.B);

        app.Resources["AccentBrush"] = new SolidColorBrush(baseColor);
        app.Resources["AccentHoverBrush"] = new SolidColorBrush(hoverColor);
        app.Resources["AccentSoftBrush"] = new SolidColorBrush(softColor);
    }
}
