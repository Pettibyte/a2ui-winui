using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

internal static class FallbackTests
{
    private const string Catalog = "https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json";

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string Wire(string json) => json.Replace("CATALOG", Catalog);

    [CardTest("Fallbacks")]
    internal static Task RunAsync(StackPanel panel)
    {
        RootPending(panel);
        EmptyArrayRejected(panel);
        ChildPending(panel);
        ListPending(panel);
        ErrorPayloads(panel);
        NullAndThrowingBuilders(panel);
        UnknownThenResolved(panel);
        VisibleFallbackRollback(panel);
        panel.Children.Clear();
        return Task.CompletedTask;
    }

    private static void RootPending(StackPanel panel)
    {
        var infos = new List<PendingInfo>();
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            Fallbacks = new()
            {
                Pending = info =>
                {
                    infos.Add(info);
                    return new TextBlock { Text = "pending:" + info.ComponentId };
                },
            },
        });
        VersionedSurface? surface = null;
        router.VersionedCreated += current =>
        {
            surface = current;
            panel.Children.Add(current.Root);
        };
        try
        {
            router.Push(Wire("""{"version":"1.0","createSurface":{"surfaceId":"root-pending","catalogId":"CATALOG"}}"""));
            Check(surface?.Tree?.Pending == true, "root did not mount as pending");
            var mounted = surface ?? throw new InvalidOperationException("root surface was not created");
            var info = infos.Single();
            Check(info.ComponentId == "root" && info.ParentType == null && info.ParentComponentType == null &&
                info.SurfaceId == "root-pending", "root pending payload");
            Check(((Border)mounted.Root).Child is TextBlock { Text: "pending:root" }, "root pending view");

            router.Push(Wire("""{"version":"1.0","updateComponents":{"surfaceId":"root-pending","components":[{"id":"root","component":"Text","text":"Ready"}]}}"""));
            Check(mounted.Tree?.Pending == false && ((Border)mounted.Root).Child is TextBlock { Text: "Ready" },
                "root pending was not replaced");
            Check(infos.Count == 1, "root pending builder ran more than once");
        }
        finally
        {
            router.ResetAll();
            panel.Children.Clear();
        }
    }

    private static void EmptyArrayRejected(StackPanel panel)
    {
        var created = false;
        var rejected = new List<string>();
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            Fallbacks = new() { Pending = _ => new TextBlock { Text = "pending" } },
        });
        router.VersionedCreated += _ => created = true;
        router.Rejected += fault => rejected.Add(fault.Code);
        router.Push(Wire("""{"version":"1.0","createSurface":{"surfaceId":"empty-array","catalogId":"CATALOG","components":[]}}"""));
        Check(!created && rejected.SequenceEqual(["VALIDATION_FAILED"]),
            "an explicitly empty components array must remain invalid");
    }

    private static void ChildPending(StackPanel panel)
    {
        foreach (var container in new[] { "Column", "Row" })
        {
            var infos = new List<PendingInfo>();
            using var router = A2UIRouter.Create(panel.DispatcherQueue);
            router.EnableVersionOne(new()
            {
                Fallbacks = new()
                {
                    Pending = info =>
                    {
                        infos.Add(info);
                        return new TextBlock { Text = "pending:" + info.ComponentId };
                    },
                },
            });
            VersionedSurface? surface = null;
            router.VersionedCreated += current =>
            {
                surface = current;
                panel.Children.Add(current.Root);
            };
            try
            {
                router.Push(Wire("""{"version":"1.0","createSurface":{"surfaceId":"child-pending","catalogId":"CATALOG","components":[{"id":"root","component":"CONTAINER","children":["after","late"]},{"id":"after","component":"Text","text":"After"}]}}""").Replace("CONTAINER", container));
                panel.UpdateLayout();
                var root = surface!.Tree!;
                var grid = (Grid)root.View;
                Check(grid.Children.Count == 2 && grid.Children[1] is TextBlock { Text: "pending:late" },
                    "pending child did not occupy its slot");
                var after = grid.Children[0];
                var info = infos.Single();
                Check(info.ComponentId == "late" && info.ParentType == container && info.ParentComponentType == container,
                    "child pending payload");

                router.Push(Wire("""{"version":"1.0","updateComponents":{"surfaceId":"child-pending","components":[{"id":"late","component":"Text","text":"Late"}]}}"""));
                panel.UpdateLayout();
                Check(surface.Tree == root && grid.Children[1] is TextBlock { Text: "Late" } &&
                    ReferenceEquals(grid.Children[0], after) && root.Children[1].View is TextBlock { Text: "Late" } &&
                    (container == "Column" ? Grid.GetRow((FrameworkElement)grid.Children[1]) == 1 : Grid.GetColumn((FrameworkElement)grid.Children[1]) == 1),
                    "visible fallback was not replaced in place with its slot layout");
                Check(infos.Count == 1 && !root.Children[1].Pending, "late fill rebuilt or retained pending state");
            }
            finally
            {
                router.ResetAll();
                panel.Children.Clear();
            }
        }
    }

    private static void ListPending(StackPanel panel)
    {
        var infos = new List<PendingInfo>();
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            Fallbacks = new()
            {
                Pending = info =>
                {
                    infos.Add(info);
                    return new TextBlock { Text = "pending:" + info.ComponentId };
                },
            },
        });
        VersionedSurface? surface = null;
        router.VersionedCreated += current =>
        {
            surface = current;
            panel.Children.Add(current.Root);
        };
        try
        {
            router.Push(Wire("""{"version":"1.0","createSurface":{"surfaceId":"list-pending","catalogId":"CATALOG","components":[{"id":"root","component":"List","children":["late","after"]},{"id":"after","component":"Text","text":"After"}]}}"""));
            panel.UpdateLayout();
            var root = surface!.Tree!;
            var rows = (StackPanel)((ScrollViewer)root.View).Content;
            Check(rows.Children.Count == 2 && rows.Children[0] is TextBlock { Text: "pending:late" },
                "list pending did not occupy its item");
            var after = rows.Children[1];
            router.Push(Wire("""{"version":"1.0","updateComponents":{"surfaceId":"list-pending","components":[{"id":"late","component":"Text","text":"Late"}]}}"""));
            panel.UpdateLayout();
            Check(surface.Tree == root && rows.Children[0] is TextBlock { Text: "Late" } &&
                ReferenceEquals(rows.Children[1], after) && infos.Count == 1,
                "list fallback was not replaced in place");
        }
        finally
        {
            router.ResetAll();
            panel.Children.Clear();
        }
    }

    private static void ErrorPayloads(StackPanel panel)
    {
        var unknown = new List<ErrorInfo>();
        using (var router = A2UIRouter.Create(panel.DispatcherQueue))
        {
            router.EnableVersionOne(new()
            {
                ShowInitialFallbacks = true,
                Fallbacks = new()
                {
                    Error = info =>
                    {
                        unknown.Add(info);
                        return new TextBlock { Text = "unknown" };
                    },
                },
            });
            VersionedSurface? surface = null;
            router.VersionedCreated += current =>
            {
                surface = current;
                panel.Children.Add(current.Root);
            };
            try
            {
                router.Push(Wire("""{"version":"1.0","createSurface":{"surfaceId":"unknown-root","catalogId":"CATALOG","components":[{"id":"root","component":"Future"}]}}"""));
                var info = unknown.Single();
                Check(info.ComponentId == "root" && info.ParentComponentType == null &&
                    info.Error.Type == "unknown-type" && info.Error.ComponentType == "Future" &&
                    info.Reason == FallbackReason.UnknownType, "unknown root payload");
                Check(((Border)surface!.Root).Child is TextBlock { Text: "unknown" }, "unknown root fallback view");
            }
            finally
            {
                router.ResetAll();
                panel.Children.Clear();
            }
        }

        var cyclic = new List<ErrorInfo>();
        using (var router = A2UIRouter.Create(panel.DispatcherQueue))
        {
            router.EnableVersionOne(new()
            {
                ShowInitialFallbacks = true,
                Fallbacks = new()
                {
                    Error = info =>
                    {
                        cyclic.Add(info);
                        return new TextBlock { Text = "cyclic" };
                    },
                },
            });
            VersionedSurface? surface = null;
            router.VersionedCreated += current =>
            {
                surface = current;
                panel.Children.Add(current.Root);
            };
            try
            {
                router.Push(Wire("""{"version":"1.0","createSurface":{"surfaceId":"cyclic-root","catalogId":"CATALOG","components":[{"id":"root","component":"Column","children":["root"]}]}}"""));
                var info = cyclic.Single();
                Check(info.ComponentId == "root" && info.ParentComponentType == "Column" &&
                    info.Error.Type == "cyclic" && info.Error.ComponentType == null &&
                    info.Reason == FallbackReason.Cyclic, "cyclic payload");
                Check(surface!.Tree!.View is Grid grid && grid.Children.Single() is TextBlock { Text: "cyclic" },
                    "cyclic fallback view");
            }
            finally
            {
                router.ResetAll();
                panel.Children.Clear();
            }
        }
    }

    private static void UnknownThenResolved(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            AllowUnknownComponents = true,
            Fallbacks = new()
            {
                Pending = _ => null,
                Error = _ => new TextBlock { Text = "error" },
            },
        });
        VersionedSurface? surface = null;
        router.VersionedCreated += current =>
        {
            surface = current;
            panel.Children.Add(current.Root);
        };
        try
        {
            router.Push(Wire("""{"version":"1.0","createSurface":{"surfaceId":"unknown-then-resolved","catalogId":"CATALOG","components":[{"id":"root","component":"Column","children":["late","after"]},{"id":"after","component":"Text","text":"After"}]}}"""));
            router.Push(Wire("""{"version":"1.0","updateComponents":{"surfaceId":"unknown-then-resolved","components":[{"id":"late","component":"Future"}]}}"""));
            panel.UpdateLayout();
            var root = surface!.Tree!;
            var grid = (Grid)root.View;
            Check(grid.Children[0] is TextBlock { Text: "error" }, "unknown fallback did not mount");

            router.Push(Wire("""{"version":"1.0","updateComponents":{"surfaceId":"unknown-then-resolved","components":[{"id":"late","component":"Text","text":"Ready"}]}}"""));
            panel.UpdateLayout();
            Check(surface.Tree == root && grid.Children[0] is TextBlock { Text: "Ready" } &&
                (string?)surface.Definitions["late"]["component"] == "Text", "unknown-to-resolved replacement");
        }
        finally
        {
            router.ResetAll();
            panel.Children.Clear();
        }
    }

    private static void VisibleFallbackRollback(StackPanel panel)
    {
        var reject = false;
        var calls = 0;
        var errors = new List<string>();
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            Fallbacks = new() { Pending = _ => new TextBlock { Text = "pending" } },
        });
        router.Catalog!.Register("test", "Group", new(_ => true,
            definition => definition["children"]!.AsArray().Select(node => (string)node!),
            (_, owner) =>
            {
                var grid = new Grid();
                for (var i = 0; i < owner.Children.Count; i++)
                {
                    var child = owner.Children[i];
                    Grid.SetColumn(child.View, i);
                    grid.ColumnDefinitions.Add(new ColumnDefinition());
                    grid.Children.Add(child.View);
                }
                owner.SlotFilled += _ =>
                {
                    if (reject && ++calls == 2) throw new FormatException("rollback");
                };
                return grid;
            }));
        VersionedSurface? surface = null;
        router.VersionedCreated += current =>
        {
            surface = current;
            panel.Children.Add(current.Root);
        };
        router.VersionedError += errors.Add;
        try
        {
            router.Push("""{"version":"1.0","createSurface":{"surfaceId":"fallback-rollback","catalogId":"test","components":[{"id":"root","component":"Group","children":["late","late"]}]}}""");
            var root = surface!.Tree!;
            var grid = (Grid)root.View;
            var oldChildren = root.Children.ToArray();
            var oldViews = grid.Children.Cast<UIElement>().ToArray();
            reject = true;
            router.Push(Wire("""{"version":"1.0","updateComponents":{"surfaceId":"fallback-rollback","components":[{"id":"late","component":"Text","@catalogId":"CATALOG","text":"Late"}]}}"""));
            Check(errors.SequenceEqual(["VALIDATION_FAILED"]) && !surface.Definitions.ContainsKey("late") &&
                root.Children.SequenceEqual(oldChildren) && grid.Children.Cast<UIElement>().SequenceEqual(oldViews) &&
                oldChildren.All(child => child.View is TextBlock { Text: "pending" }) &&
                Grid.GetColumn((FrameworkElement)grid.Children[0]) == 0 && Grid.GetColumn((FrameworkElement)grid.Children[1]) == 1,
                "visible fallback rollback");

            reject = false;
            router.Push(Wire("""{"version":"1.0","updateComponents":{"surfaceId":"fallback-rollback","components":[{"id":"late","component":"Text","@catalogId":"CATALOG","text":"Late"}]}}"""));
            Check(root.Children.Count == 2 && root.Children.All(child => child.View is TextBlock { Text: "Late" }) &&
                grid.Children.Cast<TextBlock>().Count() == 2 && surface.Definitions.ContainsKey("late") &&
                Grid.GetColumn((FrameworkElement)grid.Children[0]) == 0 && Grid.GetColumn((FrameworkElement)grid.Children[1]) == 1,
                "visible fallback retry");
        }
        finally
        {
            router.ResetAll();
            panel.Children.Clear();
        }
    }

    private static void NullAndThrowingBuilders(StackPanel panel)
    {
        var failures = new List<string>();
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new()
        {
            AllowUnknownComponents = true,
            Fallbacks = new()
            {
                Pending = _ => null,
                Error = _ => throw new InvalidOperationException("private builder failure"),
            },
        });
        router.Session!.EvaluationFailed += (code, _) => failures.Add(code);
        router.VersionedCreated += current => panel.Children.Add(current.Root);
        try
        {
            router.Push(Wire("""{"version":"1.0","createSurface":{"surfaceId":"builder-failures","catalogId":"CATALOG","components":[{"id":"root","component":"Column","children":["late","bad","ok"]},{"id":"bad","component":"Future"},{"id":"ok","component":"Text","text":"Okay"}]}}"""));
            panel.UpdateLayout();
            var grid = (Grid)((Border)panel.Children.Single()).Child!;
            Check(grid.Children.OfType<TextBlock>().Single().Text == "Okay" &&
                grid.Children.OfType<Border>().Single().Visibility == Visibility.Collapsed,
                "null or throwing builder left visible content");
            // The builder failure is local; the resolver's unknown-type notification
            // remains independent, matching upstream's separate error channels.
            Check(failures.SequenceEqual(["FALLBACK_FAILED", "UnknownType"]), "throwing builder diagnostics");
        }
        finally
        {
            router.ResetAll();
            panel.Children.Clear();
        }
    }
}
