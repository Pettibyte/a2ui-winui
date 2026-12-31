# Host a form in a WinUI 3 application

This example displays a name twice. Edit the field to change the greeting.
Select **Save** to record a local event. Nothing leaves the process. You do
not need a Gateway, a web server or a copy of the upstream repository.

## Prepare the project

Start with a working C# WinUI 3 desktop app on Windows x64. This example
uses the Windows SDK, .NET 10, `net10.0-windows10.0.22621.0` and Windows App SDK
2.7.0. Keep the template's `XamlControlsResources` in `App.xaml`.

Use the **A2UI.WinUI** preview package from a trusted feed. This guide uses
`A2UI.WinUI.0.8.0-preview.1.nupkg` built from this source tree. The package
version is not the protocol version. The router accepts v0.8 by default.
The example calls `EnableVersionOne` to add v1.0 support.

1. If you received a local package, add its folder to **Package Sources**
   in Visual Studio's NuGet Package Manager settings. Keep a source for
   the Windows App SDK and other dependencies enabled.
2. In your application project, add this reference inside an `ItemGroup`
   and restore NuGet packages:

   ```xml
   <PackageReference Include="A2UI.WinUI" Version="[0.8.0-preview.1]" />
   ```

The package includes the JSON Schema libraries. You do not need their
source, a code generator or the sample project. If you have only the
renderer source, use the [source project alternative](#use-a-source-project-instead).
Do not reference both the package and the project.

## Mount the form

In `MainWindow.xaml`, keep the `Window` element and its `x:Class`. Replace
its child with this panel:

```xml
<StackPanel x:Name="Surfaces" />
```

In `MainWindow.xaml.cs`, add these imports above your project's namespace.
Replace the window class inside that namespace. Keep the app's existing
code that creates and activates the window.

Create the router on the window's UI thread. The app adds each root to
the panel and removes it when the router deletes the surface. The local
peer counts Save events without receiving the name.

```csharp
using System.Collections.Generic;
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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
            AgentRouting = AgentRoutingMode.ExplicitOnly,
            AllowDisclosure = (message, metadata) =>
                metadata is null &&
                message["action"] is JsonObject { Count: 5 } action &&
                (string?)action["surfaceId"] == "form" &&
                (string?)action["sourceComponentId"] == "save" &&
                (string?)action["name"] == "saveName" &&
                action["timestamp"] is JsonValue &&
                action["context"] is JsonObject { Count: 0 }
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

        ShowForm();
    }

    private void ShowForm()
    {
        var catalogId = BasicCatalog.V1.Id;
        var root = new BasicShapes.ColumnProps
        {
            Children = CatalogChildren.Items("name", "hello", "save")
        }.ToJson();
        var field = new BasicShapes.TextFieldProps
        {
            Label = "Name",
            Value = CatalogValue<string>.Path("/name")
        }.ToJson();
        var format = new BasicShapes.FormatStringArgs { Value = "Hello ${/name}" };
        var greeting = new BasicShapes.TextProps
        {
            Text = CatalogValue<string>.Call(format.ToJson())
        }.ToJson();
        var save = new BasicShapes.ButtonProps
        {
            Child = "caption",
            Action = new JsonObject
            {
                ["event"] = new JsonObject { ["name"] = "saveName" }
            }
        }.ToJson();
        var caption = new BasicShapes.TextProps { Text = "Save" }.ToJson();

        var form = new JsonObject
        {
            ["surfaceId"] = "form",
            ["catalogId"] = catalogId,
            ["dataModel"] = new JsonObject { ["name"] = "Ada" },
            ["components"] = new JsonArray(
                Component("root", root), Component("name", field),
                Component("hello", greeting), Component("save", save),
                Component("caption", caption))
        };
        router.Push(new JsonObject { ["version"] = "1.0", ["createSurface"] = form }.ToJsonString());
    }

    private static JsonObject Component(string id, JsonObject props)
    {
        props["id"] = id;
        return props;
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
design. Save does not persist the form. A real peer needs a policy for the
entire message, including optional fields and metadata. Do not forward
this example's messages to a server.

## Follow the data and the action

The C# compiler checks required members and types in `BasicShapes`.
The renderer still validates the JSON, including raw action objects.
`ToJson()` creates a fresh JSON object. The `Component` helper adds its ID.
For example, the greeting becomes this entry in the `components` array:

```json
{
  "id": "hello",
  "component": "Text",
  "text": {
    "@call": "formatString",
    "args": { "value": "Hello ${/name}" }
  }
}
```

The field writes directly to `/name`. The greeting reads the same path
through Basic's local `formatString` function. Keep `"Hello ${/name}"` as
a plain C# string. The renderer interprets the expression, not C#.

A producer can send the same JSON without using C# types. Pass one complete
message per line to `Push`. Use `createSurface` to send the initial components
as above, or send them later in `updateComponents`. The host validates both.

The Save button raises an event, not a function call. `AllowDisclosure`
approves the event before `TrySend` runs. Omit the peer for display and
editing without event delivery. A connected host defaults to protocol
fallback for unresolved calls. This example sets `ExplicitOnly` and declares
no remote functions. See [connected host policies](../../src/README.md#connect-a-recording-peer).

## Update and remove a surface

To test a producer update, add this line at the end of `ShowForm` and rerun.
The field and greeting must both start with Lin. No save event should appear.

```csharp
router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"form","path":"/name","value":"Lin"}}""");
```

For a second form, push a fresh creation message with a different `surfaceId`.
Component IDs can repeat across surfaces. The example policy still accepts
only the first form. Delete just that form with:

```csharp
router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"form"}}""");
```

Use `router.ResetAll()` to clear all surfaces within the same session. Dispose the
router when the window closes or the authenticated connection changes.
To display v0.8 alongside v1.0, also subscribe to `SurfaceCreated` and
add `host.RootElement` to both the roots dictionary and the panel. Use a
distinct surface ID for each live surface across both versions. Without
`EnableVersionOne`, use only v0.8.

## Add a native control to the form

To replace the greeting with a larger label, add this method to `MainWindow`.
The renderer supplies a `ComponentNode` for each occurrence. Return a fresh
view each time and observe the resolved text instead of parsing `@call`.

```csharp
private static FrameworkElement BuildCaption(ComponentNode node)
{
    var label = new TextBlock { Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] };
    node.Props.Observe("text", value => label.Text = value?.ToString() ?? "");
    return label;
}
```

In `ShowForm`, replace `var catalogId = BasicCatalog.V1.Id;` with this code:

```csharp
var captions = new Catalog("captions",
    [new ComponentImplementation("Caption",
        ComponentSchema.Object(required: [Property.DynamicString("text")]),
        BuildCaption)]);

