// プレビューの圧縮済みスナップショットを共有キャッシュに保存します。
using Microsoft.Extensions.Caching.Distributed;

namespace PrintSharp.Preview.AspNetCore;

public sealed class DistributedPreviewSnapshotCache(IDistributedCache cache)
{
    private const string Prefix = "PrintSharp:Preview:Snapshot:v1:";

    public async ValueTask WriteAsync(PreviewEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var options = new DistributedCacheEntryOptions { AbsoluteExpiration = entry.ExpiresAt };
        await cache.SetAsync(Prefix + entry.Id, entry.ToSnapshotBytes(), options, ct).ConfigureAwait(false);
    }

    public async ValueTask<PreviewEntry?> ReadAsync(string documentId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(documentId);
        var bytes = await cache.GetAsync(Prefix + documentId, ct).ConfigureAwait(false);
        return bytes is null ? null : PreviewEntry.FromSnapshotBytes(bytes);
    }

    public async ValueTask RemoveAsync(string documentId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(documentId);
        await cache.RemoveAsync(Prefix + documentId, ct).ConfigureAwait(false);
    }
}
