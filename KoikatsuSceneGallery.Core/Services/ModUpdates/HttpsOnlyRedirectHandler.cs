using System.Net;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>
/// Enforces HTTPS for every outgoing mod-update request and every redirect hop, and strips
/// <c>Authorization</c> headers if a redirect crosses host or port boundaries.
/// </summary>
internal sealed class HttpsOnlyRedirectHandler : DelegatingHandler
{
    private const int MaxRedirects = 10;

    public HttpsOnlyRedirectHandler(HttpMessageHandler innerHandler)
        : base(innerHandler)
    {
    }

    internal static bool IsHttps(Uri? uri)
        => uri is { IsAbsoluteUri: true }
           && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        EnsureHttpsRequest(request);
        var current = request;
        for (var redirects = 0; ; redirects++)
        {
            var response = base.Send(current, cancellationToken);
            if (!TryAdvanceRedirect(request, ref current, response, redirects, out var next))
                return response;
            current = next;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        EnsureHttpsRequest(request);
        var current = request;
        for (var redirects = 0; ; redirects++)
        {
            var response = await base.SendAsync(current, cancellationToken).ConfigureAwait(false);
            if (!TryAdvanceRedirect(request, ref current, response, redirects, out var next))
                return response;
            current = next;
        }
    }

    private static void EnsureHttpsRequest(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsHttps(request.RequestUri))
            throw new HttpRequestException($"Only HTTPS URLs are allowed for mod updates (got '{request.RequestUri}').");
    }

    private static bool TryAdvanceRedirect(
        HttpRequestMessage original,
        ref HttpRequestMessage current,
        HttpResponseMessage response,
        int redirects,
        out HttpRequestMessage next)
    {
        response.RequestMessage ??= current;
        if (!IsRedirect(response.StatusCode) || response.Headers.Location is not { } location)
        {
            if (!ReferenceEquals(current, original))
                current.Dispose();
            next = null!;
            return false;
        }

        var currentUri = current.RequestUri!;
        var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
        response.Dispose();

        if (!IsHttps(nextUri))
        {
            if (!ReferenceEquals(current, original))
                current.Dispose();
            throw new HttpRequestException($"Refusing redirect to non-HTTPS URL '{nextUri}'.");
        }

        if (redirects >= MaxRedirects)
        {
            if (!ReferenceEquals(current, original))
                current.Dispose();
            throw new HttpRequestException($"Too many redirects while requesting '{original.RequestUri}'.");
        }

        next = BuildRedirectRequest(current, response.StatusCode, nextUri);
        if (!ReferenceEquals(current, original))
            current.Dispose();
        return true;
    }

    private static HttpRequestMessage BuildRedirectRequest(
        HttpRequestMessage current,
        HttpStatusCode statusCode,
        Uri nextUri)
    {
        var nextMethod = statusCode == HttpStatusCode.SeeOther
            && current.Method != HttpMethod.Get
            && current.Method != HttpMethod.Head
            ? HttpMethod.Get
            : current.Method;

        var next = new HttpRequestMessage(nextMethod, nextUri);
        var sameAuthority = SameAuthority(current.RequestUri!, nextUri);
        foreach (var header in current.Headers)
        {
            if (!sameAuthority && string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
                continue;
            next.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (nextMethod == current.Method && current.Content is not null)
        {
            next.Content = current.Content;
            current.Content = null;
        }

        return next;
    }

    private static bool IsRedirect(HttpStatusCode statusCode)
        => (int)statusCode is 301 or 302 or 303 or 307 or 308;

    private static bool SameAuthority(Uri a, Uri b)
        => string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;
}
