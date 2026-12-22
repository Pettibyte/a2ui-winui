// Example: new Catalog("example", [Captions.Caption]). No router or catalog ID belongs here.
using A2UI.WinUI.Hosting;
using Microsoft.UI.Xaml.Controls;

namespace RendererSample.Controls;

/// <summary>Reusable native controls exported by a library outside the renderer.</summary>
public static class Captions
{
    /// <summary>Look up the declaration without creating a TextBlock.</summary>
    public static ComponentEntry Entry => ComponentEntry.From(Caption);

    public static ComponentImplementation Caption { get; } = new("Caption",
        ComponentSchema.Object(required: [Property.DynamicString("text")]), node =>
        {
            var label = new TextBlock();
            node.Props.Observe("text", value => label.Text = value?.ToString() ?? "");
            return label;
        });
}
