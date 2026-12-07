using ClosedXML.Excel;

namespace STTproject.Features.Admin.ImportTemplate.Services;

// One possible header block on a worksheet.
public sealed class HeaderCandidate
{
    public int Row { get; init; }
    public int RowCount { get; init; }

    // Normalized header text -> source columns (1-based, left to right).
    public IReadOnlyDictionary<string, List<int>> Columns { get; init; } = new Dictionary<string, List<int>>();

    // The distinct normalized headers on this block.
    public IEnumerable<string> Keys => Columns.Keys;

    public bool HasDuplicates => Columns.Values.Any(c => c.Count > 1);
}

// Everything the matcher needs to know about one worksheet, read once and cached.
public sealed class WorksheetInspection
{
    private readonly Dictionary<int, string[]> _rows = new();
    private readonly Dictionary<(int Row, int Count), HeaderCandidate> _candidates = new();

    public WorksheetInspection(IXLWorksheet worksheet, int? visibleOrdinal)
    {
        Worksheet = worksheet;
        VisibleOrdinal = visibleOrdinal;
        Visibility = worksheet.Visibility;
        LastRow = worksheet.LastRowUsed()?.RowNumber() ?? 0;
        LastCol = worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;
    }

    public IXLWorksheet Worksheet { get; }

    // Position in the workbook, counting hidden sheets (what ClosedXML calls Position).
    public int SheetIndex => Worksheet.Position;

    public string Name => Worksheet.Name;
    public XLWorksheetVisibility Visibility { get; }

    // Hidden and very-hidden sheets are never matched automatically.
    public bool IsVisible => Visibility == XLWorksheetVisibility.Visible;

    // 1-based position among visible sheets only; null for hidden ones.
    public int? VisibleOrdinal { get; }

    public int LastRow { get; }
    public int LastCol { get; }
    public bool IsEmpty => LastRow == 0 || LastCol == 0;

    // Cell text for one row, columns 1..LastCol, merged cells resolved to the merged range's first cell.
    private string[] RowTexts(int row)
    {
        if (_rows.TryGetValue(row, out var cached)) return cached;

        var texts = new string[LastCol];
        for (var c = 1; c <= LastCol; c++)
        {
            var cell = Worksheet.Cell(row, c);
            if (cell.IsMerged()) cell = cell.MergedRange().FirstCell();
            texts[c - 1] = CellReader.Text(cell);
        }
        return _rows[row] = texts;
    }

    // Same result as TemplateSheetResolver.HeaderText, without re-reading cells.
    public string HeaderText(int firstRow, int rowCount, int col)
    {
        if (col < 1 || col > LastCol) return "";

        var parts = new List<string>();
        for (var r = firstRow; r < firstRow + rowCount; r++)
        {
            var t = RowTexts(r)[col - 1];
            if (t.Length == 0) continue;
            if (parts.Count > 0 && string.Equals(parts[^1], t, StringComparison.OrdinalIgnoreCase)) continue;
            parts.Add(t);
        }
        return string.Join(" ", parts);
    }

    // The header block that starts on row and spans rowCount rows.
    public HeaderCandidate GetCandidate(int row, int rowCount)
    {
        rowCount = Math.Max(1, rowCount);
        if (_candidates.TryGetValue((row, rowCount), out var cached)) return cached;

        var columns = new Dictionary<string, List<int>>();
        if (!IsEmpty)
        {
            for (var c = 1; c <= LastCol; c++)
            {
                var key = TemplateSheetResolver.Norm(HeaderText(row, rowCount, c));
                if (key.Length == 0) continue;
                if (!columns.TryGetValue(key, out var list)) columns[key] = list = new List<int>();
                list.Add(c);
            }
        }

        return _candidates[(row, rowCount)] = new HeaderCandidate { Row = row, RowCount = rowCount, Columns = columns };
    }

    // Every row in the first scanRows that has at least one header text, read as a block of rowCount rows.
    public IReadOnlyList<HeaderCandidate> ScanCandidates(int rowCount, int scanRows = TemplateSheetResolver.HeaderScanRows)
    {
        if (IsEmpty) return Array.Empty<HeaderCandidate>();

        var list = new List<HeaderCandidate>();
        for (var row = 1; row <= Math.Min(LastRow, scanRows); row++)
        {
            var cand = GetCandidate(row, rowCount);
            if (cand.Columns.Count > 0) list.Add(cand);
        }
        return list;
    }
}

public static class WorkbookInspector
{
    // Inspects every worksheet, hidden ones included (so they can be reported), in workbook order.
    public static List<WorksheetInspection> Inspect(XLWorkbook workbook)
    {
        var result = new List<WorksheetInspection>();
        var visible = 0;

        foreach (var ws in workbook.Worksheets)
        {
            var isVisible = ws.Visibility == XLWorksheetVisibility.Visible;
            result.Add(new WorksheetInspection(ws, isVisible ? ++visible : null));
        }
        return result;
    }
}