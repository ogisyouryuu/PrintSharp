using System.Security.Claims;
using Microsoft.Extensions.Options;
using PrintSharp.Documents;
using PrintSharp.Pdf;
using PrintSharp.Pdf.Preview;

namespace PrintSharp.Preview.AspNetCore;

// 既存の同期呼び出しで使用する所有者変換を保持します。
internal interface ILegacyPreviewOwnerResolver
{
    string ResolveOwner(ClaimsPrincipal owner);
}

public abstract class PreviewStoreBase(IOptions<PrintPreviewOptions> options) : IPrintPreviewStore, ILegacyPreviewOwnerResolver
{
    protected PrintPreviewOptions Options { get; } = options.Value;
    string ILegacyPreviewOwnerResolver.ResolveOwner(ClaimsPrincipal owner) => Options.OwnerResolver(owner);

    public ValueTask<PreviewSession> CreateAsync(Document document, string ownerKey, PdfRenderOptions? options = null, CancellationToken ct = default)
        => CreateAsync(SkiaPdfRenderer.Instance.CreatePreview(document, options, ct), ownerKey, ct);
    public abstract ValueTask<PreviewSession> CreateAsync(PreviewDocument preview, string ownerKey, CancellationToken ct = default);
    public abstract ValueTask<PreviewEntry?> GetAsync(string documentId, string ownerKey, CancellationToken ct = default);
    public abstract ValueTask<bool> DeleteAsync(string documentId, string ownerKey, CancellationToken ct = default);
}

public static class PreviewStoreCompatibilityExtensions
{
    private static string Resolve(IPrintPreviewStore store, ClaimsPrincipal owner)
        => store is ILegacyPreviewOwnerResolver resolver ? resolver.ResolveOwner(owner) : new PrintPreviewOptions().OwnerResolver(owner);

    [Obsolete("Use CreateAsync with an owner key.")]
    public static PreviewSession Create(this IPrintPreviewStore store, Document document, ClaimsPrincipal owner, PdfRenderOptions? options = null, CancellationToken ct = default)
        => store.CreateAsync(document, Resolve(store, owner), options, ct).GetAwaiter().GetResult();
    [Obsolete("Use CreateAsync with an owner key.")]
    public static PreviewSession Create(this IPrintPreviewStore store, PreviewDocument preview, ClaimsPrincipal owner, CancellationToken ct = default)
        => store.CreateAsync(preview, Resolve(store, owner), ct).GetAwaiter().GetResult();
    [Obsolete("Use GetAsync with an owner key.")]
    public static PreviewEntry Get(this IPrintPreviewStore store, string documentId, ClaimsPrincipal owner)
        => store.GetAsync(documentId, Resolve(store, owner)).GetAwaiter().GetResult()
            ?? throw new PreviewException("Preview is missing or expired. Create it again.", 404);
    [Obsolete("Use DeleteAsync with an owner key.")]
    public static bool Delete(this IPrintPreviewStore store, string documentId, ClaimsPrincipal owner)
        => store.DeleteAsync(documentId, Resolve(store, owner)).GetAwaiter().GetResult();

    [Obsolete("Use CreateAsync.")]
    public static PreviewSession Create(this IPrintPreviewStore store, Document document, string ownerKey, PdfRenderOptions? options = null, CancellationToken ct = default)
        => store.CreateAsync(document, ownerKey, options, ct).GetAwaiter().GetResult();
    [Obsolete("Use CreateAsync.")]
    public static PreviewSession Create(this IPrintPreviewStore store, PreviewDocument preview, string ownerKey, CancellationToken ct = default)
        => store.CreateAsync(preview, ownerKey, ct).GetAwaiter().GetResult();
    [Obsolete("Use GetAsync.")]
    public static PreviewEntry Get(this IPrintPreviewStore store, string documentId, string ownerKey)
        => store.GetAsync(documentId, ownerKey).GetAwaiter().GetResult()
            ?? throw new PreviewException("Preview is missing or expired. Create it again.", 404);
    [Obsolete("Use DeleteAsync.")]
    public static bool Delete(this IPrintPreviewStore store, string documentId, string ownerKey)
        => store.DeleteAsync(documentId, ownerKey).GetAwaiter().GetResult();
}
