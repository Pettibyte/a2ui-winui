// Basic 1.0 ChoicePicker factory. One selection surface per occurrence: an optional group label,
// an optional filter field, and a body that reuses the 0.8 MultipleChoice selection helpers.
// Example: NativeCatalog.Register(NativeCatalog.Basic, "ChoicePicker", ChoicePickerAdapter.Factory),
// then push a createSurface whose component is a ChoicePicker with options and a string-array value.
using System.Text.Json.Nodes;
using A2UI.WinUI.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Renders ChoicePicker as a native selection control. displayStyle "checkbox" (default) uses
/// a radio group for mutuallyExclusive and a multi-select ListView
/// for multipleSelection. displayStyle "chips" is new: a wrapping row of selectable chip
/// buttons whose selected state has a distinct accent fill and border. filterable adds a
/// case-insensitive substring search over the option labels. Selection is always a string
/// array: user changes write arrays to the bound path, never the legacy single scalar, and an
/// empty selection is an explicit empty array. The legacy MultipleChoice renderer stays
/// registered and untouched for 0.8.
/// </summary>
internal static class ChoicePickerAdapter
{
    internal static readonly ComponentFactory Factory = new(Valid, _ => [], Create);

    // WinUI exposes a named Group containing RadioButton peers to UI Automation.
    private sealed class RadioGroup : StackPanel
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new GroupPeer(this);
    }

    private sealed class GroupPeer(RadioGroup owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
    }

    // One option row per occurrence. Labels are DynamicString, so the element and text handle
    // stay reachable for reactive label refresh and filter re-runs.
    private sealed class Option(string value, string label)
    {
        internal string Value { get; } = value;
        internal string Label { get; set; } = label;
        internal FrameworkElement? Element { get; set; }
        internal TextBlock? Text { get; set; }
    }
    // The wire schema types options, variant, displayStyle and value. The factory adds only the
    // invariant the native selection needs: one option per stable value, so a duplicated value
    // cannot map one selection to several rows.
    private static bool Valid(JsonObject definition)
    {
        if (definition["options"] is not JsonArray options) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in options)
            if (item is not JsonObject option || option["value"] is not JsonValue value ||
                !value.TryGetValue<string>(out var tag) || !seen.Add(tag))
                return false;
        return true;
    }

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        bool single = (definition["variant"]?.GetValue<string>() ?? "mutuallyExclusive") == "mutuallyExclusive";
        bool chips = (definition["displayStyle"]?.GetValue<string>() ?? "checkbox") == "chips";
        var root = single && !chips ? new RadioGroup { Spacing = 8 } : ContainerHelpers.Stack(Orientation.Vertical);
        var guard = new InputGuard();
        var states = ParseOptions(definition);
        var selected = new List<string>();
        ListView? list = null;
        ChipPanel? wrap = null;
        TextBox? filter = null;

        void ApplyFilter(Option state)
        {
            if (state.Element != null)
                state.Element.Visibility = filter == null || state.Label.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible : Visibility.Collapsed;
        }

        void Commit(IReadOnlyList<string> next)
        {
            if (next.SequenceEqual(selected, StringComparer.Ordinal)) return;
            var array = new JsonArray();
            foreach (var value in next) array.Add(JsonValue.Create(value));
            mount.WriteProperty("value", array);
        }

        void Toggle(string value)
        {
            if (guard.Applying) return;
            if (single)
            {
                // A producer can supply multiple values. A selection always commits exactly one.
                Commit([value]);
                return;
            }
            var next = new List<string>(selected);
            if (!next.Remove(value)) next.Add(value);
            Commit(next);
        }

        void OnChipClicked(object sender, RoutedEventArgs _) => Toggle((string)((FrameworkElement)sender).Tag!);

        void OnRadioChecked(object sender, RoutedEventArgs _) => Toggle((string)((RadioButton)sender).Tag!);

        void OnListSelection(object? sender, SelectionChangedEventArgs change)
        {
            if (guard.Applying || list == null) return;
            // ListView can enumerate in visual order after a model refresh.
            var removed = change.RemovedItems.OfType<ListViewItem>().Select(item => item.Tag).OfType<string>();
            var added = change.AddedItems.OfType<ListViewItem>().Select(item => item.Tag).OfType<string>();
            Commit(selected.Except(removed).Union(added).ToList());
        }

        // TextChanging is delivered synchronously with the new text already in sender.Text;
        // TextChanged is dispatcher-deferred and would miss the synchronous test observation.
        void OnFilterChanged(object? sender, TextBoxTextChangingEventArgs _)
        {
            foreach (var state in states) ApplyFilter(state);
        }

        if (definition["label"] is { } label)
        {
            var header = NativeText.Create("body");
            mount.Bind(label, node =>
            {
                header.Text = MountedComponent.Display(node);
                if (root is RadioGroup && definition[EnvelopeKeys.Accessibility]?["label"] is null)
                    AutomationProperties.SetName(root, header.Text);
            });
            root.Children.Add(header);
        }
        if (definition["filterable"]?.GetValue<bool>() == true)
        {
            filter = (TextBox)TextFieldRenderer.CreateField(false, false, "shortText");
            filter.TextChanging += OnFilterChanged;
            root.Children.Add(filter);
        }

        if (chips)
        {
            wrap = new ChipPanel();
            root.Children.Add(wrap);
        }
        else if (!single)
        {
            list = MultipleChoiceRenderer.CreateListView(states.Select(state => (state.Label, state.Value)).ToList());
            list.SelectionChanged += OnListSelection;
            root.Children.Add(list);
        }

        // Bind each option row to its created element, then watch its DynamicString label.
        for (int i = 0; i < states.Count; i++)
        {
            var state = states[i];
            if (chips)
            {
                state.Text = NativeText.Create("caption");
                state.Text.Text = state.Label;
                var chip = new Button
                {
                    Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(0, 0, 8, 8),
                    BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderBrush = StrokeBrush(),
                    Content = state.Text,
                    Tag = state.Value,
                };
                chip.Click += OnChipClicked;
                state.Element = chip;
                wrap!.Children.Add(chip);
            }
            else if (single)
            {
                // An empty GroupName scopes mutual exclusion to this occurrence's parent panel.
                var radio = new RadioButton { Tag = state.Value, Content = state.Label };
                AutomationProperties.SetPositionInSet(radio, i + 1);
                AutomationProperties.SetSizeOfSet(radio, states.Count);
                radio.Checked += OnRadioChecked;
                state.Element = radio;
                root.Children.Add(radio);
            }
            else state.Element = (FrameworkElement)list!.Items[i];

            mount.Bind(definition["options"]![i]!["label"], node =>
            {
                state.Label = MountedComponent.Display(node);
                if (state.Text != null) state.Text.Text = state.Label;
                else if (state.Element is ContentControl item) item.Content = state.Label;
                ApplyFilter(state);
            });
        }

        void ChipState(Option state, bool isSelected)
        {
            if (state.Element is not Button chip) return;
            var accent = AccentBrush() ?? StrokeBrush();
            chip.Background = isSelected ? accent : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            chip.BorderBrush = isSelected ? accent : StrokeBrush();
            chip.BorderThickness = new Thickness(isSelected ? 2 : 1);
        }

        void ApplySingle(string? current)
        {
            foreach (var state in states)
                if (state.Element is RadioButton radio) radio.IsChecked = state.Value == current;
        }

        mount.BindProperty("value", definition["value"], node =>
        {
            selected.Clear();
            selected.AddRange(ReadValues(node));
            guard.Apply(() =>
            {
                if (chips) foreach (var state in states) ChipState(state, selected.Contains(state.Value));
                else if (single) ApplySingle(selected.Count > 0 ? selected[0] : null);
                else if (list != null) MultipleChoiceRenderer.SelectMultiple(list, selected);
            });
        });

        mount.Own(new RendererCleanup(() =>
        {
            if (list != null) list.SelectionChanged -= OnListSelection;
            if (filter != null) filter.TextChanging -= OnFilterChanged;
            foreach (var state in states)
                if (state.Element is Button chip) chip.Click -= OnChipClicked;
                else if (state.Element is RadioButton radio) radio.Checked -= OnRadioChecked;
        }));

        return root;
    }

    // WrapGrid requires an ItemsControl. These occurrence-owned buttons have
    // variable widths and already include the trailing gap in their margins.
    private sealed class ChipPanel : Panel
    {
        protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size availableSize) =>
            LayoutRows(availableSize.Width, arrange: false);

        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size finalSize)
        {
            LayoutRows(finalSize.Width, arrange: true);
            return finalSize;
        }

        private Windows.Foundation.Size LayoutRows(double width, bool arrange)
        {
            double x = 0, y = 0, rowHeight = 0, widest = 0;
            foreach (var child in Children)
            {
                if (child.Visibility == Visibility.Collapsed) continue;
                if (!arrange) child.Measure(new(width, double.PositiveInfinity));
                var size = child.DesiredSize;
                if (x > 0 && x + size.Width > width)
                {
                    y += rowHeight;
                    x = rowHeight = 0;
                }
                if (arrange) child.Arrange(new(x, y, size.Width, size.Height));
                x += size.Width;
                widest = Math.Max(widest, x);
                rowHeight = Math.Max(rowHeight, size.Height);
            }
            return new(widest, y + rowHeight);
        }
    }

    private static List<Option> ParseOptions(JsonObject definition)
    {
        var states = new List<Option>();
        if (definition["options"] is not JsonArray options) return states;
        foreach (var item in options)
        {
            if (item is not JsonObject option) continue;
            var value = option["value"]?.GetValue<string>() ?? string.Empty;
            var label = option["label"] is JsonValue literal && literal.TryGetValue<string>(out var text)
                ? text : string.Empty;
            states.Add(new Option(value, label));
        }
        return states;
    }

    // 1.0 binds a string array. A legacy single scalar is tolerated on read only, matching the
    // 0.8 back-compat read; writes are always arrays.
    private static IReadOnlyList<string> ReadValues(JsonNode? node) => node switch
    {
        JsonArray array => array.OfType<JsonValue>()
            .Select(value => value.TryGetValue<string>(out var text) ? text : null)
            .Where(text => text != null)
            .Select(text => text!)
            .ToList(),
        JsonValue scalar when scalar.TryGetValue<string>(out var legacy) => [legacy],
        _ => [],
    };

    private static Brush? ResourceBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : null;

    private static Brush? AccentBrush() =>
        ResourceBrush("AccentFillColorDefaultBrush")
        ?? (Application.Current.Resources.TryGetValue("SystemAccentColor", out var color) && color is Windows.UI.Color accent
            ? new SolidColorBrush(accent)
            : null);

    private static Brush StrokeBrush() =>
        ResourceBrush("ControlStrokeColorDefaultBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
}
