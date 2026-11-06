using System.Globalization;
using System.Text.Json.Nodes;

namespace Showcase.Api;

public sealed record RoutineReport(string Status, string TargetAgent, string TargetVersionSnapshot, DateTimeOffset ScheduledAtUtc,
    string RunId, string? ResponseId, bool OutputVerified, string Output);

// A nonrecurring routine that runs the prompt agent once in its own conversation.
public sealed class RoutineService(AzureRest rest, ShowcaseOptions options)
{
    public const string Name = "showcase-identity-once-v1";
    private static readonly TimeSpan TimerLead = TimeSpan.FromMinutes(5);
    public RoutineReport? Report { get; private set; }
    private string Endpoint => $"{options.ProjectEndpoint}/routines/{Name}";

    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        if (Report is not null) return;
        var definition = await rest.GetOrNullAsync($"{Endpoint}?api-version=v1", AzureRest.FoundryScope, cancellationToken);
        if (definition is null)
        {
            var conversation = await rest.SendAsync(HttpMethod.Post, $"{options.ProjectEndpoint}/openai/v1/conversations",
                AzureRest.FoundryScope, new { }, cancellationToken);
            definition = Definition(options.AgentName, conversation["id"]!.GetValue<string>(), DateTimeOffset.UtcNow.Add(TimerLead));
            await rest.SendAsync(HttpMethod.Put, $"{Endpoint}?api-version=v1", AzureRest.FoundryScope, definition, cancellationToken);
        }
        var conversationId = definition["action"]!["conversation"]!.GetValue<string>();
        var runs = await GetAsync($"{Endpoint}/runs?api-version=v1&order=desc", cancellationToken);
        if (LatestRunFailed(runs))
        {
            // A one-shot timer does not retry, so a failed run is re-armed with a new timer in the same conversation.
            await rest.SendAsync(HttpMethod.Put, $"{Endpoint}?api-version=v1", AzureRest.FoundryScope,
                Definition(options.AgentName, conversationId, DateTimeOffset.UtcNow.Add(TimerLead)), cancellationToken);
            throw new InvalidOperationException(
                $"The routine run failed and was rescheduled: {runs["data"]![0]!["error_message"]?.GetValue<string>()}");
        }
        var items = await GetAsync(
            $"{options.ProjectEndpoint}/openai/v1/conversations/{Uri.EscapeDataString(conversationId)}/items?order=desc&limit=20",
            cancellationToken);
        var agent = await GetAsync($"{options.ProjectEndpoint}/agents/{Uri.EscapeDataString(options.AgentName)}?api-version=v1",
            cancellationToken);
        Report = ParseReport(definition, runs, items, agent["versions"]!["latest"]!["version"]!.GetValue<string>())
            ?? throw new InvalidOperationException("The one-shot routine has not completed a run with output yet.");
    }

    public static JsonObject Definition(string agentName, string conversationId, DateTimeOffset at) => new()
    {
        ["enabled"] = true,
        ["triggers"] = new JsonObject
        {
            ["once"] = new JsonObject { ["type"] = "timer", ["at"] = at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) }
        },
        ["action"] = new JsonObject
        {
            ["type"] = "invoke_agent_responses_api", ["agent_name"] = agentName, ["conversation"] = conversationId,
            ["input"] = "Reply with one short sentence confirming this scheduled routine ran."
        }
    };

    // Null until a run has completed and its assistant reply is in the routine's conversation (items newest first).
    public static RoutineReport? ParseReport(JsonObject definition, JsonObject runs, JsonObject items, string targetVersion)
    {
        var run = runs["data"]!.AsArray().FirstOrDefault(run => run?["phase"]?.GetValue<string>() == "completed");
        var reply = items["data"]!.AsArray().FirstOrDefault(item => item?["type"]?.GetValue<string>() == "message" &&
            item["role"]?.GetValue<string>() == "assistant" && item["status"]?.GetValue<string>() == "completed");
        if (run is null || reply is null) return null;
        var output = string.Concat(reply["content"]!.AsArray()
            .Where(part => part?["type"]?.GetValue<string>() == "output_text")
            .Select(part => part!["text"]!.GetValue<string>()));
        var at = ParseTimer(definition["triggers"]!["once"]!["at"]!);
        return new("verified", definition["action"]!["agent_name"]!.GetValue<string>(), targetVersion, at,
            run["id"]!.GetValue<string>(), run["response_id"]?.GetValue<string>(), true, output);
    }

    public static bool LatestRunFailed(JsonObject runs) =>
        (runs["data"] as JsonArray)?.FirstOrDefault()?["phase"]?.GetValue<string>() == "failed";

    // The service echoes the timer as Unix seconds even though it accepts an ISO string.
    public static DateTimeOffset ParseTimer(JsonNode at) => at.GetValueKind() == System.Text.Json.JsonValueKind.Number
        ? DateTimeOffset.FromUnixTimeSeconds(at.GetValue<long>())
        : DateTimeOffset.Parse(at.GetValue<string>(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private Task<JsonObject> GetAsync(string uri, CancellationToken cancellationToken) =>
        rest.SendAsync(HttpMethod.Get, uri, AzureRest.FoundryScope, null, cancellationToken);
}
