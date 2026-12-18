using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace A2UI.WinUI.Rendering;

/// <summary>Read the library's embedded .resw tables even when the host has no PRI or App.xaml.</summary>
internal static class RendererStrings
{
    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new();

    internal static string Get(string key)
    {
        var culture = CultureInfo.CurrentUICulture;
        var locale = culture.TwoLetterISOLanguageName switch
        {
            "fr" => "fr-fr",
            "nl" => "nl-nl",
            "pt" => "pt-br",
            "zh" when culture.Name is "zh-TW" or "zh-HK" or "zh-MO" or "zh-Hant" => "zh-tw",
            "zh" => "zh-cn",
            _ => "en-us",
        };
        return Table(locale).GetValueOrDefault(key) ?? Table("en-us")[key];
    }

    private static Dictionary<string, string> Table(string locale)
    {
        lock (Tables)
        {
            if (Tables.TryGetValue(locale, out var table)) return table;
            using var stream = typeof(RendererStrings).Assembly.GetManifestResourceStream($"A2UI.{locale}.resw")
                ?? throw new InvalidOperationException("Missing renderer resources.");
            return Tables[locale] = XElement.Load(stream).Elements("data")
                .ToDictionary(entry => (string)entry.Attribute("name")!, entry => entry.Element("value")!.Value);
        }
    }
}
