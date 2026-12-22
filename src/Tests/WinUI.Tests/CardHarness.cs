// Standalone extensions: mark a static Task method [CardTest("Name")] and run with A2UI_CARD=Name.
using System.Reflection;
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using Microsoft.UI.Xaml.Controls;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class CardTestAttribute(string name) : Attribute
{
    internal string Name { get; } = name;
}

/// <summary>Discovers isolated tests and constructs fresh routers with named substitutes.</summary>
internal static class CardHarness
{
    internal static async Task RunAsync(string name, StackPanel panel)
    {
        var matches = typeof(CardHarness).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
            .Where(method => method.GetCustomAttribute<CardTestAttribute>()?.Name == name).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException($"Expected one card named {name}, found {matches.Length}.");
        await matches[0].CreateDelegate<Func<StackPanel, Task>>()(panel);
        if (panel.Children.Count != 0) throw new InvalidOperationException("Card left mounted views.");
        Console.WriteLine("CARD ONLY: " + name);
    }

    internal const string FixtureId = "test:isolated-card";

    // Only isolated probes select the fixture catalog. Do not rewrite model strings,
    // explicit cross-catalog calls, or the pinned messages used by integrated runs.
    internal static void PushFixture(this A2UIRouter router, string jsonl)
    {
        if (!jsonl.Contains(NativeCatalog.Basic, StringComparison.Ordinal) || !jsonl.Contains("createSurface", StringComparison.Ordinal))
        {
            router.Push(jsonl);
            return;
        }
        router.Push(SelectFixture(jsonl));
    }

    internal static string SelectFixture(string jsonl) => string.Join('\n', jsonl.Split('\n').Select(line =>
        {
            if (!line.Contains("createSurface", StringComparison.Ordinal) ||
                JsonNode.Parse(line)?["createSurface"] is not JsonObject create ||
                (string?)create["catalogId"] != NativeCatalog.Basic) return line;
            create["catalogId"] = FixtureId;
            return create.Root.ToJsonString();
        }));

    internal static A2UIRouter Create(StackPanel panel, string subject, ComponentFactory factory,
        IReadOnlyDictionary<string, ComponentFactory> substitutes, VersionOneHost? host = null, MediaResolver? media = null,
        MediaPolicy mediaPolicy = default)
    {
        if (substitutes.ContainsKey(subject) || substitutes.ContainsKey("Text"))
            throw new ArgumentException("Cannot substitute the subject or production Text.");
        // Caller-supplied media stays caller-owned (CreateWithResolver never
        // disposes it); without one, Create owns its resolver and releases it
        // on dispose, matching the pre-hardening constructor's media semantics.
        var router = media == null
            ? A2UIRouter.Create(panel.DispatcherQueue, mediaPolicy: mediaPolicy)
            : A2UIRouter.CreateWithResolver(panel.DispatcherQueue, media);
        try
        {
            host ??= new();
            router.EnableVersionOne(host);
            var basic = BasicCatalog.V1;
            var names = substitutes.Keys.Append(subject).Append("Text").Distinct(StringComparer.Ordinal);
            var fixture = Catalog.Compose(FixtureId, names.Select(name => basic.Components[name]),
                [BasicFunctions.FormatString, BasicFunctions.Regex, BasicFunctions.OpenUrl]);
            if (fixture.Factories[subject] != factory) throw new ArgumentException("Expected production subject.");
            foreach (var (name, sibling) in substitutes) fixture.Factories[name] = sibling;
            router.AddCatalog(fixture);
            Console.WriteLine($"CARD HOST: subject={subject} substitutes={string.Join(',', substitutes.Keys.Order())}");
            return router;
        }
        catch
        {
            router.Dispose();
            throw;
        }
    }
}
