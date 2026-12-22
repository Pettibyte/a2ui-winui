using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using A2UI.WinUI.Actions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;

namespace RendererSample;

/// <summary>Run the unpackaged sample with dotnet run --project Sample.</summary>
internal sealed class Program : Application, IActionSink, IXamlMetadataProvider
{
    // Without App.xaml, the XAML compiler does not generate the provider for Fluent resources.
    private readonly XamlControlsXamlMetaDataProvider _metadata = new();

    // A host-owned catalog registered next to Basic. The catalogId is opaque; the
    // surface selects it by this exact string. Frame borrows child views through
    // ObserveChildren and Caption binds its text through the data model.
    private const string HostCatalogId = "sample-host";
    private static VersionOneHost BuildHostCatalog()
    {
        var caption = Controls.Captions.Caption;
        var frame = new ComponentImplementation("Frame",
            ComponentSchema.Object(required: [Property.Child("heading"), Property.ChildList("body")]), node =>
            {
                var panel = new StackPanel { Spacing = 8 };
                node.ObserveChildren(children =>
                {
                    panel.Children.Clear();
                    panel.Children.Add(children.Single("heading").View);
                    foreach (var child in children.List("body")) panel.Children.Add(child.View);
                });
                return panel;
            });
        var example = new Catalog(HostCatalogId, [caption, frame]);
        var combined = Catalog.Compose("sample-combined",
            [BasicComponents.Text, BasicComponents.Column, Controls.Captions.Entry, example.Components["Frame"]],
            [BasicFunctions.FormatNumber]);
        return new VersionOneHost { Catalogs = [BasicCatalog.V1, example, combined] };
    }

    public IXamlType GetXamlType(Type type) => _metadata.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _metadata.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _metadata.GetXmlnsDefinitions();

    private Window? _window;
    private TextBlock _output = null!;

    [STAThread]
    public static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new Program();
        });
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        _output = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var surfaces = new StackPanel();
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var page = new StackPanel { Padding = new Thickness(16), Spacing = 8 };
        page.Children.Add(commands);
        page.Children.Add(surfaces);
        page.Children.Add(_output);
        _window = new Window { Title = "A2UI Renderer Sample", Content = new ScrollViewer { Content = page } };
        var record = new CheckBox { Content = "Record actions", IsChecked = true };
        A2UIRouter CreateRouter(VersionOneHost? host = null)
        {
            var router = A2UIRouter.Create(_window.DispatcherQueue, record.IsChecked == true ? this : null);
            var mounted = new Dictionary<string, FrameworkElement>();
            router.EnableVersionOne(host ?? new VersionOneHost());
            router.VersionOneCreated += view =>
            {
                mounted.Add(view.SurfaceId, view.Root);
                surfaces.Children.Add(view.Root);
            };
            router.SurfaceCreated += (_, host) =>
            {
                mounted.Add(host.SurfaceId, host.RootElement);
                surfaces.Children.Add(host.RootElement);
            };
            router.SurfaceDeleted += (_, id) =>
            {
                if (mounted.Remove(id, out var root)) surfaces.Children.Remove(root);
            };
            return router;
        }

        var renderer = CreateRouter();
        void Load(string file) => renderer.Push(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)));
        void Reset()
        {
            renderer.ResetAll();
            _output.Text = string.Empty;
        }
        void Command(string label, Action run)
        {
            var button = new Button { Content = label };
            button.Click += (_, _) => run();
            commands.Children.Add(button);
        }

        Command("Form", () => Load("form.jsonl"));
        Command("Update", () => renderer.Push(
            """{"dataModelUpdate":{"surfaceId":"profile","contents":[{"key":"name","valueString":"Lin"}]}}"""));
        Command("Second surface", () => Load("second.jsonl"));
        Command("Reset", Reset);
        commands.Children.Add(record);
        Command("1.0 Text", () => Load("greeting.jsonl"));
        Command("Update Text", () => Load("greeting-update.jsonl"));
        Command("Delete Text", () => Load("greeting-delete.jsonl"));
        Command("Host catalog", () =>
        {
            renderer.Dispose();
            renderer = CreateRouter(BuildHostCatalog());
            _output.Text = string.Empty;
            Load("host-catalog.jsonl");
        });
        Command("Partial catalog", () =>
        {
            renderer.Dispose();
            var diagram = Catalog.FromJson(JsonNode.Parse("""
                {"catalogId":"diagrams","protocolVersion":"1.0","components":{"Diagram":{"type":"object",
                "properties":{"component":{"const":"Diagram"}},"required":["component"]}}}
                """)!.AsObject());
            var preview = Catalog.Compose("preview", [BasicComponents.Column, BasicComponents.Text, diagram.Components["Diagram"]]);
            renderer = CreateRouter(new VersionOneHost
            {
                Catalogs = [preview], PartialCatalogIds = [preview.Id],
                Fallbacks = new() { Error = info => new TextBlock { Text = $"Unavailable: {info.ComponentType}" } }
            });
            var root = new BasicShapes.ColumnProps { Children = CatalogChildren.Items("heading", "diagram") }.ToJson();
            root["id"] = "root";
            var heading = new BasicShapes.TextProps { Text = "Report" }.ToJson();
            heading["id"] = "heading";
            renderer.Push(new JsonObject
            {
                ["version"] = "1.0",
                ["createSurface"] = new JsonObject
                {
                    ["surfaceId"] = "preview", ["catalogId"] = preview.Id,
                    ["components"] = new JsonArray(root, heading,
                        new JsonObject { ["id"] = "diagram", ["component"] = "Diagram" }),
                },
            }.ToJsonString());
        });
        record.Click += (_, _) =>
        {
            renderer.Dispose();
            _output.Text = string.Empty;
            renderer = CreateRouter();
            Load("form.jsonl");
        };
        _window.Closed += (_, _) => renderer.Dispose();
        Load("form.jsonl");
        _window.Activate();
    }

    public void Raise(A2UIAction action) => _output.Text = A2UIActionEnvelope.Serialize(action);
}
