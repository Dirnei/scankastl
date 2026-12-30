namespace Scankastl.Web;

public static class WebPage
{
    /// <summary>Serves the web page. Everything comes from the station itself, so nothing else may be loaded.</summary>
    public static void UsePage(this WebApplication app)
    {
        app.Use((context, next) =>
        {
            // The last part keeps other websites from showing the page in a frame and tricking visitors into clicking.
            context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return next(context);
        });
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            // Browsers ask whether a file has changed, so an update of the station is visible right away.
            OnPrepareResponse = file => file.Context.Response.Headers.CacheControl = "no-cache"
        });
    }
}
