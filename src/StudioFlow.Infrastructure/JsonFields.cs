using System.Text.Json;

namespace StudioFlow.Infrastructure;

internal static class JsonFields
{
    public static string? Text(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    public static int? Number(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var n) ? n : null;
    public static JsonElement[] Rows(this JsonElement value, string name = "value") => value.GetProperty(name).EnumerateArray().ToArray();
    public static JsonElement Part(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var element) ? element : default;
}
