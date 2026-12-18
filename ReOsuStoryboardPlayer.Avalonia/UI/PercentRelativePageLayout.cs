using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ReOsuStoryboardPlayer.Avalonia.Views.Pages;

namespace ReOsuStoryboardPlayer.Avalonia.UI;

public partial class PercentRelativePageLayout : AvaloniaObject
{
    [GeneratedAttachedProperty(DefaultValue = double.NaN)]
    public static partial double GetWidthPercent(Control control);

    [GeneratedAttachedProperty(DefaultValue = double.NaN)]
    public static partial double GetHeightPercent(Control control);

    [GeneratedAttachedProperty(DefaultValue = double.NaN)]
    public static partial double GetMinWidthPercent(Control control);

    [GeneratedAttachedProperty(DefaultValue = double.NaN)]
    public static partial double GetMinHeightPercent(Control control);

    [GeneratedAttachedProperty(DefaultValue = double.NaN)]
    public static partial double GetMaxWidthPercent(Control control);

    [GeneratedAttachedProperty(DefaultValue = double.NaN)]
    public static partial double GetMaxHeightPercent(Control control);

    static PercentRelativePageLayout()
    {
        WidthPercentProperty.Changed.AddClassHandler<Control>(OnPercentChanged);
        HeightPercentProperty.Changed.AddClassHandler<Control>(OnPercentChanged);
        MinWidthPercentProperty.Changed.AddClassHandler<Control>(OnPercentChanged);
        MinHeightPercentProperty.Changed.AddClassHandler<Control>(OnPercentChanged);
        MaxWidthPercentProperty.Changed.AddClassHandler<Control>(OnPercentChanged);
        MaxHeightPercentProperty.Changed.AddClassHandler<Control>(OnPercentChanged);
    }

    private static void OnPercentChanged(Control control, AvaloniaPropertyChangedEventArgs args)
    {
        if (!control.GetValue(IsTrackingSizeProperty))
        {
            control.SetValue(IsTrackingSizeProperty, true);
            control.AttachedToVisualTree += OnAttached;
            if (control.IsAttachedToVisualTree())
                TrackSize(control);
        }
        else if (control.IsAttachedToVisualTree() && GetSizeSource(control) is { } source)
            ApplySize(control, source.Bounds.Size);
    }

    private static readonly AttachedProperty<bool> IsTrackingSizeProperty =
        AvaloniaProperty.RegisterAttached<PercentRelativePageLayout, Control, bool>("IsTrackingSize");

    private static Control GetSizeSource(Control control)
    {
        // Dialog content is hosted outside the page's visual subtree.
        return control.FindAncestorOfType<PageViewBase>() ?? (Control)TopLevel.GetTopLevel(control);
    }

    private static void OnAttached(object sender, VisualTreeAttachmentEventArgs args)
        => TrackSize((Control)sender);

    private static void TrackSize(Control control)
    {
        var source = GetSizeSource(control);
        if (source is null)
            return;

        source.SizeChanged += OnSizeChanged;
        control.DetachedFromVisualTree += OnDetached;
        ApplySize(control, source.Bounds.Size);

        void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplySize(control, e.NewSize);

        void OnDetached(object sender, VisualTreeAttachmentEventArgs e)
        {
            source.SizeChanged -= OnSizeChanged;
            control.DetachedFromVisualTree -= OnDetached;
        }
    }

    private static void ApplySize(Control control, Size page)
    {
        Apply(Control.WidthProperty, page.Width, GetWidthPercent(control));
        Apply(Control.HeightProperty, page.Height, GetHeightPercent(control));
        Apply(Control.MinWidthProperty, page.Width, GetMinWidthPercent(control));
        Apply(Control.MinHeightProperty, page.Height, GetMinHeightPercent(control));
        Apply(Control.MaxWidthProperty, page.Width, GetMaxWidthPercent(control));
        Apply(Control.MaxHeightProperty, page.Height, GetMaxHeightPercent(control));

        void Apply(StyledProperty<double> property, double length, double percent)
        {
            if (!double.IsNaN(percent))
                control.SetCurrentValue(property, length * percent);
        }
    }
}
