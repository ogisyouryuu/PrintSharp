using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrintSharp.Documents;
using PrintSharp.Preview.AspNetCore;
using Xunit;

namespace PrintSharp.Api.Tests;

public sealed class DistributedPreviewTests
{
    private static async Task<WebApplication> StartHost(IDistributedCache cache, string ownerKey)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(cache);
        builder.Services.AddPrintSharpPreview(o => o.OwnerResolver = _ => ownerKey);
        builder.Services.AddPrintSharpPreviewDistributedCache();
        var app = builder.Build();
        app.MapPrintSharpPreview();
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task SharedCacheServesAllPartsAcrossHosts()
    {
        using var provider = new ServiceCollection().AddDistributedMemoryCache().BuildServiceProvider();
        var cache = provider.GetRequiredService<IDistributedCache>();
        await using var first = await StartHost(cache, "1:10:42");
        await using var second = await StartHost(cache, "1:10:42");
        await using var other = await StartHost(cache, "1:10:99");
        var store = first.Services.GetRequiredService<IPrintPreviewStore>();
        var document = Document.Create(d => d.Title("日報").Page(p => p.Columns(100).Rows(20).Cell("A1", "確認")));
        var session = await store.CreateAsync(document, "1:10:42");
        using var client = second.GetTestClient();
        using var otherClient = other.GetTestClient();
        string url = "/api/previews/" + session.DocumentId;

        using var page = JsonDocument.Parse(await client.GetStringAsync(url + "/pages/1?schemaVersion=2"));
        var ids = page.RootElement.GetProperty("resourceIds").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.NotEmpty(ids);
        foreach (var suffix in new[] { "", "/pages/1", "/resources?ids=" + string.Join(',', ids), "/text", "/pdf" })
        {
            using var response = await client.GetAsync(url + suffix);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var otherResponse = await otherClient.GetAsync(url + suffix);
            Assert.Equal(HttpStatusCode.NotFound, otherResponse.StatusCode);
        }
        using var deleted = await client.DeleteAsync(url);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var missing = await first.GetTestClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task StringKeyOverloadsWorkWithMemoryStore()
    {
        using var store = new PreviewStore(Microsoft.Extensions.Options.Options.Create(new PrintPreviewOptions()));
        var session = await store.CreateAsync(Document.Create(d => d.Page(p => p.Columns(100).Rows(20).Cell("A1", "ready"))), "1:10:42");
        Assert.NotNull(await store.GetAsync(session.DocumentId, "1:10:42"));
        Assert.Null(await store.GetAsync(session.DocumentId, "1:10:99"));
        Assert.False(await store.DeleteAsync(session.DocumentId, "1:10:99"));
        Assert.True(await store.DeleteAsync(session.DocumentId, "1:10:42"));
        Assert.Null(await store.GetAsync(session.DocumentId, "1:10:42"));
    }
}
