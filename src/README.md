# Native A2UI v0.8

On Windows x64 with .NET SDK 10.0.405 and the Windows SDK, run these
commands from this directory. The two app projects are unpackaged.
Use an isolated interactive desktop for the last two commands.

```powershell
dotnet build A2UI.slnx -c Release
dotnet test Tests/Contract.Tests -c Release
dotnet run --project Tests/WinUI.Tests -c Release
dotnet run --project Sample -c Release
```

The sample loads `Sample/Fixtures/form.jsonl`. Select Update to change Ada
to Lin. Edit Name, enter a synthetic PIN and select Save. Only the name
belongs in the recorded context. Add a second surface, reset, then reload
the form. Clear Record actions to reload without a sink. Close the window
to dispose the renderer.

## Host a surface

Reference A2UI.WinUI from a WinUI 3 app targeting
`net10.0-windows10.0.22621.0`. Initialize XamlControlsResources in the app.
The single A2UI.WinUI assembly includes the protocol, model and native controls.

```csharp
using A2UI.WinUI.Hosting;

// In the window constructor, after creating a StackPanel named panel:
var renderer = A2UIRouter.Create(DispatcherQueue);
renderer.SurfaceCreated += (_, host) => panel.Children.Add(host.RootElement);
Closed += (_, _) => renderer.Dispose();
renderer.Push(jsonl);
```

Keep one router per window. Track roots by surface ID and detach them on
SurfaceDeleted as in Sample/Program.cs. Call ResetAll to reuse the router.
Pass an IActionSink to receive scoped actions. No sink means no delivery.

Threading: create the router on the UI thread. Push is thread-safe: it
parses on the calling thread and applies on the UI thread. Dispose is safe
from any thread. On the UI thread it cleans up synchronously; off it, the
router stops accepting work immediately and surface cleanup completes
asynchronously on the UI thread. Work that cannot run, because the
dispatcher rejected it or the router was disposed first, is dropped and
counted through IA2UITelemetry.DispatchDropped; synchronous drops are also
logged as warnings. Shutdown-race drops (queued before Dispose, run after)
are counted only.

Diagnostics and telemetry are optional.
Pass `diagnostic: (level, message) => ...` to filter sanitized messages by
`A2UILogLevel` (Debug, Info, Warning or Error). The callback may run on a
background thread and must not throw.
GetSnapshot redacts secret model paths, not arbitrary component literals.
Never include credentials in definitions, identifiers or sample data.

A2UIRouter.Create gives the router its own MediaResolver, disposed with
the router. A2UIRouter.CreateWithResolver renders through a resolver you
own: the router never disposes it, so allow only trusted HTTPS hosts and
dispose it after the router. The default policy blocks remote URLs.
Image requests check resolved addresses. Native audio/video playback performs
its own DNS lookup, so the resolver can only check literal addresses for
those URLs. The Windows App SDK brings WebView2 transitively; the
renderer does not use it.

## Rehearse packages

Run `./Rehearse.ps1 -Revision <source-revision>` in a clean export.
The script builds and tests the export, packs A2UI.WinUI and its symbols,
then builds the sample against the local package in a fresh directory.
It does not publish or launch an app. Use the printed paths to inspect
the packages and run the consumer on an isolated desktop.
