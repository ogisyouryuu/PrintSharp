using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PrintSharp.Documents;
using PrintSharp.Preview.AspNetCore;
using Xunit;

namespace PrintSharp.Api.Tests;

public sealed class PreviewSnapshotTests
{
    [Fact]
    public async Task SnapshotRoundTripPreservesAllPreviewParts()
    {
        using var store = new PreviewStore(Options.Create(new PrintPreviewOptions()));
        var session = await store.CreateAsync(Document.Create(d => d.Title("日報").Page(p => p.Columns(100).Rows(20).Cell("A1", "確認"))), "owner");
        var original = (await store.GetAsync(session.DocumentId, "owner"))!;
        var restored = PreviewEntry.FromSnapshotBytes(original.ToSnapshotBytes());

        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(original.Revision, restored.Revision);
        Assert.Equal(original.ExpiresAt, restored.ExpiresAt);
        Assert.Equal(original.Owner, restored.Owner);
        Assert.Equal(original.FileName, restored.FileName);
        Assert.Equal(original.Size, restored.Size);
        Assert.Equal(original.Pdf, restored.Pdf);
        Assert.Equal(original.ManifestBytes(true), restored.ManifestBytes(true));
        Assert.Equal(original.Text(true), restored.Text(true));
        for (int page = 1; page <= original.PageCount; page++)
        {
            Assert.Equal(original.Page(page, true), restored.Page(page, true));
            Assert.Equal(original.Page(page, false), restored.Page(page, false));
        }

        var invalid = JsonNode.Parse(original.ToSnapshotBytes())!;
        invalid["Version"] = 99;
        Assert.Throws<InvalidDataException>(() => PreviewEntry.FromSnapshotBytes(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(invalid)));
    }

    [Fact]
    public async Task TwoSnapshotCachesShareWritesAndRemovals()
    {
        using var provider = new ServiceCollection().AddDistributedMemoryCache().AddPrintSharpPreviewSnapshotCache().BuildServiceProvider();
        var backend = provider.GetRequiredService<IDistributedCache>();
        var first = provider.GetRequiredService<DistributedPreviewSnapshotCache>();
        var second = new DistributedPreviewSnapshotCache(backend);
        using var store = new PreviewStore(Options.Create(new PrintPreviewOptions()));
        var session = await store.CreateAsync(Document.Create(d => d.Page(p => p.Columns(100).Rows(20).Cell("A1", "ready"))), "owner");
        var entry = (await store.GetAsync(session.DocumentId, "owner"))!;

        Assert.Null(await second.ReadAsync(entry.Id));
        await first.WriteAsync(entry);
        var restored = await second.ReadAsync(entry.Id);
        Assert.NotNull(restored);
        Assert.Equal(entry.Pdf, restored.Pdf);
        Assert.Equal(entry.Page(1, false), restored.Page(1, false));
        await second.RemoveAsync(entry.Id);
        Assert.Null(await first.ReadAsync(entry.Id));
    }
}
