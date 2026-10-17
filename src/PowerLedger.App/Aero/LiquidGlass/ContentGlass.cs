using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

namespace PowerLedger.App.Aero;

/// <summary>
/// The recipe over the App's own content beneath a top-level piece (Plan AG, Aero item 3). A dialog, a toast or a menu
/// floats over the App's own panes, and the browser's backdrop filter reads everything painted before the piece: the page
/// as well as what is behind it. The live capture never has the App's own windows (they are left out of it, so no glass
/// shows itself), so the engine's backdrop shows only what is behind the window; this element lays the window's content
/// under the piece (its <see cref="AddLayer"/> layers, as VisualBrushes, and <see cref="AddPlain"/> ones such as the scrim) through
/// the same four WPF passes the engine's effects path runs (LiquidGlassEffects: brightness with the box mirrored into its
/// margin, the Gaussian across and down, the displacement through the piece's source map and the linearRGB trip), clipped
/// to the piece's rounded rectangle. Over the piece's own glass (what is behind the window, through the recipe) it gives
/// what the browser gives: the content refracted by the glass's turbulence, never only blurred.
/// <para>Compositor friendly and quiet at rest: the passes run on WPF's render thread, cached where WPF draws in
/// hardware, so they run again only when the content beneath changes; the map is made once per size, off the UI thread;
/// the layers are lined up when the piece is laid out (<see cref="Place"/>), never per frame. It is no part of what a
/// piece inside the piece reads (the template marks its host out of the backdrop), as Chromium's backdrop root has it.</para>
/// </summary>
internal sealed class ContentGlass : FrameworkElement
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(nameof(CornerRadius), typeof(CornerRadius),
        typeof(ContentGlass), new FrameworkPropertyMetadata(new CornerRadius(LiquidGlassRecipe.CornerRadius), FrameworkPropertyMetadataOptions.AffectsArrange));

    private readonly Border _displaceHost = new() { Visibility = Visibility.Hidden };
    private readonly Border _downHost = new();
    private readonly Border _acrossHost = new();
    private readonly Canvas _brightHost = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Grid _picture = new() { IsHitTestVisible = false };
    private readonly GlassDisplaceEffect _displace = new();
    private readonly GlassBlurEffect _down = new(down: true);
    private readonly GlassBlurEffect _across = new(down: false);
    private readonly GlassBrightnessEffect _bright = new();
    private readonly ImageBrush _map = new() { Stretch = Stretch.Fill };
    private readonly BitmapCache _cache = new() { SnapsToDevicePixels = true };
    private readonly List<(VisualBrush Brush, Visual Visual)> _layers = [];
    private (int W, int H, int Margin, double Dpi)? _mapFor, _mapWanted;
    private int _mapGeneration;
    private (Size Size, CornerRadius Radius)? _clipFor;
    private (Point At, Visual Frame)? _placedAt;
    private Size _arranged;
    private double _dpi = 1;
    private int _margin;

    public ContentGlass()
    {
        IsHitTestVisible = false;
        Focusable = false;
        RenderOptions.SetBitmapScalingMode(_map, BitmapScalingMode.NearestNeighbor);
        _brightHost.Children.Add(_picture);
        _brightHost.Effect = _bright;
        _acrossHost.Child = _brightHost;
        _acrossHost.Effect = _across;
        _downHost.Child = _acrossHost;
        _downHost.Effect = _down;
        _displaceHost.Child = _downHost;
        _displace.Map = _map;
        _displaceHost.Effect = _displace;
        AddVisualChild(_displaceHost);
        Loaded += (_, _) => CacheMode = Hardware() ? _cache : null;
    }

    /// <summary>The piece's corners; the recipe's 28 by default.</summary>
    public CornerRadius CornerRadius { get => (CornerRadius)GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }

    /// <summary>Whether the passes have their map and draw, for a test.</summary>
    internal bool IsReady => _mapFor != null && _mapFor == _mapWanted && _displaceHost.Visibility == Visibility.Visible;

    /// <summary>Raised when a new source map is on the displacement pass, for a test.</summary>
    internal event Action? MapReady;

    /// <summary>The visuals laid under the piece, bottom first, for a test.</summary>
    internal IReadOnlyList<Visual> Layers => [.. _layers.Select(l => l.Visual)];

    /// <summary>Lays <paramref name="visual"/> (part of the window's content) next in the picture, over the layers before it.</summary>
    public void AddLayer(Visual visual)
    {
        var brush = new VisualBrush(visual) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
        _layers.Add((brush, visual));
        _picture.Children.Add(new Rectangle { Fill = brush });
        Align();
    }

    /// <summary>Lays <paramref name="plain"/> next in the picture over its whole area: a layer the same everywhere (the scrim,
    /// its brush and fade bound to the window's own), which needs no lining up.</summary>
    public void AddPlain(UIElement plain) => _picture.Children.Add(plain);

    /// <summary>Where the piece's box lies over the content: its top left at <paramref name="at"/> in <paramref name="frame"/>'s
    /// coordinates, every layer's visual being in <paramref name="frame"/>'s tree. Called when the piece is laid out.</summary>
    public void Place(Point at, Visual frame)
    {
        _placedAt = (at, frame);
        Align();
    }

    private void Align()
    {
        if (_placedAt is not { } placed || _arranged.Width <= 0) return;
        var m = _margin / _dpi;
        foreach (var (brush, visual) in _layers)
        {
            if (Origin(visual, placed.Frame) is not { } origin) continue;   // not in the frame's tree (closing)
            var viewbox = new Rect(placed.At.X - origin.X - m, placed.At.Y - origin.Y - m, _arranged.Width + 2 * m, _arranged.Height + 2 * m);
            if (brush.Viewbox != viewbox) brush.Viewbox = viewbox;
        }
    }

    /// <summary>
    /// Where the origin of <paramref name="visual"/>'s VisualBrush lies in <paramref name="frame"/>'s coordinates. A
    /// VisualBrush draws its visual with the visual's own offset (its margin, its place in its panel), so the brush's space
    /// is the visual's parent's: the parent's origin in the frame, or, for the frame itself, its own offset back.
    /// </summary>
    internal static Point? Origin(Visual visual, Visual frame)
    {
        if (ReferenceEquals(visual, frame))
        {
            var own = VisualTreeHelper.GetOffset(visual);
            return new Point(-own.X, -own.Y);
        }
        if (VisualTreeHelper.GetParent(visual) is not Visual parent) return null;
        if (ReferenceEquals(parent, frame)) return new Point(0, 0);
        try
        {
            return parent.TransformToAncestor(frame).Transform(new Point(0, 0));
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => index == 0 ? _displaceHost : throw new ArgumentOutOfRangeException(nameof(index));

    protected override Size MeasureOverride(Size availableSize)
    {
        _displaceHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _arranged = finalSize;
        var sigma = LiquidGlassRecipe.BlurDeviation * _dpi;
        // As the engine's effects path: the blur reaches ceil(3 sigma) texels, each bilinear pair one further; two more keep
        // the edge texels whole.
        _margin = Math.Min(LiquidGlassEffects.MaxBlurRadius, (int)Math.Ceiling(3 * sigma)) + 2;
        var m = _margin / _dpi;
        var outer = new Size(finalSize.Width + 2 * m, finalSize.Height + 2 * m);
        _displaceHost.Arrange(new Rect(-m, -m, outer.Width, outer.Height));
        if (_picture.Width != outer.Width) _picture.Width = outer.Width;
        if (_picture.Height != outer.Height) _picture.Height = outer.Height;
        _across.Sigma = sigma;
        _down.Sigma = sigma;
        double w = Math.Round(finalSize.Width * _dpi), h = Math.Round(finalSize.Height * _dpi);
        var texel = new Point4D(1 / (w + 2 * _margin), 1 / (h + 2 * _margin), 0, 0);
        _across.Texel = texel;
        _down.Texel = texel;
        _displace.Texel = texel;
        _bright.Box = new Point4D(_margin * texel.X, _margin * texel.Y, (_margin + w) * texel.X, (_margin + h) * texel.Y);
        ClipTo(finalSize);
        UpdateMap((int)w, (int)h);
        Align();
        return finalSize;
    }

    private void ClipTo(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        var r = CornerRadius;
        if (_clipFor == (size, r)) return;
        _clipFor = (size, r);
        var most = Math.Min(size.Width, size.Height) / 2;
        var clip = new RectangleGeometry(new Rect(size), Math.Min(r.TopLeft, most), Math.Min(r.TopLeft, most));
        clip.Freeze();
        Clip = clip;
    }

    /// <summary>The piece's source map off the UI thread, as LiquidGlassBackdrop makes its own: the turbulence is shared,
    /// so after the first piece at a display scale this is a mirror and a pack. The passes show once it is on.</summary>
    private void UpdateMap(int w, int h)
    {
        if (w <= 0 || h <= 0) return;
        var wanted = (w, h, _margin, _dpi);
        if (_mapWanted == wanted) return;
        _mapWanted = wanted;
        var generation = ++_mapGeneration;
        var (margin, dpi) = (_margin, _dpi);
        Task.Run(() =>
        {
            var pixels = DisplacementField.Shared(w, h, dpi).SourceMap(w, h, margin, LiquidGlassRecipe.Scale);
            var bitmap = BitmapSource.Create(w + 2 * margin, h + 2 * margin, 96, 96, PixelFormats.Bgra32, null, pixels, (w + 2 * margin) * 4);
            bitmap.Freeze();
            return bitmap;
        }).ContinueWith(done =>
        {
            if (generation != _mapGeneration || done.Status != TaskStatus.RanToCompletion) return;
            _map.ImageSource = done.Result;
            _mapFor = wanted;
            _displaceHost.Visibility = Visibility.Visible;
            MapReady?.Invoke();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Whether WPF draws the piece's window in hardware: there the finished passes are cached; its software renderer
    /// draws a cached chain of effects out of place.</summary>
    private bool Hardware()
        => PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource { CompositionTarget.RenderMode: not System.Windows.Interop.RenderMode.SoftwareOnly }
           && (RenderCapability.Tier >> 16) >= 2 && !SystemParameters.IsRemoteSession && RenderOptions.ProcessRenderMode != System.Windows.Interop.RenderMode.SoftwareOnly;
}
