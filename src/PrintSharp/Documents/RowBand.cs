namespace PrintSharp.Documents;

internal readonly record struct RowBand(
    int Start, int HeaderEnd, int FooterStart, int End,
    bool RepeatHeader, bool KeepTogether, bool KeepHeader, bool KeepFooter,
    bool IsGroup = false, int Level = 0, int Index = 0)
{
    public RowBand Offset(int offset) => this with
    {
        Start = Start + offset,
        HeaderEnd = HeaderEnd + offset,
        FooterStart = FooterStart + offset,
        End = End + offset
    };
}

/// <summary>ページに含まれるグループ本体の範囲です。行番号は元の論理ページ上の 0 基準です。</summary>
public sealed record PageGroupRange(int Level, int GroupIndex, int StartRow, int RowCount)
{
    /// <summary>子グループの見出しとフッターを除いた論理行範囲です。</summary>
    public IReadOnlyList<PageRowRange> DetailRanges { get; init; } = [];
}

/// <summary>論理ページ上の 0 基準の連続行範囲です。</summary>
public sealed record PageRowRange(int StartRow, int RowCount);
