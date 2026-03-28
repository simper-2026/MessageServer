using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

var dataDirectory = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
var dataFilePath = Path.Combine(dataDirectory, "messages.json");
Directory.CreateDirectory(dataDirectory);

builder.Services.Configure<RequestSigningOptions>(builder.Configuration.GetSection(RequestSigningOptions.SectionName));
builder.Services.AddSingleton<RequestSignatureVerifier>();
builder.Services.AddSingleton(new MessageRepository(dataFilePath));

var app = builder.Build();

app.Use(async (context, next) =>
{
    var verifier = context.RequestServices.GetRequiredService<RequestSignatureVerifier>();
    var verificationResult = await verifier.VerifyAsync(context.Request, context.RequestAborted);

    if (!verificationResult.IsValid)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new
        {
            error = verificationResult.Error
        }, context.RequestAborted);
        return;
    }

    context.Items[SignedRequestContext.ItemName] = new SignedRequestContext(verificationResult.KeyId!);
    await next();
});

app.MapGet("/", (HttpContext context) =>
{
    var signedRequest = context.GetSignedRequest();

    return Results.Ok(new
    {
        name = "MessageServer",
        status = "running",
        authenticatedKeyId = signedRequest.KeyId,
        timestampUtc = DateTime.UtcNow
    });
});

app.MapGet("/health", (HttpContext context) =>
{
    var signedRequest = context.GetSignedRequest();

    return Results.Ok(new
    {
        status = "healthy",
        authenticatedKeyId = signedRequest.KeyId
    });
});

app.MapPost("/messages", async (CreateMessageRequest request, MessageRepository repository, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.PayloadBase64))
    {
        return Results.BadRequest(new { error = "payloadBase64 is required" });
    }

    try
    {
        _ = Convert.FromBase64String(request.PayloadBase64);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { error = "payloadBase64 must be valid base64" });
    }

    var message = new StoredMessage(
        Guid.NewGuid(),
        string.IsNullOrWhiteSpace(request.Sender) ? null : request.Sender.Trim(),
        string.IsNullOrWhiteSpace(request.FileName) ? null : request.FileName.Trim(),
        string.IsNullOrWhiteSpace(request.ContentType) ? "application/octet-stream" : request.ContentType.Trim(),
        request.PayloadBase64,
        DateTime.UtcNow);

    await repository.AddAsync(message, cancellationToken);

    return Results.Created($"/messages/download", new MessageSummary(
        message.Id,
        message.Sender,
        message.FileName,
        message.ContentType,
        message.CreatedUtc));
});

app.MapGet("/messages", async (string? sender, MessageRepository repository, CancellationToken cancellationToken) =>
{
    var messages = await repository.ListAsync(sender, cancellationToken);
    return Results.Ok(messages.Select(message => new MessageSummary(
        message.Id,
        message.Sender,
        message.FileName,
        message.ContentType,
        message.CreatedUtc)));
});

app.MapPost("/messages/download", async (DownloadMessagesRequest request, MessageRepository repository, CancellationToken cancellationToken) =>
{
    var messages = await repository.DownloadAsync(request.Ids ?? [], cancellationToken);

    return Results.Ok(messages.Select(message => new DownloadedMessage(
        message.Id,
        message.Sender,
        message.FileName,
        message.ContentType,
        message.PayloadBase64,
        message.CreatedUtc)));
});

app.Run();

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

internal sealed class MessageRepository
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly string _dataFilePath;

    public MessageRepository(string dataFilePath)
    {
        _dataFilePath = dataFilePath;
    }

    public async Task AddAsync(StoredMessage message, CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);

        try
        {
            var messages = await ReadAllCoreAsync(cancellationToken);
            messages.Add(message);
            await WriteAllCoreAsync(messages, cancellationToken);
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<IReadOnlyList<StoredMessage>> ListAsync(string? sender, CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);

        try
        {
            var messages = await ReadAllCoreAsync(cancellationToken);
            return ApplySenderFilter(messages, sender)
                .OrderByDescending(message => message.CreatedUtc)
                .ToArray();
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<IReadOnlyList<StoredMessage>> DownloadAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);

        try
        {
            var messages = await ReadAllCoreAsync(cancellationToken);
            var idSet = ids.Count == 0 ? null : ids.ToHashSet();

            return messages
                .Where(message => idSet is null || idSet.Contains(message.Id))
                .OrderBy(message => message.CreatedUtc)
                .ToArray();
        }
        finally
        {
            _mutex.Release();
        }
    }

    private async Task<List<StoredMessage>> ReadAllCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_dataFilePath))
        {
            return [];
        }

        await using var stream = File.OpenRead(_dataFilePath);
        var messages = await JsonSerializer.DeserializeAsync<List<StoredMessage>>(stream, SerializerOptions, cancellationToken);
        return messages ?? [];
    }

    private async Task WriteAllCoreAsync(IReadOnlyCollection<StoredMessage> messages, CancellationToken cancellationToken)
    {
        await using var stream = File.Create(_dataFilePath);
        await JsonSerializer.SerializeAsync(stream, messages, SerializerOptions, cancellationToken);
    }

    private static IEnumerable<StoredMessage> ApplySenderFilter(IEnumerable<StoredMessage> messages, string? sender)
    {
        if (string.IsNullOrWhiteSpace(sender))
        {
            return messages;
        }

        return messages.Where(message =>
            string.Equals(message.Sender, sender.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}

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

internal interface IPublicKeySignatureVerifier
{
    bool Verify(byte[] data, byte[] signature);
}

internal sealed class RsaPublicKeySignatureVerifier : IPublicKeySignatureVerifier
{
    private readonly RSA _rsa = RSA.Create();

    public RsaPublicKeySignatureVerifier(string publicKeyPem)
    {
        _rsa.ImportFromPem(publicKeyPem);
    }

    public bool Verify(byte[] data, byte[] signature)
    {
        return _rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }
}

internal sealed class EcdsaPublicKeySignatureVerifier : IPublicKeySignatureVerifier
{
    private readonly ECDsa _ecdsa = ECDsa.Create();

    public EcdsaPublicKeySignatureVerifier(string publicKeyPem)
    {
        _ecdsa.ImportFromPem(publicKeyPem);
    }

    public bool Verify(byte[] data, byte[] signature)
    {
        return _ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256);
    }
}

internal sealed record RequestSignatureVerificationResult(bool IsValid, string? Error, string? KeyId)
{
    public static RequestSignatureVerificationResult Success(string keyId) => new(true, null, keyId);

    public static RequestSignatureVerificationResult Fail(string error) => new(false, error, null);
}

internal sealed record SignedRequestContext(string KeyId)
{
    public const string ItemName = "SignedRequest";
}

internal static class HttpContextExtensions
{
    public static SignedRequestContext GetSignedRequest(this HttpContext context)
    {
        return context.Items.TryGetValue(SignedRequestContext.ItemName, out var value) && value is SignedRequestContext signedRequest
            ? signedRequest
            : throw new InvalidOperationException("Signed request context is unavailable.");
    }
}

internal sealed class RequestSigningOptions
{
    public const string SectionName = "RequestSigning";

    public int AllowedClockSkewSeconds { get; init; } = 300;

    public List<ApprovedKeyOptions> Keys { get; init; } = [];
}

internal sealed class ApprovedKeyOptions
{
    public string KeyId { get; init; } = string.Empty;

    public string Algorithm { get; init; } = string.Empty;

    public string PublicKeyPem { get; init; } = string.Empty;
}
