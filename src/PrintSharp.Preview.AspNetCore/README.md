# PrintSharp.Preview.AspNetCore

Reusable preview session storage and endpoints. See [integration guide](https://github.com/ogisyouryuu/PrintSharp/blob/main/doc/canvas-preview.zh-CN.md).

## Asynchronous preview storage

`IPrintPreviewStore` exposes `CreateAsync`, `GetAsync` and `DeleteAsync` with an opaque string owner key and cancellation tokens. Create accepts either a `Document` or a `PreviewDocument`. A missing or mismatched entry returns null from `GetAsync` and false from `DeleteAsync`. The in-memory store can report an expired entry with status 410 before it is swept.

```csharp
var session = await store.CreateAsync(document, ownerKey, ct: cancellationToken);
var entry = await store.GetAsync(session.DocumentId, ownerKey, cancellationToken);
await store.DeleteAsync(session.DocumentId, ownerKey, cancellationToken);
```

The host supplies the key. HTTP endpoints use `PrintPreviewOptions.OwnerResolver` to obtain it from the request principal. Existing synchronous calls remain available as obsolete source-level extension methods. Implementations of the old interface need to migrate to the asynchronous interface.

## Distributed cache

Register your `IDistributedCache` provider, then select the distributed preview store.

```csharp
// ホスト側で IDistributedCache を登録します。
services.AddPrintSharpPreview(options =>
{
    options.OwnerResolver = ResolvePreviewOwner;
});
services.AddPrintSharpPreviewDistributedCache();
```

`DistributedPreviewStore` uses absolute expiration from `TimeToLive`. Each document is checked against `MaxDocumentBytes`. The process-local `MaxSessions` and `MaxCacheBytes` limits apply to the memory store only. Configure shared-cache capacity in the host. The cache interface does not provide atomic read-and-remove operations.

`PreviewEntry.ToSnapshotBytes()` and `PreviewEntry.FromSnapshotBytes()` round-trip the compressed preview parts and PDF. The snapshot format has a version field. A custom store can use these methods with its own backing storage.
