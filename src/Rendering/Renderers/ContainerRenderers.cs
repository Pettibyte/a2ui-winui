using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json.Nodes;
using A2UI.WinUI.Protocol;

namespace A2UI.WinUI.Rendering.Renderers;

public sealed class RowRenderer : IComponentRenderer
{
    public string ComponentName => "Row";

    public FrameworkElement Render(A2UIComponentDef c, RenderContext ctx)
    {
        var sp = ContainerHelpers.Stack(Orientation.Horizontal, ctx.Theme.Spacing);
        ContainerHelpers.ApplyDistribution(sp, c.Properties["distribution"]?.GetValue<string>(), horizontal: true);
        ContainerHelpers.ApplyAlignment(sp, c.Properties["alignment"]?.GetValue<string>(), horizontal: true);

        foreach (var childId in ctx.GetExplicitChildren(c))
        {
            var built = ctx.BuildChild(childId);
            if (built != null) sp.Children.Add(built);
        }
        return sp;
    }
}

public sealed class ColumnRenderer : IComponentRenderer
{
    public string ComponentName => "Column";

    public FrameworkElement Render(A2UIComponentDef c, RenderContext ctx)
    {
        var sp = ContainerHelpers.Stack(Orientation.Vertical, ctx.Theme.Spacing);
        ContainerHelpers.ApplyDistribution(sp, c.Properties["distribution"]?.GetValue<string>(), horizontal: false);
        ContainerHelpers.ApplyAlignment(sp, c.Properties["alignment"]?.GetValue<string>(), horizontal: false);

        foreach (var childId in ctx.GetExplicitChildren(c))
        {
            var built = ctx.BuildChild(childId);
            if (built != null) sp.Children.Add(built);
        }
        return sp;
    }
}

public sealed class ListRenderer : IComponentRenderer
{
    public string ComponentName => "List";

    public FrameworkElement Render(A2UIComponentDef c, RenderContext ctx)
    {
        var direction = c.Properties["direction"]?.GetValue<string>() ?? "vertical";
        var orientation = direction.Equals("horizontal", StringComparison.OrdinalIgnoreCase)
            ? Orientation.Horizontal
            : Orientation.Vertical;

        // Virtualize via ItemsRepeater + ItemsRepeaterScrollHost. Building 10k
        // FrameworkElements upfront — the previous StackPanel behavior — was
        // fine for tiny lists but pinned the UI thread on large ones. The
        // repeater realizes only the items in the viewport. (Spec §5 calls
        // this out as the expected mapping for v1.)
        var children = ctx.GetExplicitChildren(c);
        var alignmentValue = c.Properties["alignment"]?.GetValue<string>();
        var spacing = ctx.Theme.Spacing is { } sp ? sp : 6.0;

        return CreateList(orientation, spacing, children, new ChildIdTemplate(ctx), alignmentValue);
    }

    internal static ScrollViewer CreateList(Orientation orientation, double spacing, object children,
        IElementFactory template, string? alignmentValue)
    {
        var layout = new StackLayout
        {
            Orientation = orientation,
            Spacing = spacing,
        };

        var repeater = new ItemsRepeater
        {
            Layout = layout,
            ItemsSource = children,
            ItemTemplate = template,
        };

        var scrollViewer = new ScrollViewer
        {
            HorizontalScrollMode = orientation == Orientation.Horizontal ? ScrollMode.Auto : ScrollMode.Disabled,
            HorizontalScrollBarVisibility = orientation == Orientation.Horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            VerticalScrollMode = orientation == Orientation.Vertical ? ScrollMode.Auto : ScrollMode.Disabled,
            VerticalScrollBarVisibility = orientation == Orientation.Vertical ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            Content = repeater,
        };
        // Cross-axis alignment lives on the scrollviewer; the repeater's layout
        // governs main-axis flow.
        if (alignmentValue != null)
        {
            if (orientation == Orientation.Horizontal)
            {
                scrollViewer.VerticalAlignment = alignmentValue switch
                {
                    "start" => VerticalAlignment.Top,
                    "center" => VerticalAlignment.Center,
                    "end" => VerticalAlignment.Bottom,
                    "stretch" => VerticalAlignment.Stretch,
                    _ => scrollViewer.VerticalAlignment,
                };
            }
            else
            {
                scrollViewer.HorizontalAlignment = alignmentValue switch
                {
                    "start" => HorizontalAlignment.Left,
                    "center" => HorizontalAlignment.Center,
                    "end" => HorizontalAlignment.Right,
                    "stretch" => HorizontalAlignment.Stretch,
                    _ => scrollViewer.HorizontalAlignment,
                };
            }
        }
        return scrollViewer;
    }

