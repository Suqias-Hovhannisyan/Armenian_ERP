using System.Text.Json;

namespace Retail.Contracts;

public sealed record BuiltInModel(string Key, string Label, string? Page);
public sealed record BuiltInField(string Key, string Type, bool Nullable, string? Label = null, bool CanEdit = false, string? TargetModelKey = null);
public sealed record BuiltInModelPage(BuiltInField[] Fields, Dictionary<string, JsonElement>[] Records, bool HasMore, string[] RowKeys);

public static class BuiltInViewKeys
{
    public const string Prefix = "system-";
    public const string ExtensionPrefix = "extra.";
}

public sealed record BuiltInViewerRow(string Key, Dictionary<string, JsonElement> Values);
