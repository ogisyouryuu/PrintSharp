using System.Globalization;
using System.Text;
using SkiaSharp;
using Topten.RichTextKit;

namespace PrintSharp.Pdf;

/// <summary>同梱フォントを一度だけ読み込み、OS のフォント検索に依存しない組版を提供します。</summary>
public sealed class NotoFontRegistry : FontMapper, IDisposable
{
    private static readonly Lazy<NotoFontRegistry> Shared = new(() => new(Path.Combine(AppContext.BaseDirectory, "Fonts")));
    private readonly Dictionary<(string Family, bool Bold), SKTypeface> _faces = new();
    private readonly Dictionary<(string Family, bool Bold), SKFont> _fonts = new();
    private static readonly string[] Families = ["NotoSansCJKjp", "NotoSerifCJKjp", "NotoSansArabic", "NotoSans"];

    /// <summary>アプリケーション出力先の Fonts を共有します。</summary>
    public static new NotoFontRegistry Default => Shared.Value;

    /// <summary>指定したフォルダーから Noto フォントを読み込みます。</summary>
    public NotoFontRegistry(string directory) : this(directory, null) { }

    /// <summary>指定したフォントファミリーのみを読み込みます。</summary>
    public NotoFontRegistry(string directory, IEnumerable<string>? families)
    {
        try
        {
            foreach (var family in (families ?? Families.Where(f => File.Exists(Path.Combine(directory, $"{f}-Regular.{(f.Contains("CJK") ? "otf" : "ttf")}")))).Distinct())
                foreach (var bold in new[] { false, true })
                {
                    string extension = family.Contains("CJK", StringComparison.Ordinal) ? "otf" : "ttf";
                    string path = Path.Combine(directory, $"{family}-{(bold ? "Bold" : "Regular")}.{extension}");
                    if (!File.Exists(path)) throw new FileNotFoundException($"Noto font not found. Install {PackageFor(family)} or supply both Regular and Bold font files.", path);
                    var face = SKTypeface.FromFile(path) ?? throw new InvalidDataException($"Invalid font: {path}");
                    _faces.Add((family, bold), face);
                    _fonts.Add((family, bold), new(face));
                }
        }
        catch { Dispose(); throw; }
        if (_faces.Count == 0) throw new FileNotFoundException("No Noto fonts found. Install PrintSharp.Fonts.NotoSans or PrintSharp.Fonts.Noto, or provide a font directory.", directory);
    }

    /// <inheritdoc/>
    public override SKTypeface TypefaceFromStyle(IStyle style, bool ignoreFontVariants) =>
        _faces[(AvailableFamily(style.FontFamily), style.FontWeight >= 600)];

    /// <summary>論理フォント名を同梱フォントの名前に正規化します。</summary>
    public static string NormalizeFamily(string? family) => family?.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant() switch
    {
        "notoserifcjkjp" or "msmincho" or "ｍｓ明朝" or "yumincho" or "游明朝" or "timesnewroman" => "NotoSerifCJKjp",
        "notosansarabic" => "NotoSansArabic",
        "notosans" => "NotoSans",
        _ => "NotoSansCJKjp"
    };

    /// <summary>結合文字を分断せず、各書記素を実際のグリフ収録状況で解決します。</summary>
    public IEnumerable<(string Text, string Family)> ResolveRuns(string text, string? family, bool bold,
        MissingGlyphBehavior missingGlyphBehavior = MissingGlyphBehavior.Replace, Action<MissingGlyphDiagnostic>? onMissingGlyph = null)
    {
        string preferred = AvailableFamily(family);
        string[] candidates = [preferred, .. _faces.Keys.Select(k => k.Family).Distinct().Where(f => f != preferred)];
        var elements = StringInfo.GetTextElementEnumerator(text);
        var run = new StringBuilder();
        string? current = null;
        while (elements.MoveNext())
        {
            string originalElement = elements.GetTextElement();
            string element = string.Concat(originalElement.EnumerateRunes().Where(r => !IsVariationSelector(r)).Select(r => r.ToString()));
            if (element.Length == 0) continue;
            string resolved = element;
            var selected = FindFamily(resolved, candidates, bold);
            if (selected is null && missingGlyphBehavior == MissingGlyphBehavior.Throw)
                throw new InvalidOperationException($"Installed Noto fonts do not cover text element: {originalElement} ({string.Join(", ", originalElement.EnumerateRunes().Select(FormatCodePoint))}).");
            if (selected is null)
            {
                string compatible = element.Normalize(NormalizationForm.FormKC);
                selected = FindFamily(compatible, candidates, bold);
                if (selected is not null) resolved = compatible;
                else
                {
                    var cleaned = new StringBuilder();
                    foreach (var rune in compatible.EnumerateRunes())
                        if (!IsVariationSelector(rune) && !IsCombiningMark(rune)) cleaned.Append(rune.ToString());
                    resolved = cleaned.ToString();
                    selected = resolved.Length > 0 ? FindFamily(resolved, candidates, bold) : preferred;
                    if (selected is null)
                    {
                        resolved = "□";
                        selected = FindFamily(resolved, candidates, bold) ?? preferred;
                    }
                }
                onMissingGlyph?.Invoke(new(originalElement, string.Join(", ", originalElement.EnumerateRunes().Select(FormatCodePoint)), resolved));
            }
            if (resolved.Length == 0) continue;
            if (current != selected && run.Length > 0)
            {
                yield return (run.ToString(), current!);
                run.Clear();
            }
            current = selected;
            run.Append(resolved);
        }
        if (run.Length > 0) yield return (run.ToString(), current!);
    }

    private static string PackageFor(string family) => family switch
    {
        "NotoSansCJKjp" => "PrintSharp.Fonts.NotoSansCjk",
        "NotoSerifCJKjp" => "PrintSharp.Fonts.NotoSerifCjk",
        _ => "PrintSharp.Fonts." + family
    };

    private string AvailableFamily(string? family)
    {
        string normalized = NormalizeFamily(family);
        return _faces.ContainsKey((normalized, false)) ? normalized : _faces.Keys.First().Family;
    }

    private SKFont GetFont(string family, bool bold) => _fonts[(family, bold)];

    private string? FindFamily(string text, IEnumerable<string> candidates, bool bold) => candidates.FirstOrDefault(candidate =>
        text.EnumerateRunes().All(r => IsLayoutControl(r) || IsVariationSelector(r) || GetFont(candidate, bold).GetGlyph(r.Value) != 0));

    private static bool IsCombiningMark(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark;

    private static bool IsVariationSelector(Rune rune) => rune.Value is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF;

    private static string FormatCodePoint(Rune rune) => $"U+{rune.Value:X4}";

    private static bool IsLayoutControl(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    /// <summary>所有するネイティブフォントを解放します。</summary>
    public void Dispose()
    {
        foreach (var font in _fonts.Values) font.Dispose();
        _fonts.Clear();
        foreach (var face in _faces.Values) face.Dispose();
        _faces.Clear();
    }
}
