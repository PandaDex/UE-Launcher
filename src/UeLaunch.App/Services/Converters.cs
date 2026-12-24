using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using UeLaunch.App.Controls;
using UeLaunch.Core;

namespace UeLaunch.App.Services;

public static class Converters
{
    public static readonly IValueConverter CategoryBrush = new FuncValueConverter<string?, IBrush?>(c => c is null ? null : SizeBar.BrushOf(c));
    public static readonly IValueConverter Size = new FuncValueConverter<long, string>(ByteSize.Format);

    public static readonly IValueConverter SeverityBrush = new FuncValueConverter<Severity, IBrush?>(s => Find<IBrush>(s switch
    {
        Severity.Problem => "DangerBrush", Severity.Warning => "WarningBrush", Severity.Good => "GoodBrush", _ => "MutedBrush",
    }));

    public static readonly IValueConverter SeverityIcon = new FuncValueConverter<Severity, Geometry?>(s => Find<Geometry>(s switch
    {
        Severity.Good => "Icon.CircleCheck", Severity.Info => "Icon.Info", _ => "Icon.TriangleAlert",
    }));

    public static readonly IValueConverter LogBrush = new FuncValueConverter<LogLevel, IBrush?>(l => Find<IBrush>(l switch
    {
        LogLevel.Error => "DangerBrush", LogLevel.Warning => "WarningBrush", _ => "TextBrush",
    }));

    private static T? Find<T>(string key) where T : class =>
        Application.Current!.TryGetResource(key, null, out var value) ? value as T : null;
}
