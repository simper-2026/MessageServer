namespace MessageServer.UI.Security;

internal sealed record RequestSignatureVerificationResult(bool IsValid, string? Error, string? KeyId)
{
    public static RequestSignatureVerificationResult Success(string keyId) => new(true, null, keyId);

    public static RequestSignatureVerificationResult Fail(string error) => new(false, error, null);
}

internal sealed record SignedRequestContext(string KeyId)
{
    public const string ItemName = "SignedRequest";
}
