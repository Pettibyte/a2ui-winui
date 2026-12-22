// Run only from the package proof script, outside both clean consumer directories.
using A2UI.WinUI.Hosting;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using System.Reflection;

internal sealed class PackageDriver : Application, IXamlMetadataProvider
{
    private readonly XamlControlsXamlMetaDataProvider _metadata = new();
    public IXamlType GetXamlType(Type type) => _metadata.GetXamlType(type);
    public IXamlType GetXamlType(string name) => _metadata.GetXamlType(name);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _metadata.GetXmlnsDefinitions();

    [STAThread]
    public static int Main()
    {
        Environment.ExitCode = 1;
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new PackageDriver();
        });
        return Environment.ExitCode;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var window = new Window();
        try
        {
            Resources.MergedDictionaries.Add(new XamlControlsResources());
            var panel = new StackPanel();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            panel.Loaded += (_, _) => ready.TrySetResult();
            window.Content = panel;
            window.Activate();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
            PartialCatalogTests.Run(panel);
            var assembly = typeof(Catalog).Assembly;
            var api = assembly.GetExportedTypes().SelectMany(type =>
                type.GetMembers(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public)
                    .Select(m => $"{type.FullName} {m}").Prepend(type.FullName!));
            File.WriteAllLines("api.txt", api.Order(StringComparer.Ordinal));
            Environment.ExitCode = 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); }
        finally { window.Close(); Exit(); }
    }
}
