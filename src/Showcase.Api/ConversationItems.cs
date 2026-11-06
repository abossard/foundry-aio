using System.Text.Json.Nodes;

namespace Showcase.Api;

// Reads OpenAI-compatible conversation items and responses, shared by prompt and hosted agents.
public static class ConversationItems
{
    // itemsUri must already carry a query string; pages continue from the last item ID.
    public static async Task<IReadOnlyList<ChatMessage>> ReadHistoryAsync(AzureRest rest, string itemsUri,
        CancellationToken cancellationToken)
    {
        var messages = new List<ChatMessage>();
        string? after = null;
        while (true)
        {
            var page = await rest.SendAsync(HttpMethod.Get, after is null ? itemsUri : $"{itemsUri}&after={Uri.EscapeDataString(after)}",
                AzureRest.FoundryScope, null, cancellationToken);
            var data = page["data"] as JsonArray ?? [];
            messages.AddRange(ParseMessages(data));
            after = Text(data.LastOrDefault()?["id"]);
            if (page["has_more"]?.GetValue<bool>() != true || after is null) return messages;
        }
    }

    public static IEnumerable<ChatMessage> ParseMessages(JsonArray items) =>
        items.OfType<JsonObject>()
            .Where(item => Text(item["type"]) is "message" or "output_message" && Text(item["role"]) is "user" or "assistant")
            .Select(item => new ChatMessage(Text(item["role"])!, string.Join("\n",
                (item["content"] as JsonArray ?? []).OfType<JsonObject>()
                    .Select(part => Text(part["text"]) ?? Text(part["refusal"]))
                    .OfType<string>())));

    public static ManagedResponse ParseResponse(JsonObject response)
    {
        if (Text(response["status"]) != "completed" || response["error"] is not null)
            throw new InvalidDataException("The Foundry response did not complete. Reload history before retrying.");
        var tools = (response["output"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(item => (Item: item, Type: Text(item["type"]) ?? ""))
            .Where(call => call.Type.EndsWith("_call", StringComparison.Ordinal) || call.Type.EndsWith("_call_output", StringComparison.Ordinal))
            .Select(call => new ToolEvidence(call.Type,
                Text(call.Item["name"]) ?? (call.Type.StartsWith("azure_ai_search", StringComparison.Ordinal) ? "azure_ai_search" : "unnamed"),
                Text(call.Item["status"]) ?? "unknown"))
            .ToArray();
        return new(Text(response["id"]) ?? throw new InvalidDataException("Foundry did not return a response ID."), tools);
    }

    public static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
