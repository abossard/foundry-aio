using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Showcase.Api;

public sealed record HostedTraceProof(string ProbeId, string TraceId, string SpanId);
public sealed record HostedTraceReport(string Status, string Source, string ProbeId, string TraceId, string SpanId,
    string SpanName, DateTimeOffset CreatedAtUtc, DateTimeOffset ObservedAtUtc);

// Asks the hosted agent to emit one span, then reads that span back from Application Insights.
public sealed class HostedTracingService(AzureRest rest, ShowcaseOptions options, HostedAgentService hosted)
{
    public const string SpanName = "showcase.hosted.trace-probe";
    private const string ProofPath = "trace-probe.json";
    private const int PollAttempts = 12;
    private static readonly TimeSpan PollDelay = TimeSpan.FromSeconds(15);
    private HostedTraceProof? proof;
    private ManagedConversation? probe;
    public HostedTraceReport? Report { get; private set; }

    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        if (Report is not null) return;
        proof ??= await ProbeAsync(cancellationToken);
        var uri = $"https://api.applicationinsights.io/v1/apps/{Uri.EscapeDataString(options.TraceAppId)}/query";
        for (var attempt = 1; attempt <= PollAttempts; attempt++)
        {
            if (attempt > 1) await Task.Delay(PollDelay, cancellationToken);
            var result = await rest.SendAsync(HttpMethod.Post, uri, AzureRest.MonitorScope,
                new { query = BuildQuery(proof), timespan = "P1D" }, cancellationToken);
            Report = ParseQueryResult(result, proof, DateTimeOffset.UtcNow);
            if (Report is not null) return;
        }
        throw new InvalidOperationException("The hosted span has not appeared in Application Insights yet.");
    }

    private async Task<HostedTraceProof> ProbeAsync(CancellationToken cancellationToken)
    {
        // One session is reused across retries so a failed probe does not leave a new hosted session behind each time.
        var conversation = probe ??= await hosted.CreateConversationAsync(cancellationToken);
        var sessionId = conversation.HostedSessionId ?? throw new InvalidDataException("The hosted agent returned no session.");
        await hosted.RespondAsync(new("hosted-agent", "synthetic-trace-probe", conversation.ConversationId, sessionId),
            "Call TraceProbe exactly once now and return its probeId, traceId and spanId. Do not write or modify any note.",
            cancellationToken);
        return ParseProof(await hosted.ReadSessionFileAsync(sessionId, ProofPath, cancellationToken));
    }

    // The IDs are spliced into KQL, so only the formats the probe generates are accepted.
    public static HostedTraceProof ParseProof(string json)
    {
        var value = JsonSerializer.Deserialize<HostedTraceProof>(json, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("The hosted trace proof is empty.");
        if (!Guid.TryParseExact(value.ProbeId, "D", out _) || !IsHex(value.TraceId, 32) || !IsHex(value.SpanId, 16))
            throw new InvalidDataException("The hosted trace proof has invalid IDs.");
        return value;
    }

    public static string BuildQuery(HostedTraceProof proof) => $"""
        dependencies
        | where name == '{SpanName}' and operation_Id == '{proof.TraceId}' and id == '{proof.SpanId}'
        | where tostring(customDimensions['showcase.probe_id']) == '{proof.ProbeId}'
        | project timestamp
        | take 1
        """;

    // Null until the span is ingested.
    public static HostedTraceReport? ParseQueryResult(JsonObject result, HostedTraceProof proof, DateTimeOffset observedAtUtc)
    {
        var row = result["tables"]![0]!["rows"]!.AsArray().FirstOrDefault();
        if (row is null) return null;
        var created = DateTimeOffset.Parse(row[0]!.GetValue<string>(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        return new("ingested", "hosted-code", proof.ProbeId, proof.TraceId, proof.SpanId, SpanName, created,
            observedAtUtc.ToUniversalTime());
    }

    private static bool IsHex(string? value, int length) =>
        value?.Length == length && value.All(char.IsAsciiHexDigitLower);
}
