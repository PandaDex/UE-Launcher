using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using UeLaunch.Core;

namespace UeLaunch.App.Controls;

/// <summary>A stroked 24×24 icon that follows the surrounding text colour.</summary>
public sealed class Icon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<Icon, double>(nameof(Size), 16);

    static Icon()
    {
        AffectsRender<Icon>(DataProperty, TextElementForeground);
        AffectsMeasure<Icon>(SizeProperty);
    }

    private static AvaloniaProperty TextElementForeground => Avalonia.Controls.Documents.TextElement.ForegroundProperty;

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        if (Data is null) return;
        var scale = Size / 24;
        var pen = new Pen(GetValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty), 1.6 / scale * Math.Max(1, Size / 20), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(scale, scale))) context.DrawGeometry(null, pen, Data);
    }
}

/// <summary>
/// Shows an image decoded to roughly the size it is drawn at. The bitmap exists only while the control is on screen,
/// which keeps memory flat however many projects there are.
/// </summary>
public sealed class Thumbnail : Control
{
    private const int DecodeWidth = 480;
    private static readonly SemaphoreSlim Decoders = new(2);

    public static readonly StyledProperty<string?> PathProperty = AvaloniaProperty.Register<Thumbnail, string?>(nameof(Path));
    private Bitmap? _bitmap;
    private int _request;

    static Thumbnail() => AffectsRender<Thumbnail>(PathProperty);

    public string? Path { get => GetValue(PathProperty); set => SetValue(PathProperty, value); }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Load();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Clear();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PathProperty && TopLevel.GetTopLevel(this) is not null) Load();
    }

    private void Clear()
    {
        _request++;
        _bitmap?.Dispose();
        _bitmap = null;
    }

    private async void Load()
    {
        Clear();
        if (Path is not { } path) return;
        var request = _request;
        await Decoders.WaitAsync();
        Bitmap? bitmap = null;
        try
        {
            if (request == _request) bitmap = await Task.Run(() => Decode(path));
        }
        finally { Decoders.Release(); }
        if (request != _request)
        {
            bitmap?.Dispose();
            return;
        }
        _bitmap = bitmap;
        InvalidateVisual();
    }

    private static Bitmap? Decode(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Bitmap.DecodeToWidth(stream, DecodeWidth, BitmapInterpolationMode.MediumQuality);
        }
        catch (Exception) { return null; } // missing, locked or damaged image: the placeholder stays
    }

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        if (_bitmap is null || area.Width <= 0 || area.Height <= 0) return;
        var source = _bitmap.Size;
        var scale = Math.Max(area.Width / source.Width, area.Height / source.Height);
        var visible = new Size(area.Width / scale, area.Height / scale);
        var crop = new Rect((source.Width - visible.Width) / 2, (source.Height - visible.Height) / 2, visible.Width, visible.Height);
        context.DrawImage(_bitmap, crop, area);
    }
}

/// <summary>A thin bar showing what a project's size is made of: your work, plugins and code, history, or rebuildable cache.</summary>
public sealed class SizeBar : Control
{
    private const double SmallestPart = 4;

    private static readonly (string Category, string Title, IBrush Brush)[] Categories =
    [
        ("Content", "Content", new SolidColorBrush(Color.Parse("#4C9BE8"))),
        ("Code", "Code, plugins and config", new SolidColorBrush(Color.Parse("#57B894"))),
        ("Other", "Everything else", new SolidColorBrush(Color.Parse("#8A8F98"))),
        ("Cache", "Generated files", new SolidColorBrush(Color.Parse("#D9A441"))),
    ];

    public static readonly StyledProperty<SizeSnapshot?> SnapshotProperty = AvaloniaProperty.Register<SizeBar, SizeSnapshot?>(nameof(Snapshot));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<SizeBar, IBrush?>(nameof(Track));

    /// <summary>Height of the drawn bar. The control itself can be taller, which makes a thin bar easy to point at.</summary>
    public static readonly StyledProperty<double> BarHeightProperty = AvaloniaProperty.Register<SizeBar, double>(nameof(BarHeight), 4);

