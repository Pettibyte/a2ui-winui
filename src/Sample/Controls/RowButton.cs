// Example: router.EnableVersionOne(new() { Catalogs = [RowButton.CreateCatalog()] });
using A2UI.WinUI.Hosting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json.Nodes;

namespace RendererSample.Controls;

/// <summary>One native button per row. The catalog contains no session or control instances.</summary>
public sealed class RowButton : Button
{
    /// <summary>Use this occurrence on the UI thread, not a lookup by the shared row definition ID.</summary>
    public ComponentNode Node { get; }

    private RowButton(ComponentNode node)
    {
        Node = node;
        node.Props.Observe("label", value => Content = value?.ToString());
        Click += Confirm;
        node.OnDispose(() => Click -= Confirm);
    }

    private async void Confirm(object sender, RoutedEventArgs args) => await ConfirmAsync();

    public ComponentDefinition? Describe() => Node.FindComponent(Node.ComponentId);
    /// <summary>Pass a per-search token and cancel it when input changes.</summary>
    public Task<ComponentActionResult> SearchAsync(string query, CancellationToken cancellation = default) =>
        Node.CallAgentAsync("search", new() { ["query"] = query }, cancellation);

    public bool Review() => Node.TrySetExtension("reviewed", true);
    public bool Retired => Node.Lifetime.IsCancellationRequested;
    public bool Rename(string name) => Node.Props.TryWrite("value", name);
    public Task<bool> ConfirmAsync() => Node.InvokeAsync("action");
    public Task<ComponentActionResult> SubmitAsync(JsonObject? metadata = null) =>
        Node.InvokeWithResultAsync("action", metadata);

    /// <summary>Send only the selected fields, not the row or its metadata.</summary>
    public bool TrySelect(string message)
    {
        var id = Node.Read("id");
        return id.Value is JsonValue key && Node.TryDispatchEvent("select",
            new() { ["id"] = key, ["index"] = Node.Index }, new() { ["extensions"] = new JsonObject { ["origin"] = "row" } }, message);
    }

    /// <summary>Send the selected command with a stable row ID, or no fields for a dismissal.</summary>
    public bool TrySendCommand(string name, string? rowId = null) =>
        Node.TryDispatchEvent(name, rowId == null ? null : new JsonObject { ["row_id"] = rowId });

    /// <summary>Bind a portable document. Row values arrive as resolved function arguments.</summary>
    public static Catalog CreateCatalog(Action<RowButton>? mounted = null)
    {
        var document = JsonNode.Parse("""
            {"catalogId":"rows","protocolVersion":"1.0","components":{
              "Rows":{"type":"object","properties":{"component":{"const":"Rows"},
                "body":{"$ref":"common_types.json#/$defs/ChildList"}},"required":["component","body"]},
              "RowButton":{"type":"object","allOf":[{"$ref":"common_types.json#/$defs/Checkable"}],"properties":{"component":{"const":"RowButton"},
                "label":{"$ref":"common_types.json#/$defs/DynamicString"},
                "value":{"$ref":"common_types.json#/$defs/DataBinding"},
                "action":{"$ref":"common_types.json#/$defs/Action"}},"required":["component","label","value","action"]}},
             "functions":{
              "rowLabel":{"type":"object","returnType":"string","properties":{"@call":{"const":"rowLabel"},
                "args":{"type":"object","properties":{"name":{"$ref":"common_types.json#/$defs/DynamicString"},
                  "index":{"$ref":"common_types.json#/$defs/DynamicNumber"}},"required":["name","index"]}},
                "required":["@call","args"]},
              "confirm":{"type":"object","returnType":"boolean","requiresUserActivation":true,
                "allowedCallers":"rendererOnly","properties":{"@call":{"const":"confirm"}},"required":["@call"]}}}
            """)!.AsObject();
        var catalog = Catalog.FromJson(document);
        return catalog.WithComponent(catalog.Components["Rows"].Name, node =>
        {
            var stack = new StackPanel();
            node.ObserveChildren(children =>
            {
                stack.Children.Clear();
                foreach (var child in children.List("body")) stack.Children.Add(child.View);
            });
            return stack;
        }).WithComponent("RowButton", node =>
        {
            var button = new RowButton(node);
            mounted?.Invoke(button);
            return button;
        }).WithFunction("rowLabel", args => $"{args["index"]}: {args["name"]}")
          .WithFunction("confirm", _ => true);
    }
}
