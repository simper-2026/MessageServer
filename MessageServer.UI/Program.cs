using MessageServer.UI.Model;
using MessageServer.UI.Security;
using System.Diagnostics;

var builder = WebApplication.CreateBuilder(args);

var dataDirectory = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
var dataFilePath = Path.Combine(dataDirectory, "messages.json");
var keyStoreDirectory = Path.Combine(builder.Environment.ContentRootPath, "KeyStore");
var approvedKeysSnapshotPath = Path.Combine(dataDirectory, "approved-keys.json");
Directory.CreateDirectory(dataDirectory);
Directory.CreateDirectory(keyStoreDirectory);

builder.Services.Configure<RequestSigningOptions>(options =>
{
    builder.Configuration.GetSection(RequestSigningOptions.SectionName).Bind(options);
    options.PublicKeyDirectoryPath = string.IsNullOrWhiteSpace(options.PublicKeyDirectoryPath) ? keyStoreDirectory : options.PublicKeyDirectoryPath;
    options.ApprovedKeysSnapshotPath = string.IsNullOrWhiteSpace(options.ApprovedKeysSnapshotPath) ? approvedKeysSnapshotPath : options.ApprovedKeysSnapshotPath;
});
builder.Services.AddSingleton<FileSystemApprovedKeyStore>();
builder.Services.AddSingleton<RequestSignatureVerifier>();
builder.Services.AddSingleton(new MessageRepository(dataFilePath));

var app = builder.Build();
var logger = app.Logger;

app.Use(async (context, next) =>
{
    var stopwatch = Stopwatch.StartNew();

    try
    {
        await next();
    }
    finally
    {
        stopwatch.Stop();

        var signedRequest = context.Items.TryGetValue(SignedRequestContext.ItemName, out var value)
            ? value as SignedRequestContext
            : null;

        logger.LogInformation(
            "HTTP {Method} {Path}{Query} -> {StatusCode} in {ElapsedMs} ms (keyId: {KeyId})",
            context.Request.Method,
            context.Request.Path.Value,
            context.Request.QueryString.Value,
            context.Response.StatusCode,
            stopwatch.ElapsedMilliseconds,
            signedRequest?.KeyId ?? "anonymous");
    }
});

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
