namespace Showcase.Api;

public sealed record ChatMessage(string Role, string Content);
public sealed record ToolEvidence(string Type, string Name, string Status);
public sealed record ManagedResponse(string Id, IReadOnlyList<ToolEvidence> Tools);
public sealed record ManagedConversation(string ConversationId, string? HostedSessionId = null);
public sealed record HostedNote(bool Exists, string? Content = null);
public sealed record ConversationResult(IReadOnlyList<ChatMessage> Messages, string? ResponseId = null,
    IReadOnlyList<ToolEvidence>? Tools = null);
public sealed record VisitorReferences(string CapabilityId, string VisitorId, string ConversationId, string? HostedSessionId);

public interface IVisitorStore
{
    Task EnsureAsync(CancellationToken cancellationToken);
    Task<VisitorReferences?> ReadAsync(string visitorId, string capabilityId, CancellationToken cancellationToken);
    // Returns the stored references; when another request created them first, returns those instead.
    Task<VisitorReferences> CreateAsync(VisitorReferences references, CancellationToken cancellationToken);
}

public interface IFoundryGateway
{
    Task<ManagedConversation> CreateConversationAsync(string capabilityId, CancellationToken cancellationToken);
    Task<ManagedResponse> RespondAsync(VisitorReferences references, string message, CancellationToken cancellationToken);
    Task<IReadOnlyList<ChatMessage>> HistoryAsync(VisitorReferences references, CancellationToken cancellationToken);
    Task<HostedNote> ReadNoteAsync(VisitorReferences references, CancellationToken cancellationToken);
}
