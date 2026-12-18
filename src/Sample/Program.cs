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
        _window = new Window { Title = "A2UI 0.8 and 1.0 Text", Content = new ScrollViewer { Content = page } };
        var record = new CheckBox { Content = "Record actions", IsChecked = true };
        A2UIRouter CreateRouter()
        {
            var router = A2UIRouter.Create(_window.DispatcherQueue, record.IsChecked == true ? this : null);
            var mounted = new Dictionary<string, FrameworkElement>();
            router.EnableVersionOne(new VersionOneHost());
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
