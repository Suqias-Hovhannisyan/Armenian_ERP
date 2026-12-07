using System.Text.RegularExpressions;

namespace Retail.Contracts;

public sealed record ConfigurableModel(string Key, string Label, bool ShowInMenu = false,
    string? LabelEn = null, string? LabelRu = null);
public sealed record ModelRecord(Guid Id, string Name);
public sealed record FieldTypeDefinition(string Key, string Label, string BaseType);

public static class ModelFieldTypes
{
    public static IReadOnlyList<FieldTypeDefinition> BuiltIn { get; } =
    [
        new("text", "Տեքստ", "text"),
        new("multiline", "Բազմատող տեքստ", "multiline"),
        new("integer", "Ամբողջ թիվ", "integer"),
        new("decimal", "Տասնորդական թիվ", "decimal"),
        new("date", "Ամսաթիվ", "date"),
        new("boolean", "Այո կամ ոչ", "boolean"),
        new("reference", "Կապ մոդելի հետ", "reference")
    ];

    public static bool ValidKey(string? key) =>
        key is { Length: > 0 and <= 64 } && Regex.IsMatch(key, @"\A[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant);
}
