namespace Scankastl.Web;

public static class SameOriginCheck
{
    /// <summary>
    /// Rejects changes that another website makes a visitor's browser send. Browsers always add an Origin header to
    /// those. Requests without one do not come from a web page and are allowed.
    /// </summary>
    public static IApplicationBuilder UseSameOriginCheck(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var request = context.Request;
        var changes = !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method);
        if (changes && !IsSameOrigin(request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new ErrorView("Changes are only accepted from Scankastl's own page."));
            return;
        }
        await next(context);
    });

    private static bool IsSameOrigin(HttpRequest request)
    {
        if (request.Headers["Sec-Fetch-Site"].ToString() is not ("" or "same-origin" or "none")) return false;
        var origin = request.Headers.Origin.ToString();
        if (origin.Length == 0) return true;
        // The scheme is not compared, because a proxy may add HTTPS without telling. The port is part of the host.
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            && string.Equals(uri.Authority, new Uri($"{uri.Scheme}://{request.Host}").Authority, StringComparison.OrdinalIgnoreCase);
    }
}
