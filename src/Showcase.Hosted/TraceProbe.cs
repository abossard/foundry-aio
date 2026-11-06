using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using OpenTelemetry;

namespace Showcase.Hosted;

public sealed record TraceProbeProof(string ProbeId, string TraceId, string SpanId, string SpanName);

// Exports one synthetic span and saves its IDs in the session so the backend can query Application Insights for it.
public sealed class TraceProbe(string homeDirectory, BaseExporter<Activity>? exporter)
{
    public const string FileName = "trace-probe.json";
    public const string SpanName = "showcase.hosted.trace-probe";

    [Description("Submit one synthetic hosted-code trace span with no visitor content and return its generated IDs.")]
    public async Task<TraceProbeProof> Run(CancellationToken cancellationToken = default)
    {
        if (exporter is null) throw new InvalidOperationException("Tracing is not configured: SHOWCASE_TRACE_CONNECTION_STRING is missing.");
        using var span = CreateSpan(Guid.NewGuid().ToString("D"));
        if (exporter.Export(new Batch<Activity>(span)) != ExportResult.Success || !exporter.ForceFlush(30_000))
            throw new InvalidOperationException("The synthetic trace span could not be exported.");
        var proof = new TraceProbeProof((string)span.GetTagItem("showcase.probe_id")!, span.TraceId.ToHexString(),
            span.SpanId.ToHexString(), SpanName);
        await File.WriteAllTextAsync(Path.Combine(homeDirectory, FileName), JsonSerializer.Serialize(proof, JsonSerializerOptions.Web),
            cancellationToken);
        return proof;
    }

    // A fresh root trace, so no visitor context or ambient trace leaks into the exported span.
    public static Activity CreateSpan(string probeId)
    {
        var span = new Activity(SpanName)
            .SetIdFormat(ActivityIdFormat.W3C)
            .SetParentId(ActivityTraceId.CreateRandom(), default, ActivityTraceFlags.Recorded)
            .SetTag("showcase.component", "hosted-code")
            .SetTag("showcase.synthetic", "true")
            .SetTag("showcase.probe_id", probeId)
            .Start();
        span.SetStatus(ActivityStatusCode.Ok);
        span.Stop();
        return span;
    }
}
