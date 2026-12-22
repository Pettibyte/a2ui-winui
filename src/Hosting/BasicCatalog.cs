// Reviewed native bindings for the pinned catalog. Example: host.Catalogs = [BasicCatalog.V1].
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Renderers = A2UI.WinUI.Rendering.Renderers;
using Components = A2UI.WinUI.Hosting.BasicDefinitions.Components;
using Functions = A2UI.WinUI.Hosting.BasicDefinitions.Functions;

namespace A2UI.WinUI.Hosting;

/// <summary>Basic definitions with unbound native implementations, reusable across hosts.</summary>
public static class BasicCatalog
{
    public static Catalog V1 { get; } = Assemble();

    private static Catalog Assemble()
    {
        var document = CatalogDocuments.Builtin(ProtocolVersions.V1).Export();
        var catalog = Catalog.FromJson(document);
        void Bind(BasicDefinitions.Component definition, ComponentFactory factory)
        {
            _ = definition.Schema(document);
            catalog.Factories.Add(definition.Name, factory);
        }
        void Implement(BasicDefinitions.Function definition, Action<PureFunctions, string> bind)
        {
            _ = definition.Schema(document);
            catalog.Strategies.Add(definition.Name, bind);
        }

        Bind(Components.Text, Renderers.Text.Factory);
        Bind(Components.Button, Renderers.ButtonAdapter.Factory);
        Bind(Components.TextField, Renderers.TextField.Factory);
        Bind(Components.CheckBox, Renderers.CheckBoxAdapter.Factory);
        Bind(Components.Slider, Renderers.SliderAdapter.Factory);
        Bind(Components.ChoicePicker, Renderers.ChoicePickerAdapter.Factory);
        Bind(Components.DateTimeInput, Renderers.DateTimeInputAdapter.Factory);
        Bind(Components.Card, Renderers.Card.Factory);
        Bind(Components.Column, Renderers.ColumnAdapter.Factory);
        Bind(Components.Row, Renderers.Row.Factory);
        Bind(Components.List, Renderers.List.Factory);
        Bind(Components.Tabs, Renderers.Tabs.Factory);
        Bind(Components.Modal, Renderers.Modal.Factory);
        Bind(Components.Divider, Renderers.DividerAdapter.Factory);
        Bind(Components.Icon, Renderers.IconAdapter.Factory);
        Bind(Components.Image, Renderers.ImageAdapter.Factory);
        Bind(Components.AudioPlayer, Renderers.AudioPlayer.Factory);
        Bind(Components.Video, Renderers.Video.Factory);

        Implement(Functions.Required, (f, id) => f.Register(id, Functions.Required.Name, RequiredFunction.Evaluate));
        Implement(Functions.Length, LengthFunction.Register);
        Implement(Functions.Numeric, (f, id) => f.Register(id, Functions.Numeric.Name, Expressions.Functions.Numeric.Execute));
        Implement(Functions.Email, (f, id) => f.Register(id, Functions.Email.Name, EmailFunction.Evaluate));
        Implement(Functions.And, (f, id) => f.Register(id, Functions.And.Name, AndFunction.Evaluate, dynamicBooleans: [("values", true)]));
        Implement(Functions.Or, (f, id) => f.Register(id, Functions.Or.Name, OrFunction.Evaluate, dynamicBooleans: [("values", true)]));
        Implement(Functions.Not, NotFunction.Register);
        Implement(Functions.FormatNumber, (f, id) => f.Register(id, Functions.FormatNumber.Name, FormatNumber.Handle, dynamicBooleans: [("grouping", false)]));
        Implement(Functions.FormatCurrency, (f, id) => f.Register(id, Functions.FormatCurrency.Name, FormatCurrencyFunction.Invoke, dynamicBooleans: [("grouping", false)]));
        Implement(Functions.FormatDate, (f, id) => f.Register(id, Functions.FormatDate.Name, FormatDateCard.Handler));
        Implement(Functions.Pluralize, PluralizeFunction.Register);
        Implement(Functions.Regex, (f, id) => f.RegisterBuiltin(id, Functions.Regex.Name));
        Implement(Functions.FormatString, (f, id) => f.RegisterBuiltin(id, Functions.FormatString.Name));
        Implement(Functions.OpenUrl, (f, id) => f.RegisterBuiltin(id, Functions.OpenUrl.Name));

        static bool Complete(IEnumerable<string> generated, IEnumerable<string> declared, IEnumerable<string> bound)
        {
            var names = generated.ToHashSet(StringComparer.Ordinal);
            return names.SetEquals(declared) && names.SetEquals(bound);
        }
        if (!Complete(Components.All.Select(c => c.Name), catalog.Components.Keys, catalog.Factories.Keys) ||
            !Complete(Functions.All.Select(f => f.Name), catalog.Functions.Keys, catalog.Strategies.Keys))
            throw new InvalidDataException("Incomplete Basic bindings.");
        return catalog;
    }
}