var formCatalog = Catalog.Compose("name-form",
    [BasicComponents.Column, BasicComponents.TextField, BasicComponents.Button,
     BasicComponents.Text, captions.Components["Caption"]],
    [BasicFunctions.FormatString]);
router.AddCatalog(formCatalog);
var catalogId = formCatalog.Id;
```

Replace the `var greeting = new BasicShapes.TextProps ...` declaration with:

```csharp
var greeting = new JsonObject { ["component"] = "Caption", ["text"] = format.ToJson() };
```

Run the app again. The larger greeting still follows the name field.
The button still uses Basic Text for its caption. The form needs only
`name-form` because it includes every component and function the form uses.

Register a catalog once, before creating surfaces that use it. If you call
`ShowForm` more than once, move registration to the constructor. `AddCatalog`
also makes a compatible catalog available to existing v1.0 surfaces for their
next component update; incompatible versions remain isolated. Alternatively,
pass `Catalogs` to `VersionOneHost` at startup. An explicit list replaces the
Basic default. Include `BasicCatalog.V1` if other surfaces use its ID.

Use `Compose` to combine entries from different sources. Start with
`Derive` or `Select` to keep most of an existing catalog. See
[registration and selection examples](../../src/README.md#register-host-catalogs).

## Import a catalog instead of defining it in C#

A catalog document describes components and functions, not executable code.
To try an import, export the `captions` catalog above. Insert these lines
before `Catalog.Compose`:

```csharp
var document = captions.ToJson();
var imported = Catalog.FromJson(document).WithComponent("Caption", BuildCaption);
```

In `Compose`, replace `captions.Components["Caption"]` with
`imported.Components["Caption"]`. Expect the same live greeting. For a
partner catalog, supply its local JSON object instead of the export.
Use `WithFunction` to bind a declared function. A catalog ID never triggers
a download.

By default, registration requires a builder for each declared component.
To preview an incomplete catalog, put its ID in `PartialCatalogIds` on the
host and register the catalog itself. The host still validates declared
components. Unknown types require a separate `AllowUnknownComponents`
opt-in and relaxed validation. See the sample's **Partial catalog** command.

For IDE completion in your own catalog, [generate C# types](../../src/README.md#author-typed-component-properties-and-calls).
Generation is optional. Neither generation nor partial rendering bypasses
[JSON Schema compatibility limits](README.md#json-schema-compatibility).

## Load remote media

The form above uses no remote images, so the default media policy works.
Unlike the Web, SwiftUI and Flutter renderers, WinUI blocks every remote media
URL until the application approves its hosts. The app owns that decision.
Add `using A2UI.WinUI.Rendering;` and pass exact host names from trusted
application configuration to `Create`:

```csharp
router = A2UIRouter.Create(DispatcherQueue, mediaPolicy: new MediaPolicy
{
    AllowedHosts = ["images.example.com"]
});
```

The router copies the host list when it is created. The renderer matches
host names without regard to case. Approval covers all HTTPS ports on that
host, but not subdomains. Do not include schemes, ports, paths or wildcards.
Never build this list from a surface, agent output or remote document.

For an image at `https://images.example.com/photo.png`, a blocked host
renders nothing and leaves no request. Pass `diagnostic` to `Create` to see
the reason, such as `MediaHostNotAllowed`. Warnings do not include the URL.
WinUI rejects image redirects, so use direct image URLs. The resolver
limits remote images to 8 MiB and inline images to 2 MiB. It identifies
itself with a default `User-Agent`, so hosts that reject UA-less requests,
such as the NWS API, still serve images. See
[media authorization](../../src/README.md#authorize-remote-media).

If your app accepts requests to any HTTPS host, choose `AnyPublicHttps`
instead. The app owner accepts the risk of tracking and data disclosed in
URLs. This option also applies to audio and video. Windows resolves their
hosts separately, so a playback host can still reach a private network.

```csharp
using var media = new MediaResolver(MediaPolicy.AnyPublicHttps);
router = A2UIRouter.CreateWithResolver(DispatcherQueue, media);
```

Dispose the router before the resolver. With `Create`, the router owns the
resolver. The default remains an empty host list. WinUI keeps DNS pinning,
the address check, the redirect refusal and the image byte limits under both
policies.

For the shared media, navigation and embed URL contexts, use
`A2UIRouter.CreateWithPolicy` with `PermissiveUrlSecurityPolicy` or
`AllowlistUrlSecurityPolicy`. The policy is applied to final bound values and
to `openUrl`. The default [navigation callback](data-and-actions.md) now
accepts `mailto:` and `tel:` in addition to HTTP(S). Host lists do not
restrict these two schemes. Blocked component URLs produce local `URL_BLOCKED` warnings
through `VersionOneHost.Warning`, never a peer warning message. Native media
keeps the additional Windows safety checks described above. See
[specs/conformance-urlsecurity.md](../../specs/conformance-urlsecurity.md).

### Mark third-party URL properties

A trusted host can classify an unmarked property without editing the catalog.
The map uses the exact catalog ID, component type, and top-level property name.

```csharp
var tileUrl = new Dictionary<string, UrlContext?>
{
    ["tileUrl"] = UrlContext.Media
};
var mapTile = new Dictionary<string, IReadOnlyDictionary<string, UrlContext?>>
{
    ["MapTile"] = tileUrl
};
var catalogs = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>
{
    ["https://maps.example/catalog.json"] = mapTile
};
var policy = AllowlistUrlSecurityPolicy.WithUrlProperties(
    urlProperties: catalogs,
    media: new[] { "tiles.example" });
router = A2UIRouter.CreateWithPolicy(DispatcherQueue, policy);
```

Non-`none` values replace the top-level catalog context. `null` and `None` do
not clear an existing mark. Arrays and objects pass the host context to
unmarked descendants. Explicit nested annotations remain in force.

WinUI rejects invalid keys and unsupported targets during policy creation or
catalog registration. Overrides for a catalog that is not registered yet
remain valid for `AddCatalog`. Filtering happens after binding resolution and
before `ComponentProps` receives a value. Native media and navigation checks
remain unchanged. See the [URL property contract](../../specs/urlProperties-api.md).

## Use a source project instead

Reference `src/A2UI.WinUI.csproj` from your
application, not the sample or Companion executable. Follow
[Build from source](../../src/README.md#build-from-source)
first. This path requires the pinned `json-everything` checkout beside the
repository or an absolute `JsonEverythingRoot` pointing to that checkout.
For a different layout, set the variable before starting the build or IDE.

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

Select **Host catalog** to see Names, Ada and Lin. Select **Partial catalog**
to see Report and Unavailable: Diagram. These commands belong to the
standalone sample, not the form you built above.

## If the example does not work

- **Package not found:** confirm your feed contains the preview build.
  This guide does not assume it is published on NuGet.org. If you have
  a checkout, you can [build a local package](conformance.md#package-rehearsal).
- **No form:** subscribe to `VersionOneCreated` before the first `Push`.
  Each JSON object must occupy one line. Look for the exact version string
  and a component with `"id": "root"`.
- **No remote image:** approve its host in `MediaPolicy.AllowedHosts`
  before creating the router. Check the log reason from the `diagnostic`
  callback. Inline `data:` images still load under the byte limit.
- **No event:** check the Debug output, the source ID and both host
  callbacks. Omitting the peer permits local rendering but disables delivery.
- **Need diagnostics:** set `VersionOneHost.Diagnostic` to inspect the
  operation and reason, such as `DisclosureDenied`. For router logging,
  pass `diagnostic: (level, message) => ...` to `A2UIRouter.Create`. Keep
  callbacks thread-safe and nonblocking. Do not throw, call back into the
  router or log raw messages. Use synthetic data while debugging.

See [data and actions](data-and-actions.md) for disclosure rules and
[architecture](architecture.md) for threading and resource lifetimes.
