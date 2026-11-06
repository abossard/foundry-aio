using Azure.Core;
using Azure.Identity;
using Microsoft.AspNetCore.Diagnostics;
using Showcase.Api;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ShowcaseOptions>();
builder.Services.AddSingleton<TokenCredential>(_ => string.IsNullOrEmpty(builder.Configuration["AZURE_CLIENT_ID"])
    ? new DefaultAzureCredential()
    : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(builder.Configuration["AZURE_CLIENT_ID"])));
builder.Services.AddHttpClient<AzureRest>(client => client.Timeout = TimeSpan.FromMinutes(5));
builder.Services.AddSingleton<IVisitorStore, VisitorStore>();
builder.Services.AddSingleton<SearchService>();
builder.Services.AddSingleton<FoundryGateway>();
builder.Services.AddSingleton<IFoundryGateway>(services => services.GetRequiredService<FoundryGateway>());
builder.Services.AddSingleton<FoundrySkillsService>();
builder.Services.AddSingleton<HostedAgentService>();
builder.Services.AddSingleton<EvaluationService>();
builder.Services.AddSingleton<RoutineService>();
builder.Services.AddSingleton<HostedTracingService>();
builder.Services.AddSingleton<ConversationService>();
builder.Services.AddSingleton<SetupState>();
builder.Services.AddHostedService<SetupService>();
builder.Services.AddProblemDetails();
McpServer.Register(builder.Services);

var app = builder.Build();
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    ExceptionHandler = async context =>
    {
        var (status, title) = context.Features.Get<IExceptionHandlerFeature>()?.Error switch
        {
            ContentPolicyException => (400, "Blocked by content safety policy. Revise your message and try again."),
            BadHttpRequestException bad => (bad.StatusCode, "Invalid request."),
            UpstreamException or HttpRequestException or Azure.RequestFailedException or Microsoft.Azure.Cosmos.CosmosException
                or InvalidDataException or TaskCanceledException => (502, "A backend service could not complete the request."),
            _ => (500, "The request failed.")
        };
        await Results.Problem(statusCode: status, title: title, detail: $"Reference: {context.TraceIdentifier}").ExecuteAsync(context);
    }
});
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next(context);
});

var options = app.Services.GetRequiredService<ShowcaseOptions>();
McpServer.Map(app, options);
A2aEndpoint.Map(app, options);
app.ProtectApi(builder.Configuration);

app.MapGet("/api/health", (SetupState state) =>
    Results.Json(new { status = state.Ready ? "ready" : "not-ready", setup = state.All }, statusCode: state.Ready ? 200 : 503));
app.MapGet("/api/capabilities", (SetupState state) => state.Capabilities());
app.MapGet("/api/evaluation", (SetupState state, EvaluationService evaluation) =>
    Report(state, "batch-evaluation", evaluation.Report));
app.MapGet("/api/hosted-tracing", (SetupState state, HostedTracingService tracing) =>
    Report(state, "hosted-tracing", tracing.Report));
app.MapGet("/api/identity-routine", (SetupState state, RoutineService routine) =>
    Report(state, "identity-routine", routine.Report));
app.MapGet("/api/conversations/{capabilityId}", async (string capabilityId, HttpContext context, SetupState state,
    ConversationService conversations) =>
{
    if (Validate(context, capabilityId, state, out var visitorId) is { } problem) return problem;
    return Results.Ok(await conversations.HistoryAsync(visitorId, capabilityId, context.RequestAborted));
});
app.MapPost("/api/conversations/{capabilityId}/messages", async (string capabilityId, SendMessage body, HttpContext context,
    SetupState state, ConversationService conversations) =>
{
    if (Validate(context, capabilityId, state, out var visitorId) is { } problem) return problem;
    if (string.IsNullOrWhiteSpace(body.Message)) return Results.Problem(statusCode: 400, title: "A nonempty message is required.");
    return Results.Ok(await conversations.SendAsync(visitorId, capabilityId, body.Message, context.RequestAborted));
});
app.MapGet("/api/conversations/{capabilityId}/note", async (string capabilityId, HttpContext context, SetupState state,
    ConversationService conversations) =>
{
    if (Validate(context, capabilityId, state, out var visitorId) is { } problem) return problem;
    if (capabilityId is not ("hosted-agent" or "hosted-session"))
        return Results.Problem(statusCode: 400, title: "Only hosted agent sessions have notes.");
    return Results.Ok(await conversations.ReadNoteAsync(visitorId, capabilityId, context.RequestAborted));
});
app.Map("/api/{**path}", () => Results.Problem(statusCode: 404, title: "Unknown API route."));
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapFallbackToFile("index.html");
await app.RunAsync();

static IResult Report(SetupState state, string id, object? report) =>
    state.Get(id).Status == "ready" && report is not null
        ? Results.Ok(report)
        : Results.Problem(statusCode: 503, title: "This report is not ready.", detail: state.Get(id).Error);

static IResult? Validate(HttpContext context, string capabilityId, SetupState state, out string visitorId)
{
    if (!VisitorIdentity.TryHash(context.Request.Headers["X-Visitor-Session"], out visitorId))
        return Results.Problem(statusCode: 400, title: "Send X-Visitor-Session as a random UUIDv4.");
    var capability = state.Capabilities().SingleOrDefault(item => item.Id == capabilityId);
    if (capability is null) return Results.Problem(statusCode: 404, title: "Unknown capability.");
    if (capabilityId is "batch-evaluation" or "hosted-tracing" or "identity-routine")
        return Results.Problem(statusCode: 400, title: "This capability is a read-only report.");
    if (capability.Status != "ready")
        return Results.Problem(statusCode: 503, title: "This capability is not ready.", detail: capability.Error);
    return null;
}

public sealed record SendMessage(string? Message);

public partial class Program;
