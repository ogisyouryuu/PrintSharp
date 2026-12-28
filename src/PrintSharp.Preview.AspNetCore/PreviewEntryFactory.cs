using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using PrintSharp.Pdf.Preview;

namespace PrintSharp.Preview.AspNetCore;

// 圧縮済みデータの生成を各保存方式で共有します。
internal static class PreviewEntryFactory
{
    internal static PreviewEntry Create(PreviewDocument document, string ownerKey, PrintPreviewOptions options, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(ownerKey);
        string id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        string revision = Guid.NewGuid().ToString("N");
        var expires = DateTimeOffset.UtcNow.Add(options.TimeToLive);
        var pages = new List<byte[]>();
        long size = 0;
        foreach (var page in document.Pages)
        {
            token.ThrowIfCancellationRequested();
            var bytes = PreviewJson.SerializePage(document, page.PageNumber, id, revision);
            size += bytes.Length;
            pages.Add(bytes);
        }
        var pdf = document.ToPdfBytes(token);
        size += pdf.Length;
        token.ThrowIfCancellationRequested();
        var manifest = PreviewJson.SerializeManifest(document, id, revision, expires);
        size += manifest.Length;
        var textIndex = PreviewJson.SerializeTextIndex(document, id, revision);
        size += textIndex.Length;
        var entry = new PreviewEntry(id, revision, expires, ownerKey, pages.ToArray(), pdf, manifest, size, textIndex)
            { FileName = PdfFileName.Sanitize(document.Title) };
        token.ThrowIfCancellationRequested();
        if (entry.Size > options.MaxDocumentBytes)
            throw new PreviewException("Preview exceeds the configured size limit.", 413);
        return entry;
    }
}
