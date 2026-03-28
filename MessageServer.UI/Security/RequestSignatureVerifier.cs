namespace MessageServer.UI.Security;

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

internal sealed class RequestSignatureVerifier
{
    private const string KeyIdHeaderName = "X-Key-Id";
    private const string SignatureHeaderName = "X-Signature";
    private const string TimestampHeaderName = "X-Timestamp";

    private readonly IReadOnlyDictionary<string, IPublicKeySignatureVerifier> _verifiers;
    private readonly TimeSpan _allowedClockSkew;

    public RequestSignatureVerifier(IOptions<RequestSigningOptions> options)
    {
        var settings = options.Value;
        _allowedClockSkew = TimeSpan.FromSeconds(settings.AllowedClockSkewSeconds <= 0 ? 300 : settings.AllowedClockSkewSeconds);
        _verifiers = settings.Keys
            .Where(key => !string.IsNullOrWhiteSpace(key.KeyId) && !string.IsNullOrWhiteSpace(key.Algorithm) && !string.IsNullOrWhiteSpace(key.PublicKeyPem))
            .ToDictionary(
                key => key.KeyId.Trim(),
                CreateVerifier,
                StringComparer.Ordinal);
    }

    public async Task<RequestSignatureVerificationResult> VerifyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (_verifiers.Count == 0)
        {
            return RequestSignatureVerificationResult.Fail("no approved public keys are configured");
        }

        if (!TryReadSingleHeader(request, KeyIdHeaderName, out var keyId))
        {
            return RequestSignatureVerificationResult.Fail($"{KeyIdHeaderName} header is required");
        }

        if (!_verifiers.TryGetValue(keyId, out var verifier))
        {
            return RequestSignatureVerificationResult.Fail("signing key is not approved");
        }

        if (!TryReadSingleHeader(request, TimestampHeaderName, out var timestampRaw))
        {
            return RequestSignatureVerificationResult.Fail($"{TimestampHeaderName} header is required");
        }

        if (!DateTimeOffset.TryParse(timestampRaw, out var timestamp))
        {
            return RequestSignatureVerificationResult.Fail($"{TimestampHeaderName} must be a valid ISO-8601 timestamp");
        }

        var now = DateTimeOffset.UtcNow;
        if (timestamp < now - _allowedClockSkew || timestamp > now + _allowedClockSkew)
        {
            return RequestSignatureVerificationResult.Fail("request timestamp is outside the allowed clock skew");
        }

        if (!TryReadSingleHeader(request, SignatureHeaderName, out var signatureBase64))
        {
            return RequestSignatureVerificationResult.Fail($"{SignatureHeaderName} header is required");
        }

        byte[] signature;

        try
        {
            signature = Convert.FromBase64String(signatureBase64);
        }
        catch (FormatException)
        {
            return RequestSignatureVerificationResult.Fail($"{SignatureHeaderName} must be valid base64");
        }

        var bodyBytes = await ReadBodyBytesAsync(request, cancellationToken);
        var canonicalRequest = BuildCanonicalRequest(request, timestampRaw, bodyBytes);
        var canonicalBytes = Encoding.UTF8.GetBytes(canonicalRequest);

        if (!verifier.Verify(canonicalBytes, signature))
        {
            return RequestSignatureVerificationResult.Fail("request signature is invalid");
        }

        return RequestSignatureVerificationResult.Success(keyId);
    }

    private static IPublicKeySignatureVerifier CreateVerifier(ApprovedKeyOptions key)
    {
        return key.Algorithm.Trim().ToUpperInvariant() switch
        {
            "RSA" => new RsaPublicKeySignatureVerifier(key.PublicKeyPem),
            "ECDSA" => new EcdsaPublicKeySignatureVerifier(key.PublicKeyPem),
            _ => throw new InvalidOperationException($"Unsupported signature algorithm '{key.Algorithm}'. Supported values are RSA and ECDSA.")
        };
    }

    private static bool TryReadSingleHeader(HttpRequest request, string headerName, out string value)
    {
        value = string.Empty;

        if (!request.Headers.TryGetValue(headerName, out var headerValues))
        {
            return false;
        }

        var candidate = headerValues.ToString();
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        value = candidate.Trim();
        return true;
    }

    private static async Task<byte[]> ReadBodyBytesAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        request.EnableBuffering();

        using var memoryStream = new MemoryStream();
        await request.Body.CopyToAsync(memoryStream, cancellationToken);
        request.Body.Position = 0;

        return memoryStream.ToArray();
    }

    private static string BuildCanonicalRequest(HttpRequest request, string timestampRaw, byte[] bodyBytes)
    {
        var bodyHash = Convert.ToBase64String(SHA256.HashData(bodyBytes));
        var pathAndQuery = $"{request.PathBase}{request.Path}{request.QueryString}";

        return string.Join('\n',
            request.Method.ToUpperInvariant(),
            pathAndQuery,
            timestampRaw,
            bodyHash);
    }
}
