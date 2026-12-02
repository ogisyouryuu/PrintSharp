namespace PrintSharp.Cells;

internal sealed record GroupSum(int Column, object? Value, int Level = 0, int Index = 0, int FullRowCount = 0);
