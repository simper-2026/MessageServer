namespace MessageServer.UI.Security;

internal sealed class RequestSigningOptions
{
    public const string SectionName = "RequestSigning";

    public int AllowedClockSkewSeconds { get; init; } = 300;

    public string? PublicKeyDirectoryPath { get; set; }

    public string? ApprovedKeysSnapshotPath { get; set; }

    public List<ApprovedKeyOptions> Keys { get; init; } = [];
}

internal sealed class ApprovedKeyOptions
{
    public string KeyId { get; init; } = string.Empty;

    public string Algorithm { get; init; } = string.Empty;

    public string PublicKeyPem { get; init; } = string.Empty;
}
