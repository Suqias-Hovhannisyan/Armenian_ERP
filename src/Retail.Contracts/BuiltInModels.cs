using System.Text.Json;

namespace Retail.Contracts;

public sealed record BuiltInModel(string Key, string Label, string? Page);
public sealed record BuiltInField(string Key, string Type, bool Nullable);
public sealed record BuiltInModelPage(BuiltInField[] Fields, Dictionary<string, JsonElement>[] Records, bool HasMore);
