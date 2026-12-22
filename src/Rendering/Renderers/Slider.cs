// Basic 1.0 Slider factory. Reuses the 0.8 native construction (SliderRenderer.CreateSlider)
// and the per-occurrence InputGuard. The only behavioral difference is the range math:
// 1.0 `steps` counts divisions, not frequency. Four steps over 10 to 30 are five positions
// and StepFrequency 5. Legacy `step`/`stepSize` frequency semantics stay in SliderRenderer.
using A2UI.WinUI.Protocol;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Mounts one native Slider per occurrence. Usage: register <see cref="Factory"/> in a
/// catalog, then create a surface whose Slider definitions carry component, value, max and
/// optionally min, steps and label.
/// </summary>
internal static class SliderAdapter
{
    internal static readonly ComponentFactory Factory = new(Valid, _ => [], Create);

    // The schema checks types, defaults and bounds. Only the cross-field invariant the
    // native control requires is card-owned: a strictly increasing, finite range.
    private static bool Valid(JsonObject definition)
    {
        if (definition["max"] is not JsonValue maxNode || !maxNode.TryGetValue<double>(out var max) ||
            !double.IsFinite(max)) return false;
        var min = 0.0;
        if (definition["min"] is JsonValue minNode)
        {
            if (!minNode.TryGetValue<double>(out min) || !double.IsFinite(min)) return false;
        }
        return max > min && double.IsFinite(max - min) &&
            (definition["steps"] is not { } steps || CatalogSchema.IsInteger(steps) &&
                steps.GetValue<double>() is >= 1 and <= int.MaxValue);
    }

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var min = definition["min"] is JsonValue minNode && minNode.TryGetValue<double>(out var parsedMin) ? parsedMin : 0;
        var max = definition["max"]!.AsValue().GetValue<double>();
        var slider = SliderRenderer.CreateSlider(min, max);
        if (definition["steps"] is JsonValue stepsNode)
            slider.SmallChange = slider.StepFrequency = (max - min) / stepsNode.GetValue<double>(); // Divisions, not frequency: 4 steps over 10..30 are 5.

        if (definition["label"] is { } label)
            mount.BindProperty("label", label, value =>
            {
                var text = MountedComponent.Display(value);
                slider.Header = text;
                if (definition[EnvelopeKeys.Accessibility]?["label"] is null)
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, text);
            });

        var guard = new InputGuard();
        mount.BindProperty("value", definition["value"], node =>
        {
            if (node is JsonValue number && number.TryGetValue<double>(out var resolved))
                guard.Apply(() => slider.Value = resolved);
        });
        void ValueChanged(object sender, RangeBaseValueChangedEventArgs args)
        {
            // A model refresh clamps inside the guard, so it never echoes back.
            if (guard.Applying) return;
            mount.WriteProperty("value", JsonValue.Create(args.NewValue));
        }
        slider.ValueChanged += ValueChanged;
        mount.Own(new RendererCleanup(() => slider.ValueChanged -= ValueChanged));
        return slider;
    }
}
