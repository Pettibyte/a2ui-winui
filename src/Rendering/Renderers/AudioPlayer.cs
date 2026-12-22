// Basic 1.0 AudioPlayer factory: a caption plus a transport-control player.
// Usage: NativeCatalog registers AudioPlayer.Factory; the surface media policy
// gates every URL and mount disposal releases playback.
using A2UI.WinUI.Protocol;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Renders one audio occurrence: a caption TextBlock above a MediaPlayerElement.
/// The caption is inserted only while its resolved description is non-empty, so
/// presence tracks an initially empty or later-cleared description. The player
/// source is set through the mount's resolved playback policy and released when
/// the occurrence detaches.
/// </summary>
internal static class AudioPlayer
{
    internal static readonly ComponentFactory Factory = new(Validate, _ => [], Create);

    private static bool Validate(JsonObject definition) =>
        definition["component"]?.GetValue<string>() == "AudioPlayer" &&
        Dynamic(definition["url"]) &&
        (!definition.ContainsKey("description") || Dynamic(definition["description"]));

    private static bool Dynamic(JsonNode? value) => value switch
    {
        JsonValue => true,
        JsonObject binding => binding[EnvelopeKeys.Path] is JsonValue || binding[EnvelopeKeys.Call] is JsonValue,
        _ => false,
    };

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var stack = ContainerHelpers.Stack(Orientation.Vertical);
        var caption = new TextBlock();
        AudioPlayerRenderer.StyleCaption(caption);
        var player = NativePlayback.Create(audio: true);
        mount.Own(NativePlayback.Release(player));
        mount.BindMedia("url", definition["url"], value =>
            NativePlayback.SetSource(player, MountedComponent.Display(value), mount.ResolvePlayback));
        mount.BindProperty("description", definition["description"], value =>
        {
            var text = MountedComponent.Display(value);
            caption.Text = text;
            if (text.Length == 0) stack.Children.Remove(caption);
            else if (!stack.Children.Contains(caption)) stack.Children.Insert(0, caption);
        });
        stack.Children.Add(player);
        return stack;
    }
}