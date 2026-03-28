namespace MessageServer.UI.Model;

internal sealed record CreateMessageRequest(
    string? Sender,
    string PayloadBase64,
    string? FileName,
    string? ContentType);

internal sealed record DownloadMessagesRequest(
    IReadOnlyCollection<Guid>? Ids);

internal sealed record StoredMessage(
    Guid Id,
    string? Sender,
    string? FileName,
    string ContentType,
    string PayloadBase64,
    DateTime CreatedUtc);

internal sealed record MessageSummary(
    Guid Id,
    string? Sender,
    string? FileName,
    string ContentType,
    DateTime CreatedUtc);

internal sealed record DownloadedMessage(
    Guid Id,
    string? Sender,
    string? FileName,
    string ContentType,
    string PayloadBase64,
    DateTime CreatedUtc);
