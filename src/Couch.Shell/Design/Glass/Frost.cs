using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// What glass on a page frosts: a blurred bitmap and the element it covers exactly (Stretch
/// Fill), normally the whole page canvas. The top shelf publishes one; the page hands it to
/// its glass with <see cref="Frost.SetSource"/>.
/// </summary>
public sealed class FrostSource
{
    public Visual? Anchor { get; private set; }
    public IImage? Image { get; private set; }

    public event Action? Changed;

    public void Set(Visual? anchor, IImage? image)
    {
        if (ReferenceEquals(anchor, Anchor) && ReferenceEquals(image, Image)) return;
        Anchor = anchor;
        Image = image;
        Changed?.Invoke();
    }
}

/// <summary>The frost source for everything inside an element (inherited, like a font).</summary>
public sealed class Frost : AvaloniaObject
{
    public static readonly AttachedProperty<FrostSource?> SourceProperty =
        AvaloniaProperty.RegisterAttached<Frost, Control, FrostSource?>("Source", inherits: true);

    public static FrostSource? GetSource(Control c) => c.GetValue(SourceProperty);
    public static void SetSource(Control c, FrostSource? source) => c.SetValue(SourceProperty, source);
}

/// <summary>
/// The material of glass: the blurred art that lies behind the panel, lined up with the page,
/// under the Glass tint. Without a frost source (or before the blur is ready) it is the tint
/// alone, the translucent fallback. Placed in every glass template under its content.
/// Positions come from layout only (not render transforms), so a panel that is opening with
/// its slight grow frosts the right place once it has settled.
/// </summary>
public sealed class FrostLayer : Control
{
    public static readonly StyledProperty<IBrush?> TintProperty = AvaloniaProperty.Register<FrostLayer, IBrush?>(nameof(Tint));
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty = AvaloniaProperty.Register<FrostLayer, CornerRadius>(nameof(CornerRadius));

    private FrostSource? _source;
    private Point? _drawnAt;

    static FrostLayer()
    {
        AffectsRender<FrostLayer>(TintProperty, CornerRadiusProperty);
    }

    public FrostLayer()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapInterpolationMode(this, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
    }

    public IBrush? Tint { get => GetValue(TintProperty); set => SetValue(TintProperty, value); }
    public CornerRadius CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }

    /// <summary>True while the blurred art shows (the gallery labels it).</summary>
    public bool IsFrosted => _source?.Image is not null && _source.Anchor is not null;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == Frost.SourceProperty) Watch(change.GetNewValue<FrostSource?>());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Watch(Frost.GetSource(this));
        LayoutUpdated += OnLayoutUpdated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= OnLayoutUpdated;
        Watch(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Watch(FrostSource? source)
    {
        if (ReferenceEquals(source, _source)) return;
        if (_source is not null) _source.Changed -= InvalidateVisual;
        _source = source;
        if (_source is not null) _source.Changed += InvalidateVisual;
        InvalidateVisual();
    }

    // Something moved (a scroll, a toast appearing): draw again only if the art behind moved.
    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!IsFrosted) return;
        if (AnchorOffset() != _drawnAt) InvalidateVisual();
    }

    /// <summary>The anchor's top-left in this control's coordinates, by layout alone.</summary>
    private Point? AnchorOffset()
    {
        if (_source?.Anchor is not { } anchor) return null;
        Visual? root = TopLevel.GetTopLevel(this);
        if (root is null || !ReferenceEquals(TopLevel.GetTopLevel(anchor), root)) return null;
        return LayoutPosition(anchor, root) - LayoutPosition(this, root);
    }

    private static Point LayoutPosition(Visual v, Visual root)
    {
        var p = new Point();
        for (Visual? x = v; x is not null && !ReferenceEquals(x, root); x = x.GetVisualParent())
            p += x.Bounds.Position;
        return p;
    }

    public override void Render(DrawingContext context)
    {
        var shape = new RoundedRect(new Rect(Bounds.Size), CornerRadius);
        _drawnAt = AnchorOffset();
        if (_source?.Image is { } image && _source.Anchor is { } anchor && _drawnAt is { } at)
        {
            using (context.PushClip(shape))
                context.DrawImage(image, new Rect(image.Size), new Rect(at, anchor.Bounds.Size));
        }
        if (Tint is { } tint) context.DrawRectangle(tint, null, shape);
    }
}
