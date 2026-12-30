// A2UI_LIST_PROTOTYPE=1. Isolated row-lifetime experiment for a bounded vertical List.
// The source holds stable model paths for simple Text rows only. It bypasses graph
// resolution and cannot establish offscreen RPC, editing or custom factory semantics.
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

internal static class ListPrototype
{
    private sealed class Rows(VersionedSurface surface) : IElementFactory, IDisposable
    {
        private readonly JsonObject _definition = new()
        {
            ["id"] = "text", ["component"] = "Text", ["text"] = new JsonObject { ["@path"] = "label" }
        };
        private readonly Stack<Border> _pool = new();
        private readonly Dictionary<Border, MountedComponent> _live = new();
        internal int Live => _live.Count;
        internal int Created { get; private set; }

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var host = _pool.TryPop(out var reused) ? reused : new Border();
            var scope = new BindingScope((string)args.Data);
            var row = new MountedComponent("text", surface.Context, scope, surface.Catalog, surface.Session)
            {
                Definition = _definition
            };
            row.View = A2UI.WinUI.Rendering.Renderers.Text.Factory.Create(_definition, row);
            row.Activate();
            host.Child = row.View;
            _live.Add(host, row);
            Created++;
            return host;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            var host = (Border)args.Element;
            if (!_live.Remove(host, out var row)) return;
            host.Child = null;
            row.Dispose();
            _pool.Push(host);
        }

        public void Dispose()
        {
            foreach (var (host, row) in _live)
            {
                host.Child = null;
                row.Dispose();
            }
            _live.Clear();
            _pool.Clear();
        }
    }

    private static async Task LayoutAsync(FrameworkElement view)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int frames = 0;
        void OnFrame(object? sender, object args)
        {
            if (++frames >= 3) done.TrySetResult();
        }
        CompositionTarget.Rendering += OnFrame;
        try { await done.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { CompositionTarget.Rendering -= OnFrame; }
        view.UpdateLayout();
    }

    internal static async Task RunAsync(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new());
        var items = new JsonArray();
        for (int i = 0; i < 9999; i++) items.Add(new JsonObject { ["label"] = $"Row {i}" });
        using var surface = new VersionedSurface(router.Catalog!, new JsonObject
        {
            ["surfaceId"] = "prototype", ["catalogId"] = BasicCatalog.V1.Id,
            ["dataModel"] = new JsonObject { ["items"] = items }
        }, router.Session);
        using var factory = new Rows(surface);
        var budget = new ResolverBudget(router.Limits.MaxNodes);
        budget.TryAcquire(); // List root
        var paths = new ObservableCollection<string>();
        var timer = Stopwatch.StartNew();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < items.Count && budget.TryAcquire(); i++) paths.Add($"/items/{i}");
        var list = ListRenderer.CreateList(Orientation.Vertical, 6, paths, factory, null);
        var repeater = (ItemsRepeater)list.Content;
        list.Width = 640;
        list.Height = 480;
        panel.Children.Add(list);
        string? Label(int i) => (repeater.TryGetElement(i) as Border)?.Child is TextBlock block ? block.Text : null;
        var failures = new List<string>();
        void Observe(string step, bool ok)
        {
            Console.WriteLine($"list prototype {step} ok={ok} live={factory.Live} created={factory.Created} watches={surface.Data.SubscriptionCount}");
            if (!ok) failures.Add(step);
        }

        try
        {
            await LayoutAsync(list);
            Console.WriteLine($"prototype logical={budget.Count} layout_ms={timer.Elapsed.TotalMilliseconds:F1} ui_alloc_bytes={GC.GetAllocatedBytesForCurrentThread() - bytes}");
            Observe("initial", budget.Count == 10000 && Label(0) == "Row 0" && factory.Live < paths.Count);
            timer.Restart();
            list.ChangeView(null, list.ScrollableHeight, null, true);
            await LayoutAsync(list);
            Observe("away", Label(0) == null && Label(9998) == "Row 9998");
            surface.Data.Write("/items/0/label", "Changed");
            list.ChangeView(null, 0, null, true);
            await LayoutAsync(list);
            Observe("return", Label(0) == "Changed" && Label(1) == "Row 1");
            Console.WriteLine($"prototype roundtrip_ms={timer.Elapsed.TotalMilliseconds:F1}");

            // Isolate collection mutation from logical admission in the large fixture.
            var small = new ObservableCollection<string>(paths.Take(3));
            repeater.ItemsSource = small;
            await LayoutAsync(list);
            Observe("three", factory.Live == 3 && Label(2) == "Row 2");
            small.RemoveAt(1);
            small.RemoveAt(1);
            await LayoutAsync(list);
            Observe("one", factory.Live == 1 && Label(0) == "Changed" && Label(1) == null);
            small.Add(paths[2]);
            small.Insert(1, paths[1]);
            small.Move(2, 0);
            await LayoutAsync(list);
            Observe("reorder", factory.Live == 3 && Label(0) == "Row 2" && Label(2) == "Row 1");
        }
        finally
        {
            repeater.ItemsSource = null;
            panel.Children.Remove(list);
            factory.Dispose();
            budget.Dispose();
            Observe("teardown", surface.Data.SubscriptionCount == 0);
        }
        if (failures.Count != 0)
            throw new InvalidOperationException("List prototype failed at " + string.Join(", ", failures));
    }
}
