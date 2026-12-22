// Basic 1.0 Image adapter. Reuses the 0.8 ImageRenderer helpers (fit, usage hint,
// avatar wrap, stale-load fencing) and the single mount media resolver. Never
// create a second resolver: load through MountedComponent.LoadImageAsync only.
//
// Usage: register once per catalog, then mount:
//   NativeCatalog.Register(Basic, "Image", ImageAdapter.Factory);
using A2UI.WinUI.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>Maps the pinned 1.0 Image definition onto the native Image control.</summary>
/// <remarks>
/// Differences from the 0.8 renderer: the schema defaults apply before the
/// layout hints (fit defaults to "fill", variant to "mediumFeature"), the
/// source is bound through the mount property seam, and the 1.0
/// <c>description</c> property becomes the accessible name. The returned
/// load lease is owned by the occurrence, so detaching cancels pending loads.
/// </remarks>
internal static class ImageAdapter
{
    internal static readonly ComponentFactory Factory = new(Validate, _ => [], Create);

    // The Basic schema owns wire shape validation. This guard keeps the factory
    // safe in a factory-only catalog where no schema checks the definition.
    private static bool Validate(JsonObject definition) => definition["url"] switch
    {
        JsonValue { } url => url.GetValueKind() == JsonValueKind.String,
        JsonObject => true, // @path or @call binding
        _ => false,
    };

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var variant = definition["variant"]?.GetValue<string>() ?? "mediumFeature";
        var image = new global::Microsoft.UI.Xaml.Controls.Image();
        var fit = definition["fit"]?.GetValue<string>() ?? "fill";
        ImageRenderer.ApplyUsageHint(image, variant);
        // The legacy header hint forces cropping. In 1.0 the fit owns scaling.
        ImageRenderer.ApplyFit(image, fit);

        // One generation per occurrence. The per-occurrence budget bounds how
        // many loads a single occurrence can reserve; the lease cancels a
        // pending load when the occurrence detaches or the view is replaced.
        var update = ImageRenderer.BindSource(image, mount.LoadImageAsync, mount.MediaBudget, null, out var cleanup);
        mount.Own(cleanup);
        mount.BindMedia("url", definition["url"], value =>
        {
            // A denied or failed replacement must not leave the previous model's image visible.
            image.Source = null;
            _ = update(MountedComponent.Display(value));
        });
        if (definition["description"] is { } description && definition[EnvelopeKeys.Accessibility]?["label"] is null)
            mount.BindProperty("description", description, value => AutomationProperties.SetName(image, MountedComponent.Display(value)));
        var frame = ImageRenderer.WrapImage(image, variant);
        if (fit != "scaleDown") return frame;

        // Measure the source at its natural size inside the variant's frame. A Viewbox
        // also handles source changes without keeping dimensions from a previous load.
        var box = new Viewbox
        {
            Width = image.Width, Height = image.Height,
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
        };
        image.ClearValue(FrameworkElement.WidthProperty);
        image.ClearValue(FrameworkElement.HeightProperty);
        if (frame is Border avatar) avatar.Child = box;
        else frame = box;
        box.Child = image;
        return frame;
    }
}