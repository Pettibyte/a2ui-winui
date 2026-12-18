// Standalone extensions: mark a static Task method [CardTest("Name")] and run with A2UI_CARD=Name.
using System.Reflection;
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

    internal static A2UIRouter Create(StackPanel panel, string subject, ComponentFactory factory,
        IReadOnlyDictionary<string, ComponentFactory> substitutes, VersionOneHost? host = null, MediaResolver? media = null)
    {
        if (substitutes.ContainsKey(subject) || substitutes.ContainsKey("Text"))
            throw new ArgumentException("Cannot substitute the subject or production Text.");
        // Caller-supplied media stays caller-owned (CreateWithResolver never
        // disposes it); without one, Create owns its resolver and releases it
        // on dispose, matching the pre-hardening constructor's media semantics.
        var router = media == null
            ? A2UIRouter.Create(panel.DispatcherQueue)
            : A2UIRouter.CreateWithResolver(panel.DispatcherQueue, media);
        try
        {
            router.EnableVersionOne(host ?? new());
            var catalog = router.Catalog!;
            if (subject == "Text")
            {
                if (factory != A2UI.WinUI.Rendering.Renderers.Text.Factory)
                    throw new ArgumentException("Expected production Text.");
            }
            else catalog.Register(NativeCatalog.Basic, subject, factory);
            foreach (var (name, sibling) in substitutes)
                catalog.Register(NativeCatalog.Basic, name, sibling);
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
