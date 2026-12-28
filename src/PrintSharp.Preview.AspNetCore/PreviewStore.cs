using System.Security.Claims;
using Microsoft.Extensions.Options;
using PrintSharp.Pdf.Preview;

namespace PrintSharp.Preview.AspNetCore;

// キャッシュにはシリアライズ済みデータのみを保持します。
public sealed class PreviewStore : PreviewStoreBase, IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, PreviewEntry> _entries = new();
    private readonly Timer _timer;
    private long _bytes;

    public PreviewStore(IOptions<PrintPreviewOptions> options) : base(options)
    {
        _timer = new(_ => { lock (_gate) Sweep(); }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public override ValueTask<PreviewSession> CreateAsync(PreviewDocument preview, string ownerKey, CancellationToken ct = default)
    {
        var entry = Add(preview, ownerKey, ct);
        return ValueTask.FromResult(new PreviewSession(entry.Id, entry.PageCount, entry.ExpiresAt));
    }

    public PreviewEntry Add(PreviewDocument document, string ownerKey, CancellationToken token)
    {
        var entry = PreviewEntryFactory.Create(document, ownerKey, Options, token);
        lock (_gate)
        {
            Sweep();
            if (_entries.Count >= Options.MaxSessions || _bytes + entry.Size > Options.MaxCacheBytes)
                throw new PreviewException("Preview cache is full. Retry later.", 503);
            _entries.Add(entry.Id, entry);
            _bytes += entry.Size;
        }
        return entry;
    }

    [Obsolete("Use Add with an owner key.")]
    public PreviewEntry Add(PreviewDocument document, ClaimsPrincipal user, CancellationToken token)
        => Add(document, Options.OwnerResolver(user), token);

    public override ValueTask<PreviewEntry?> GetAsync(string documentId, string ownerKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_entries.TryGetValue(documentId, out var entry) || entry.Owner != ownerKey)
                return ValueTask.FromResult<PreviewEntry?>(null);
            if (entry.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                Remove(documentId);
                throw new PreviewException("Preview expired. Create it again.", 410);
            }
            return ValueTask.FromResult<PreviewEntry?>(entry);
        }
    }

    public override ValueTask<bool> DeleteAsync(string documentId, string ownerKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_entries.TryGetValue(documentId, out var entry) || entry.Owner != ownerKey) return ValueTask.FromResult(false);
            Remove(documentId);
            return ValueTask.FromResult(true);
        }
    }

    private void Sweep()
    {
        foreach (var id in _entries.Where(p => p.Value.ExpiresAt <= DateTimeOffset.UtcNow).Select(p => p.Key).ToArray()) Remove(id);
    }
    private void Remove(string id) { if (_entries.Remove(id, out var entry)) _bytes -= entry.Size; }
    public void Dispose() { _timer.Dispose(); lock (_gate) { _entries.Clear(); _bytes = 0; } }
}
