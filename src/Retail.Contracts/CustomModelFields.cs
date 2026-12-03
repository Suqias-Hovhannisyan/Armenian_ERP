using System.Text.Json;

namespace Retail.Contracts;

public sealed record CustomModelField(string Key, string Label, string Type, string TypeKey, int? Position, string? TargetModelKey);

public sealed record CustomModelEntry(Guid Id, string Name, Dictionary<string, JsonElement> Values);
