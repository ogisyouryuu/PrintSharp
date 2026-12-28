using Microsoft.Extensions.Options;
using PrintSharp.Pdf.Preview;

namespace PrintSharp.Preview.AspNetCore;

public sealed class DistributedPreviewStore(IOptions<PrintPreviewOptions> options, DistributedPreviewSnapshotCache cache)
    : PreviewStoreBase(options)
{
    public override async ValueTask<PreviewSession> CreateAsync(PreviewDocument preview, string ownerKey, CancellationToken ct = default)
    {
        var entry = PreviewEntryFactory.Create(preview, ownerKey, Options, ct);
        await cache.WriteAsync(entry, ct).ConfigureAwait(false);
        return new(entry.Id, entry.PageCount, entry.ExpiresAt);
    }

    public override async ValueTask<PreviewEntry?> GetAsync(string documentId, string ownerKey, CancellationToken ct = default)
    {
        var entry = await cache.ReadAsync(documentId, ct).ConfigureAwait(false);
        return entry is not null && entry.Owner == ownerKey && entry.ExpiresAt > DateTimeOffset.UtcNow ? entry : null;
    }

    public override async ValueTask<bool> DeleteAsync(string documentId, string ownerKey, CancellationToken ct = default)
    {
        if (await GetAsync(documentId, ownerKey, ct).ConfigureAwait(false) is null) return false;
        await cache.RemoveAsync(documentId, ct).ConfigureAwait(false);
        return true;
    }
}