    private readonly record struct Part(string Category, string Title, IBrush Brush, long Bytes, double X, double Width);
    private string? _hovered;

    static SizeBar() => AffectsRender<SizeBar>(SnapshotProperty, TrackProperty, BarHeightProperty);

    public SizeBar()
    {
        ToolTip.SetShowDelay(this, 150);
        ToolTip.SetPlacement(this, PlacementMode.Pointer);
    }

    public double BarHeight { get => GetValue(BarHeightProperty); set => SetValue(BarHeightProperty, value); }

    public SizeSnapshot? Snapshot { get => GetValue(SnapshotProperty); set => SetValue(SnapshotProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    public static string CategoryOf(string folder) => folder.ToLowerInvariant() switch
    {
        "content" => "Content",
        "source" or "plugins" or "config" => "Code",
        "intermediate" or "deriveddatacache" or "saved" or "binaries" => "Cache",
        _ => "Other",
    };

    public static IBrush BrushOf(string category) => Categories.First(c => c.Category == category).Brush;

    /// <summary>Small parts are widened a little, so every colour can be seen and pointed at.</summary>
    private List<Part> Layout()
    {
        var parts = new List<Part>();
        if (Snapshot is not { TotalBytes: > 0 } size || Bounds.Width <= 0) return parts;
        var present = Categories.Select(c => (c.Category, c.Title, c.Brush, Bytes: size.Folders.Where(f => CategoryOf(f.Key) == c.Category).Sum(f => f.Value)))
            .Where(c => c.Bytes > 0).ToList();
        var widths = present.Select(c => Math.Max(SmallestPart, Bounds.Width * c.Bytes / size.TotalBytes)).ToList();
        var largest = widths.IndexOf(widths.Max());
        widths[largest] = Math.Max(0, widths[largest] - (widths.Sum() - Bounds.Width));
        double x = 0;
        for (var i = 0; i < present.Count; i++)
        {
            parts.Add(new(present[i].Category, present[i].Title, present[i].Brush, present[i].Bytes, x, widths[i]));
            x += widths[i];
        }
        return parts;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var x = e.GetPosition(this).X;
        Hover(Layout().Where(p => x >= p.X && x < p.X + p.Width).Cast<Part?>().FirstOrDefault());
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Hover(null);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SnapshotProperty) Hover(null); // the old numbers no longer apply
    }

    private void Hover(Part? part)
    {
        if (part?.Category == _hovered) return;
        _hovered = part?.Category;
        ToolTip.SetTip(this, part is { } p && Snapshot is { } size ? Describe(p, size) : null);
        InvalidateVisual();
    }

    private static string Describe(Part part, SizeSnapshot size)
    {
        const int shown = 5;
        var folders = size.Folders.Where(f => CategoryOf(f.Key) == part.Category && f.Value > 0).OrderByDescending(f => f.Value).ToList();
        var percent = part.Bytes * 100.0 / size.TotalBytes;
        var text = $"{part.Title}: {ByteSize.Format(part.Bytes)} ({(percent < 0.1 ? "< 0.1" : percent.ToString("0.#"))}%)";
        if (folders.Count == 1 && folders[0].Key.Equals(part.Title, StringComparison.OrdinalIgnoreCase)) return text;
        foreach (var (name, bytes) in folders.Take(shown)) text += $"\n{(name.Length == 0 ? "Files in the project root" : name)}  {ByteSize.Format(bytes)}";
        if (folders.Count > shown) text += $"\nand {folders.Count - shown} more";
        return text;
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // makes the whole area react to the mouse
        var bar = new Rect(0, (Bounds.Height - BarHeight) / 2, Bounds.Width, BarHeight);
        using var clip = context.PushClip(new RoundedRect(bar, BarHeight / 2));
        if (Track is not null) context.FillRectangle(Track, bar);
        foreach (var part in Layout())
        {
            using var dim = context.PushOpacity(_hovered is null || _hovered == part.Category ? 1 : 0.35);
            context.FillRectangle(part.Brush, new Rect(part.X, bar.Y, part.Width, bar.Height));
        }
    }
}
