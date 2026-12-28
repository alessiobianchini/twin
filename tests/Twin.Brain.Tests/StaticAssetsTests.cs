using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Twin.Brain;

namespace Twin.Brain.Tests;

public class StaticAssetsTests
{
    [Fact]
    public void The_ui_files_are_revalidated_on_every_load()
    {
        var http = new DefaultHttpContext();
        var file = new NotFoundFileInfo("index.html");

        StaticAssets.Options().OnPrepareResponse!(new StaticFileResponseContext(http, file));

        Assert.Equal("no-cache", http.Response.Headers.CacheControl.ToString());
    }
}