    /// <summary>
    /// Resolves each <c>children[i]</c> string-id back to its A2UI component on
    /// realization. Caches by id so scrolling back to a previously-realized item
    /// reuses the same instance and its bindings stay subscribed.
    /// </summary>
    private sealed class ChildIdTemplate : Microsoft.UI.Xaml.IElementFactory
    {
        private readonly RenderContext _ctx;
        private readonly System.Collections.Generic.Dictionary<string, UIElement> _cache = new(StringComparer.Ordinal);
        public ChildIdTemplate(RenderContext ctx) { _ctx = ctx; }

        public UIElement GetElement(Microsoft.UI.Xaml.ElementFactoryGetArgs args)
        {
            if (args.Data is string id)
            {
                if (_cache.TryGetValue(id, out var existing))
                    return existing;
                var built = _ctx.BuildChild(id) ?? (UIElement)new ContentPresenter();
                _cache[id] = built;
                return built;
            }
            return new ContentPresenter();
        }

        public void RecycleElement(Microsoft.UI.Xaml.ElementFactoryRecycleArgs args)
        {
            // Keep the realized element in the cache so re-realization reuses it
            // and its DataModel subscriptions stay live. Removing here would
            // double-build on every scroll.
        }
    }
}

public sealed class CardRenderer : IComponentRenderer
{
    public string ComponentName => "Card";

    public FrameworkElement Render(A2UIComponentDef c, RenderContext ctx)
    {
        // Honor theme.Spacing as the card's padding so a tighter / looser
        // surface theme propagates down. Fallback 16 matches Fluent default.
        var border = CreateBorder(ctx.Theme.Spacing, ctx.Theme.CornerRadius);

        var childId = ctx.GetSingleChild(c, "child");
        if (childId != null) border.Child = ctx.BuildChild(childId);
        return border;
    }

    internal static Border CreateBorder(double? spacing = null, double? radius = null)
    {
        var pad = spacing is { } sp ? sp * 2 : 16;
        var border = new Border
        {
            CornerRadius = new CornerRadius(radius is { } r ? r : 8),
            Padding = new Thickness(pad),
            BorderThickness = new Thickness(1),
        };
        if (Application.Current.Resources.TryGetValue("CardBackgroundFillColorDefaultBrush", out var bg) && bg is Brush bgBrush)
            border.Background = bgBrush;
        if (Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var bs) && bs is Brush bsBrush)
            border.BorderBrush = bsBrush;
        return border;
    }
}

public sealed class TabsRenderer : IComponentRenderer
{
    internal static TabView CreateTabs() => new TabView
        {
            IsAddTabButtonVisible = false,
            CanReorderTabs = false,
            CanDragTabs = false,
            TabWidthMode = TabViewWidthMode.SizeToContent,
            CloseButtonOverlayMode = TabViewCloseButtonOverlayMode.Auto,
        };

    public string ComponentName => "Tabs";
    internal static TabViewItem CreateTab(string titleText, UIElement? content) => new TabViewItem
        {
            Header = titleText,
            IsClosable = false,
            Content = content,
        };

    public FrameworkElement Render(A2UIComponentDef c, RenderContext ctx)
    {
        var tabs = CreateTabs();

        if (c.Properties["tabItems"] is JsonArray arr)
        {
            int tabIndex = 0;
            foreach (var node in arr)
            {
                if (node is not JsonObject tabObj) { tabIndex++; continue; }
                var titleVal = A2UIValue.From(tabObj["title"]);
                var titleText = ctx.ResolveString(titleVal) ?? ctx.GetString("A2UI_TabFallback");
                var childId = tabObj["child"]?.GetValue<string>();

                var tab = CreateTab(titleText, childId != null ? ctx.BuildChild(childId) : null);
                // Key by index even when two titles have no child ID.
                if (titleVal?.HasPath == true)
                {
                    var subKey = $"tab::{tabIndex}::title";
                    void Update() => tab.Header = ctx.ResolveString(titleVal) ?? ctx.GetString("A2UI_TabFallback");
                    ctx.WatchValue(c.Id, subKey, titleVal, Update);
                }

                tabs.TabItems.Add(tab);
                tabIndex++;
            }
        }
        return tabs;
    }
}

public sealed class ModalRenderer : IComponentRenderer
{
    internal static Button CreateTrigger(UIElement? entryElement) => new Button
        {
            Content = entryElement,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
        };

    public string ComponentName => "Modal";
    internal static ContentDialog CreateDialog(XamlRoot root, string? titleText, UIElement? contentElement, string close) => new ContentDialog
        {
            XamlRoot = root,
            Title = titleText ?? string.Empty,
            Content = contentElement,
            CloseButtonText = close,
        };

