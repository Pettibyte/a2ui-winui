// Basic 1.0 Video adapter. Reuses the 0.8 NativePlayback construction, source policy
// and release, and the shared image policy for the poster. The player stops and the
// poster load is cancelled when the occurrence detaches.
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Renders a Video definition as a full-width MediaPlayerElement with an optional
/// poster overlay. url is required and posterUrl is optional, both resolved as
/// DynamicString. Playback resolves through the surface media resolver and the poster
/// loads through the image loader; a blocked, empty or missing URL leaves that media
/// empty instead of raising an error. The mount owns the player release and the poster
/// cancellation lease, so removal stops playback and fences late poster results.
/// Usage: <c>catalog.Register(NativeCatalog.Basic, "Video", Video.Factory)</c>; the
/// factory creates one view per occurrence and reads url and posterUrl per mount.
/// </summary>
internal static class Video
{
    internal static readonly ComponentFactory Factory = new(Validate, _ => [], Create);

    // url is required by the card contract. The catalog schema validates the DynamicString
    // shape; the factory only guards against a definition that omits it.
    private static bool Validate(JsonObject definition) => definition["url"] is not null;

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var player = NativePlayback.Create(audio: false);
        mount.Own(NativePlayback.Release(player));
        var poster = new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        void Refresh() => poster.Visibility = poster.Source != null && player.Source == null
            ? Visibility.Visible : Visibility.Collapsed;

        // BindSource already owns cancellation and generation checks. Observe only accepted results.
        var token = poster.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) => Refresh());
        mount.Own(new RendererCleanup(() => poster.UnregisterPropertyChangedCallback(Image.SourceProperty, token)));
        var updatePoster = ImageRenderer.BindSource(poster, mount.LoadImageAsync, new MediaLoadBudget(), null, out var posterLease);
        mount.Own(posterLease);
        mount.BindProperty("url", definition["url"], value =>
        {
            NativePlayback.SetSource(player, Trimmed(value), mount.ResolvePlayback);
            Refresh();
        });
        mount.BindProperty("posterUrl", definition["posterUrl"], value =>
        {
            poster.Source = null;
            _ = updatePoster(Trimmed(value));
            Refresh();
        });
        return new Grid { Children = { player, poster } };
    }

    // The guide trims whitespace before validation; an empty result renders nothing.
    private static string? Trimmed(JsonNode? value) =>
        value is JsonValue atom && atom.TryGetValue<string>(out var text) && text.Trim() is { Length: > 0 } trimmed
            ? trimmed : null;
}