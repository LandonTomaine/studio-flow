using System.Text.Json;
using StudioFlow.Application.Delivery;

namespace StudioFlow.Infrastructure.Codex;

// No dedicated reviewer list exists. Show only known native choices, then
// independently verify the actual reviewer at dispatch and restoration.
internal static class ReviewCatalog
{
    internal static async Task<ReviewChoices?> Read(JsonElement policy, JsonElement settings,
        JsonElement identity, Func<string?, Task<JsonElement>> fetch)
    {
        var config = settings.Part("config");
        var requirements = policy.Part("requirements");
        if (config.ValueKind != JsonValueKind.Object ||
            identity.Part("account").Text("type") is not ("chatgpt" or "apiKey") ||
            config.Part("model_provider").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) &&
            config.Text("model_provider") != "openai" ||
            requirements.ValueKind is not (JsonValueKind.Null or JsonValueKind.Object))
        {
            return null;
        }

        var required = new HashSet<string>(StringComparer.Ordinal);
        var auto = requirements.Part("autoReview");
        if (auto.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.Object))
        {
            return null;
        }

        var scope = auto.Part("requiredOnModels");
        if (scope.ValueKind == JsonValueKind.Array)
        {
            foreach (var model in scope.EnumerateArray())
            {
                if (model.ValueKind != JsonValueKind.String || !ModelChoice.Identifier(model.GetString()))
                {
                    return null;
                }

                required.Add(model.GetString()!);
            }
        }
        else if (scope.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            return null;
        }

        bool? enabled = null;
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var page = await fetch(cursor);
            if (page.Part("data").ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var row in page.Rows("data").Where(r => r.Text("name") == "guardian_approval"))
            {
                if (enabled.HasValue || row.Text("stage") != "stable" ||
                    row.Part("enabled").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return null;
                }

                enabled = row.Part("enabled").GetBoolean();
            }
            if (page.Part("nextCursor").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                break;
            }

            cursor = page.Text("nextCursor");
            if (string.IsNullOrWhiteSpace(cursor) || !cursors.Add(cursor) || cursors.Count > 20)
            {
                return null;
            }
        } while (true);
        return enabled.HasValue ? new(enabled.Value, [.. required]) : null;
    }
}
