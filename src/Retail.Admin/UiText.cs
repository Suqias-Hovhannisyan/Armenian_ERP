global using static Retail.Admin.UiText;
using System.Globalization;
using System.Text.Json;

namespace Retail.Admin;

internal static class UiText
{
    private static readonly Dictionary<string, string[]> translations = LoadTranslations();

    public static string T(string source, params object?[] arguments)
    {
        var index = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "en" => 0,
            "ru" => 1,
            _ => -1
        };
        var format = index >= 0 && translations.TryGetValue(source, out var pair) ? pair[index] : source;
        return arguments.Length == 0 ? format : string.Format(CultureInfo.CurrentCulture, format, arguments);
    }

    public static string LocalizedLabel(string source, string? english = null, string? russian = null) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "en" when english is not null => english,
            "ru" when russian is not null => russian,
            _ => T(source)
        };

    private static Dictionary<string, string[]> LoadTranslations()
    {
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var assembly = typeof(UiText).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
        {
            if (!name.StartsWith("Retail.Admin.Translations.", StringComparison.Ordinal) ||
                !name.EndsWith(".json", StringComparison.Ordinal)) continue;
            using var stream = assembly.GetManifestResourceStream(name)!;
            var entries = JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream)
                ?? throw new InvalidDataException($"Missing translations in {name}.");
            foreach (var (source, values) in entries)
            {
                if (values.Length != 2 || values.Any(string.IsNullOrWhiteSpace))
                    throw new InvalidDataException($"Expected English and Russian translations for '{source}' in {name}.");
                result.TryAdd(source, values);
            }
        }
        return result;
    }
}
