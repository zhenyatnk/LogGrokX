using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace LogGrokX.Controls.TextRender;

public static class ClippingRectProviderBehavior
{
    public static readonly DependencyProperty ClippingRectProviderProperty = DependencyProperty.RegisterAttached(
        "ClippingRectProvider", typeof(FrameworkElement), typeof(ClippingRectProviderBehavior),
        new FrameworkPropertyMetadata(default(FrameworkElement),
            FrameworkPropertyMetadataOptions.Inherits, ClippingRectProviderChanged));

    private static readonly DependencyProperty TrackerProperty = DependencyProperty.RegisterAttached(
        "Tracker", typeof(Tracker), typeof(ClippingRectProviderBehavior));

    private static readonly DependencyProperty ViewportProperty = DependencyProperty.RegisterAttached(
        "Viewport", typeof(Viewport), typeof(ClippingRectProviderBehavior));

    public static void SetClippingRectProvider(DependencyObject element, FrameworkElement value)
        => element.SetValue(ClippingRectProviderProperty, value);

    public static FrameworkElement? GetClippingRectProvider(DependencyObject element)
        => (FrameworkElement?)element.GetValue(ClippingRectProviderProperty);

    internal static Rect? GetClippingRect(FrameworkElement element) =>
        (element.GetValue(TrackerProperty) as Tracker)?.GetClip();

    public static Rect GetClippingRect(FrameworkElement container, FrameworkElement element)
    {
        var offset = new Vector();
        for (Visual? visual = element; visual != container; visual = VisualTreeHelper.GetParent(visual) as Visual)
        {
            if (visual == null || VisualTreeHelper.GetTransform(visual) is { Value.IsIdentity: false })
            {
                if (container.FindCommonVisualAncestor(element) == null)
                    return Rect.Empty;

                var transform = element.TransformToVisual(container).Inverse;
                return transform == null
                    ? Rect.Empty
                    : Rect.Intersect(new Rect(element.RenderSize), transform.TransformBounds(new Rect(container.RenderSize)));
            }

            offset += VisualTreeHelper.GetOffset(visual);
        }

        return Rect.Intersect(new Rect(element.RenderSize),
            new Rect(new Point(-offset.X, -offset.Y), container.RenderSize));
    }

    private static void ClippingRectProviderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not (FrameworkElement element and IClippingRectChangesAware target))
            return;

        (element.GetValue(TrackerProperty) as Tracker)?.Detach();
        if (e.NewValue is FrameworkElement container)
        {
            if (container.GetValue(ViewportProperty) is not Viewport viewport)
            {
                viewport = new Viewport(container);
                container.SetValue(ViewportProperty, viewport);
            }

            element.SetValue(TrackerProperty, new Tracker(viewport, element, target));
        }
        else
        {
            element.ClearValue(TrackerProperty);
            target.OnChildRectChanged(new Rect(element.RenderSize));
        }
    }

    private sealed class Viewport(FrameworkElement container)
    {
        private readonly HashSet<Tracker> _visible = new();
        public FrameworkElement Container => container;

        public void Add(Tracker tracker)
        {
            if (_visible.Add(tracker) && _visible.Count == 1)
                container.LayoutUpdated += OnLayoutUpdated;
        }

        public void Remove(Tracker tracker)
        {
            if (_visible.Remove(tracker) && _visible.Count == 0)
                container.LayoutUpdated -= OnLayoutUpdated;
        }

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            foreach (var tracker in _visible)
                tracker.Update();
        }
    }

    private sealed class Tracker
    {
        private readonly Viewport _viewport;
        private readonly FrameworkElement _element;
        private readonly IClippingRectChangesAware _target;
        private Rect? _lastClip;
        private bool _hasLayout;

        public Tracker(Viewport viewport, FrameworkElement element, IClippingRectChangesAware target)
        {
            _viewport = viewport;
            _element = element;
            _target = target;
            element.IsVisibleChanged += OnVisibilityChanged;
            if (element.IsVisible)
                viewport.Add(this);
        }

        public void Detach()
        {
            _element.IsVisibleChanged -= OnVisibilityChanged;
            _viewport.Remove(this);
        }

        private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            _hasLayout = false;
            if (_element.IsVisible)
                _viewport.Add(this);
            else
                _viewport.Remove(this);
        }

        public Rect GetClip()
        {
            if (_hasLayout && _lastClip is { } last && _element.IsArrangeValid && _viewport.Container.IsArrangeValid)
                return last;

            // A recycled row can still have its old offset during arrange. Recheck a different clip after layout.
            var clip = GetClippingRect(_viewport.Container, _element);
            if (_lastClip != clip)
                _lastClip = null;
            return clip;
        }

        public void Update()
        {
            var clip = GetClippingRect(_viewport.Container, _element);
            _hasLayout = true;
            if (_lastClip == clip)
                return;

            _lastClip = clip;
            _target.OnChildRectChanged(clip);
        }
    }
}
