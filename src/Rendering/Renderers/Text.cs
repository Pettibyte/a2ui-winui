// Basic 1.0 Text reference factory. NativeCatalog registers Text.Factory; no HTML or URI activation.
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>Renders the safe Markdown subset into native inlines, preserving the TextBlock on updates.</summary>
internal static class Text
{
    private const int MaxRuns = 1024;
    private static readonly Regex Markup = new(
        @"(?<heading>^#{1,6} )|(?<list>^[-+*] )|!?\[(?<label>[^\]\n]*)\]\([^\n)]*\)|\*\*(?<bold>[^*\n]+)\*\*|\*(?<italic>[^*\n]+)\*|`(?<code>[^`\n]+)`",
        RegexOptions.NonBacktracking | RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static readonly ComponentFactory Factory = new(_ => true, _ => [], Create);

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var block = NativeText.Create(definition["variant"]?.GetValue<string>() == "caption" ? "caption" : "body");
        mount.BindProperty("text", definition["text"], value => Render(block, MountedComponent.Display(value)));
        return block;
    }

    private static void Render(TextBlock block, string text)
    {
        block.Inlines.Clear();
        block.Text = string.Empty;
        if (text.Length > DataModel.DataModelStore.MaxStringValueLength) return;
        int offset = 0;
        bool heading = false;
        void Plain(string part)
        {
            if (part.Length == 0) return;
            var newline = part.IndexOf('\n');
            if (heading)
            {
                block.Inlines.Add(new Run { Text = newline < 0 ? part : part[..newline], FontWeight = Microsoft.UI.Text.FontWeights.Bold });
                if (newline < 0) return;
                heading = false;
                part = part[newline..];
            }
            block.Inlines.Add(new Run { Text = part });
        }
        try
        {
            foreach (Match match in Markup.Matches(text))
            {
                if (block.Inlines.Count >= MaxRuns) { block.Text = text; return; }
                Plain(text[offset..match.Index]);
                var groups = match.Groups;
                if (groups["heading"].Success) heading = true;
                else if (groups["list"].Success) Plain("• ");
                else if (groups["label"].Success) Plain(groups["label"].Value);
                else if (groups["bold"].Success)
                    block.Inlines.Add(new Run { Text = groups["bold"].Value, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
                else if (groups["italic"].Success)
                    block.Inlines.Add(new Run { Text = groups["italic"].Value, FontStyle = global::Windows.UI.Text.FontStyle.Italic });
                else block.Inlines.Add(new Run { Text = groups["code"].Value, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas") });
                offset = match.Index + match.Length;
            }
            if (offset == 0) block.Text = text;
            else Plain(text[offset..]);
        }
        catch (RegexMatchTimeoutException) { block.Text = text; }
    }
}