    public FrameworkElement Render(A2UIComponentDef c, RenderContext ctx)
    {
        // Render as a real ContentDialog launched from the entry-point child.
        // The entry-point is shown inline; clicking it shows the dialog with
        // the content-child as its body once the trigger is attached to XAML.
        var entryId = ctx.GetSingleChild(c, "entryPointChild");
        var contentId = ctx.GetSingleChild(c, "contentChild");

        var entryElement = entryId != null ? ctx.BuildChild(entryId) : null;
        var contentElement = contentId != null ? ctx.BuildChild(contentId) : null;

        // Wrap the entry in a Button so we have a uniform click target.
        // (A2UI entry-point may itself be a Button, but it may also be a Card/Text.)
        var trigger = CreateTrigger(entryElement);

        var titleVal = ctx.GetValue(c, "title");
        var titleText = ctx.ResolveString(titleVal);

        trigger.Click += async (_, _) =>
        {
            if (trigger.XamlRoot is null) return; // not yet in tree
            var dialog = CreateDialog(trigger.XamlRoot, titleText, contentElement, ctx.GetString("A2UI_ModalClose"));
            try { await dialog.ShowAsync(); }
            // slopwatch-ignore: SW003 Cleanup is best-effort; failure cannot improve caller state and the original outcome is preserved.
            catch { /* ContentDialog throws if another dialog is open; swallow */ }
        };
        AutomationHelpers.Apply(trigger, c, ctx);
        return trigger;
    }
}

public sealed class DividerRenderer : IComponentRenderer
{
    public string ComponentName => "Divider";

    public FrameworkElement Render(A2UIComponentDef c, RenderContext ctx)
    {
        var axis = c.Properties["axis"]?.GetValue<string>() ?? "horizontal";
        return CreateLine(axis, ctx.Theme.Spacing);
    }

    internal static Microsoft.UI.Xaml.Shapes.Rectangle CreateLine(string axis, double? spacing = null)
    {
        var rect = new Microsoft.UI.Xaml.Shapes.Rectangle();
        if (axis.Equals("vertical", StringComparison.OrdinalIgnoreCase))
        {
            rect.Width = 1;
            rect.HorizontalAlignment = HorizontalAlignment.Center;
            rect.VerticalAlignment = VerticalAlignment.Stretch;
        }
        else
        {
            rect.Height = 1;
            rect.HorizontalAlignment = HorizontalAlignment.Stretch;
            rect.VerticalAlignment = VerticalAlignment.Center;
        }
        var marginV = spacing is { } sp ? sp / 2 : 4;
        rect.Margin = new Thickness(0, marginV, 0, marginV);
        if (Application.Current.Resources.TryGetValue("DividerStrokeColorDefaultBrush", out var divBrush) && divBrush is Brush b)
            rect.Fill = b;
        else
            rect.Fill = new SolidColorBrush(Microsoft.UI.Colors.Gray);
        return rect;
    }
}

internal static class ContainerHelpers
{
    internal static StackPanel Stack(Orientation orientation, double? spacing = null) =>
        new() { Orientation = orientation, Spacing = spacing ?? 8, MinWidth = 0 };

    public static void ApplyDistribution(FrameworkElement sp, string? value, bool horizontal)
    {
        if (value == null) return;
        // StackPanel doesn't have a true justify-content; map to alignment of the panel itself.
        if (horizontal)
        {
            sp.HorizontalAlignment = value switch
            {
                "start" => HorizontalAlignment.Left,
                "center" => HorizontalAlignment.Center,
                "end" => HorizontalAlignment.Right,
                "spaceBetween" or "spaceAround" or "spaceEvenly" => HorizontalAlignment.Stretch,
                _ => sp.HorizontalAlignment,
            };
        }
        else
        {
            sp.VerticalAlignment = value switch
            {
                "start" => VerticalAlignment.Top,
                "center" => VerticalAlignment.Center,
                "end" => VerticalAlignment.Bottom,
                "spaceBetween" or "spaceAround" or "spaceEvenly" => VerticalAlignment.Stretch,
                _ => sp.VerticalAlignment,
            };
        }
    }

    public static void ApplyAlignment(FrameworkElement sp, string? value, bool horizontal)
    {
        if (value == null) return;
        // Cross-axis alignment.
        if (horizontal)
        {
            sp.VerticalAlignment = value switch
            {
                "start" => VerticalAlignment.Top,
                "center" => VerticalAlignment.Center,
                "end" => VerticalAlignment.Bottom,
                "stretch" => VerticalAlignment.Stretch,
                _ => sp.VerticalAlignment,
            };
        }
        else
        {
            sp.HorizontalAlignment = value switch
            {
                "start" => HorizontalAlignment.Left,
                "center" => HorizontalAlignment.Center,
                "end" => HorizontalAlignment.Right,
                "stretch" => HorizontalAlignment.Stretch,
                _ => sp.HorizontalAlignment,
            };
        }
    }
}
