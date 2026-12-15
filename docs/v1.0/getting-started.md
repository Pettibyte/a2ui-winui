# Host a form in a WinUI 3 application

This example displays a name twice. Edit the field to change the greeting.
Select **Save** to record a local event. Nothing leaves the process. You do
not need a Gateway, a web server or a copy of the upstream repository.

## Prepare the project

Use Windows x64, the Windows SDK, .NET 10 and a WinUI 3 desktop application
targeting `net10.0-windows10.0.22621.0`. Keep the template's
`XamlControlsResources` in `App.xaml`. In your application project, add a
project reference to `src/A2UI.WinUI.csproj`.
Select the library, not the sample or Companion executable.

For a build check before editing your app, run these commands from the
repository root in a development checkout with the standalone library:

```powershell
Push-Location src
try {
    dotnet build A2UI.slnx -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Renderer build failed' }
    dotnet test Tests/Contract.Tests -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Contract tests failed' }
} finally {
    Pop-Location
}
```

For an interactive check on your own isolated desktop, run
`dotnet run --project Sample -c Release` from the renderer directory.
Select **1.0 Text**, **Update Text**, then **Delete Text**. The greeting
changes from Ada to Lin and disappears. The separate v0.8 form stays open.
Close the sample before continuing.

## Mount the form

In `MainWindow.xaml`, replace the window's child with this panel:

```xml
<StackPanel x:Name="Surfaces" />
```

In `MainWindow.xaml.cs`, keep your project's namespace. Add the imports
below and replace the window class. The local peer accepts one event shape
and counts it. It does not save the name or implement a network transport.

```csharp
using System.Collections.Generic;
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using Microsoft.UI.Xaml;

public sealed partial class MainWindow : Window
{
    private readonly A2UIRouter router;

    public MainWindow()
    {
        InitializeComponent();
        var roots = new Dictionary<string, FrameworkElement>();
        router = A2UIRouter.Create(DispatcherQueue);
        router.EnableVersionOne(new VersionOneHost
        {
            Peer = new LocalCounter(),
            AllowDisclosure = (message, metadata) =>
                metadata is null &&
                message["action"]?["surfaceId"]?.ToString() == "form" &&
                message["action"]?["sourceComponentId"]?.ToString() == "save" &&
                message["action"]?["name"]?.ToString() == "saveName" &&
                message["action"]?["context"] is JsonObject { Count: 0 }
        });
        router.VersionOneCreated += view =>
        {
            roots.Add(view.SurfaceId, view.Root);
            Surfaces.Children.Add(view.Root);
        };
        router.SurfaceDeleted += (_, id) =>
        {
            if (roots.Remove(id, out var root)) Surfaces.Children.Remove(root);
        };
        Closed += (_, _) => router.Dispose();

        router.Push("""
            {"version":"1.0","createSurface":{"surfaceId":"form","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","dataModel":{"name":"Ada"}}}
            {"version":"1.0","updateComponents":{"surfaceId":"form","components":[{"id":"root","component":"Column","children":["name","hello","save"]},{"id":"name","component":"TextField","label":"Name","value":{"@path":"/name"}},{"id":"hello","component":"Text","text":{"@call":"formatString","args":{"value":"Hello ${/name}"}}},{"id":"save","component":"Button","child":"caption","action":{"event":{"name":"saveName"}}},{"id":"caption","component":"Text","text":"Save"}]}}
            """);
    }

    private sealed class LocalCounter : IVersionOnePeer
    {
        private int count;
        public bool TrySend(JsonObject envelope, JsonObject? metadata)
        {
            System.Diagnostics.Debug.WriteLine($"Save event {++count}");
            return true;
        }
    }
}
```

Run the app in Debug with the debugger attached. Expect **Hello Ada**.
Enter **Lin** and select **Save** once. Expect **Hello Lin** and one
`Save event 1` in the debug output. The event has an empty context by
design. A real peer needs a policy for the entire message, including optional
fields and metadata. Do not forward this example's messages to a server.

## Update and remove a surface

To test a producer update, add this line after the first `Push` and rerun.
The field and greeting must both start with Lin. No save event should appear.

```csharp
router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"form","path":"/name","value":"Lin"}}""");
```

For a second form, send both original lines with a different `surfaceId`.
Component IDs can repeat across surfaces. The example policy still accepts
only the first form. Delete just that form with:

```csharp
router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"form"}}""");
```

Use `ResetAll()` to clear all surfaces within the same session. Dispose the
router when the window closes or the authenticated connection changes.
To display v0.8 alongside v1.0, also subscribe to `SurfaceCreated` and
mount `host.RootElement`. Without `EnableVersionOne`, use only v0.8.

## If the example does not work

- **No form:** check that the event handlers run before the first push.
  Each JSON object must occupy one line. Look for the exact version string
  and a component named `root`.
- **No event:** check the Debug output, the source ID and both host
  callbacks. Omitting the peer permits local rendering but disables delivery.
- **Need diagnostics:** pass `diagnostic: (level, message) => ...` to
  `Create`. The callback can run off the UI thread. Do not throw from it
  or log raw messages. Use synthetic data while debugging.

See [data and actions](data-and-actions.md) for disclosure rules and
[architecture](architecture.md) for threading and resource lifetimes.
