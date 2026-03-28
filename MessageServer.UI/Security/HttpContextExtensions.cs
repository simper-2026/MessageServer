namespace MessageServer.UI.Security;

internal static class HttpContextExtensions
{
    public static SignedRequestContext GetSignedRequest(this HttpContext context)
    {
        return context.Items.TryGetValue(SignedRequestContext.ItemName, out var value) && value is SignedRequestContext signedRequest
            ? signedRequest
            : throw new InvalidOperationException("Signed request context is unavailable.");
    }
}
