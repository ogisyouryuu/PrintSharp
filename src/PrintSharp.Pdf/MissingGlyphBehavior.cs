namespace PrintSharp.Pdf;

/// <summary>フォントに存在しない文字の処理方法です。</summary>
public enum MissingGlyphBehavior
{
    /// <summary>互換分解または代替文字に置き換えて出力します。</summary>
    Replace,
    /// <summary>不足文字を例外として通知します。</summary>
    Throw
}

/// <summary>フォントに存在しない文字の置換情報です。</summary>
public sealed record MissingGlyphDiagnostic(string OriginalText, string CodePoints, string Replacement);
