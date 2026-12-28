using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace Twin.Brain;

/// <summary>
/// How the desktop UI files are served. They carry an ETag but no lifetime, so a browser may keep an old
/// index.html for hours after an update while loading a new app.js: "no-cache" makes it revalidate every time
/// (a cheap 304 when nothing changed).
/// </summary>
public static class StaticAssets
{
    public static StaticFileOptions Options() => new() { OnPrepareResponse = Revalidate };

    public static void Revalidate(StaticFileResponseContext context) =>
        context.Context.Response.Headers[HeaderNames.CacheControl] = "no-cache";
}
