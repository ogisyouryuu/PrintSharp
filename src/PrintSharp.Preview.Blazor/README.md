# PrintSharp.Preview.Blazor

Blazor RCL wrapper for the shared TypeScript Canvas preview. Reference this project from an interactive Blazor application; it targets .NET 11.

```razor
@using PrintSharp.Preview.Blazor

<PrintSharpPreview DocumentId="@documentId"
                  BaseUrl="/api/v1/previews"
                  Height="600px" />
```

Create a session from your Document with `PrintSharp.Preview.AspNetCore` (see the integration guide), or use `PrintSharp.Api`. `BaseUrl` must be reachable by the browser. Static SSR alone does not run this component's JavaScript initialization. Use `RequestHeaders` for bearer tokens and `Credentials="include"` for cross-origin cookies.

`wwwroot/preview.js`, `wwwroot/continuous.js`, `wwwroot/thumbnails.js`, `wwwroot/search.js`, `wwwroot/selection.js`, and `wwwroot/labels.js` are generated from `packages/preview/src` and committed for .NET-only consumers. To update them, run `npm --prefix packages/preview run build` from the repository root. Do not edit the generated files directly.

See the [integration guide](../../doc/canvas-preview.zh-CN.md) for methods, callbacks, lifecycle, caching, and limitations. The NuGet release workflow packages this RCL alongside the other libraries.

Use `ViewMode="continuous"` or `@bind-ViewMode` to enable continuous scrolling. `ViewModeChanged` reports toolbar switches; `SetViewModeAsync` switches through the component reference. Page events in continuous mode track the viewport center. The demo displays the selected mode and verifies both directions of switching.

Use `Thumbnails="true"` or `@bind-Thumbnails` to show the thumbnail sidebar (default: closed). `ThumbnailsChanged` reports toolbar changes; `SetThumbnailsVisibleAsync(bool)` controls it through the component reference. Clicking a thumbnail updates the page in either viewing mode.

Search is available in the toolbar. `SearchChanged` returns a `PreviewSearchState` with Query, Total, Current, Busy, Truncated, and Error. Component methods: `SearchAsync(string)`, `NextSearchResultAsync()`, `PreviousSearchResultAsync()`, `CloseSearchAsync()`. The browser requests the snapshot `/text` endpoint, so proxies must forward it. New snapshots highlight positioned text boxes; older sources fall back to cell content regions.

Text selection defaults to enabled. Use `TextSelection` / `@bind-TextSelection`, `SelectionChanged` (string), `SetTextSelectionAsync(bool)` and `ClearSelectionAsync()`. Use the built-in Copy button or Ctrl+C / Command+C; the button runs directly in the browser to preserve clipboard user activation. Selection is limited to mounted pages and can be cleared when virtualization releases a page.

`Labels` is a strongly typed `PreviewLabels` object (for example, `new() { Loading = "Loading…" }`). Built-in locales: English, Japanese, simplified/traditional Chinese and Korean; unknown languages fall back to English. `GetPdfUrl("report.pdf")` sets the download filename. `DeleteOnDispose="true"` deletes the old session on disposal or document changes using the same authentication settings; the default is false and TTL remains the fallback after disconnect.

## Module URL and host printing

`ModuleUrl` defaults to `./_content/PrintSharp.Preview.Blazor/preview.js`. Set it to the URL resolved by the host when using fingerprinted static assets or a custom asset location. The module's relative imports must also be available beside it. For a subdirectory deployment, configure the host's base URL (for example, `/pms/`) and ensure the static assets are served under that base. Configure `BaseUrl` separately for the preview API.

```razor
<PrintSharpPreview @ref="_preview" DocumentId="@documentId"
                   BaseUrl="api/previews" ModuleUrl="@previewModuleUrl"
                   OnPrintRequested="PrintOnDeviceAsync" />
```

When `OnPrintRequested` has a delegate, the default toolbar shows a Print button. The host handles the callback and chooses how to print. Set `Labels.Print` to customize the button text. No print button is shown by default. With `Toolbar="false"`, call `OpenSearchAsync()` and `CloseSearchAsync()` through the component reference after `Ready` to control the built-in search bar.
