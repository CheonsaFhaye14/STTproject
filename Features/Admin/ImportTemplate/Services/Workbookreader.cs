using ClosedXML.Excel;
using STTproject.Features.Admin.ImportTemplate.DTOs;
using STTproject.Features.User.SalesInvoice.DTOs;
using STTproject.Models;

namespace STTproject.Features.Admin.ImportTemplate.Services;

// One row as the importer sees it: a physical row plus the template's field mapping for its sheet.
public sealed class LogicalRow
{
    private readonly IReadOnlyDictionary<string, int> _columns;
    private readonly IReadOnlyDictionary<string, ImportTemplateColumnEditDto> _rules;

    internal LogicalRow(ResolvedWorksheet sheet, IXLRow row)
    {
        Sheet = sheet;
        Row = row;
        _columns = sheet.Columns!.Headers;
        _rules = sheet.Columns.Columns;
    }

    public ResolvedWorksheet Sheet { get; }

    // The physical row this logical row was read from.
    public IXLRow Row { get; }

    // Worksheet position in the original workbook (1-based, hidden sheets counted).
    public int SheetIndex => Sheet.Inspection.SheetIndex;
    public int RowNumber => Row.RowNumber();

    // Where this row came from.
    public SourceRowKey Source => new(SheetIndex, RowNumber);

    // The fields this row can supply, in column order of its sheet's resolution.
    public IEnumerable<string> FieldKeys => _columns.Keys;

    public bool Has(string field) => _columns.ContainsKey(field);

    // The cell a field is read from, or null when the field isn't mapped.
    public IXLCell? Cell(string field) => _columns.TryGetValue(field, out var column) ? Row.Cell(column) : null;

    // The template's "how to read it" rule for a field, or null when the field isn't mapped.
    public ImportTemplateColumnEditDto? Rule(string field) => _rules.TryGetValue(field, out var rule) ? rule : null;
}

// The logical rows of a workbook, in a fixed order: sheets in workbook order, rows ascending.
public sealed class WorkbookRows
{
    public WorkbookRows(IReadOnlyList<ResolvedWorksheet> sheets, int maxRows, string importType = "SalesInvoice")
    {
        Sheets = sheets;
        LineSheets = sheets.Where(s => WorkbookReader.IsLineBearing(s, importType)).ToList();
        MaxRows = maxRows;
    }

    // Every sheet given, in workbook order, header-only sheets included.
    public IReadOnlyList<ResolvedWorksheet> Sheets { get; }

    // The sheets whose rows are read: the ones that carry line data.
    public IReadOnlyList<ResolvedWorksheet> LineSheets { get; }

    // Data rows to examine across all line-bearing sheets, blank rows included.
    public int MaxRows { get; }

    public IEnumerable<LogicalRow> Rows()
    {
        var budget = (long)MaxRows;

        foreach (var sheet in LineSheets)
        {
            var worksheet = sheet.Worksheet;
            var lastRow = sheet.Inspection.LastRow;

            for (var rowNumber = sheet.FirstDataRow; rowNumber <= lastRow; rowNumber++)
            {
                if (budget <= 0) yield break;
                budget--;

                yield return new LogicalRow(sheet, worksheet.Row(rowNumber));
            }
        }
    }
}

// What the reader decided about a resolved workbook.
public sealed class WorkbookReadPlan
{
    // Reasons the workbook can't be read, ready to show.
    public List<string> Errors { get; } = new();

    public List<string> Warnings { get; } = new();

    // The same reasons as Errors, with a code and context.
    public List<PlanError> ErrorDetails { get; } = new();

    internal void AddError(PlanErrorKind kind, string message, int? sheetIndex = null, string? sheetName = null, object? detail = null)
    {
        Errors.Add(message);
        ErrorDetails.Add(new PlanError(kind, message, sheetIndex, sheetName, detail));
    }

    // The same sheet-level shortfalls the Errors text describes, as data, for the results UI.
    public List<SheetShortfall> SheetShortfalls { get; } = new();

    // The sheets that resolved cleanly, in workbook order.
    public IReadOnlyList<ResolvedWorksheet> Sheets { get; init; } = Array.Empty<ResolvedWorksheet>();

    // Every field mapped on any readable sheet.
    public IReadOnlyList<string> MappedFields { get; init; } = Array.Empty<string>();

    // Null when the workbook can't be read.
    public WorkbookRows? Rows { get; set; }
}

public static class WorkbookReader
{
    // Fields that only a line row can supply.
    public static readonly IReadOnlySet<string> LineFields = ImportFieldRegistry.Get("SalesInvoice")!.LineFields!;

    public static bool IsLineBearing(ResolvedWorksheet sheet) => IsLineBearing(sheet, "SalesInvoice");

    public static bool IsLineBearing(ResolvedWorksheet sheet, string importType)
    {
        if (sheet.Columns is null) return false;
        var lineFields = ImportFieldRegistry.Get(importType)?.LineFields;
        return lineFields is null
            ? sheet.Columns.Headers.Count > 0
            : sheet.Columns.Headers.Keys.Any(lineFields.Contains);
    }

    public const string NoReadableSheetMessage = "None of the template's sheets could be read from this file.";

    public static string MissingColumnsMessage(IEnumerable<string> messages) =>
        "Missing required columns: " + string.Join(" ", messages);

    // Decides whether a resolved workbook can be read, under the strict policy.
    public static WorkbookReadPlan Plan(ResolvedWorkbook resolved, string importType, int maxRows)
    {
        var readable = resolved.ReadableSheets.OrderBy(s => s.Inspection.SheetIndex).ToList();
        var pooled = readable
            .SelectMany(s => s.Columns!.Headers.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var plan = new WorkbookReadPlan { Sheets = readable, MappedFields = pooled };
        plan.Warnings.AddRange(resolved.Warnings);

        plan.Errors.AddRange(resolved.Errors);
        plan.ErrorDetails.AddRange(resolved.Match.ErrorDetails);
        foreach (var sheet in resolved.ProblemSheets.OrderBy(s => s.Inspection.SheetIndex))
        {
            plan.Errors.AddRange(sheet.ProblemMessages);
            plan.ErrorDetails.AddRange(sheet.ProblemErrors);
        }

        if (plan.Errors.Count == 0 && resolved.Sheets.Count == 0)
            plan.AddError(PlanErrorKind.NoReadableSheet, NoReadableSheetMessage);
        if (plan.Errors.Count > 0) return plan;

        var def = ImportFieldRegistry.Get(importType);

        // Required fields that no readable sheet maps at all.
        var missing = ImportFieldRegistry.MissingRequired(importType, pooled);
        if (missing.Count > 0)
        {
            plan.AddError(PlanErrorKind.MissingRequiredHeaders,
                def is null
                    ? MissingColumnsMessage(missing)
                    : DescribeWorkbookShortfall(def, readable, pooled, missing),
                detail: new { Scope = "Workbook", SheetsRead = readable.Select(s => s.Inspection.Name).ToList(), Missing = missing });
            return plan;
        }

        // Every required field is mapped somewhere, but a sheet doesn't hold all of them itself.
        foreach (var sheet in readable)
        {
            var own = ImportFieldRegistry.MissingRequired(importType, sheet.Columns!.Headers.Keys);
            if (own.Count == 0) continue;

            var message = def is null
                ? $"Sheet \"{sheet.Inspection.Name}\" doesn't hold every required column on its own ({string.Join(" ", own)})."
                : DescribeSheetShortfall(def, sheet, readable, own);
            var shortfall = def is null ? null : BuildSheetShortfall(def, sheet, readable, own, message);
            object detail = shortfall is null
                ? (object)new { Scope = "Sheet", Missing = own }
                : new { Scope = "Sheet", shortfall.HeaderRow, shortfall.MissingFields };
            plan.AddError(PlanErrorKind.MissingRequiredHeaders, message,
                sheet.Inspection.SheetIndex, sheet.Inspection.Name, detail);
            if (shortfall is not null)
                plan.SheetShortfalls.Add(shortfall);
        }
        if (plan.Errors.Count > 0) return plan;

        plan.Rows = new WorkbookRows(readable, maxRows, importType);
        return plan;
    }

    // The facts DescribeSheetShortfall words as a sentence, kept as data.
    private static SheetShortfall BuildSheetShortfall(
        ImportTypeDefinition def, ResolvedWorksheet sheet, IReadOnlyList<ResolvedWorksheet> all,
        IReadOnlyList<string> messages, string message)
    {
        var mapped = new HashSet<string>(sheet.Columns!.Headers.Keys, StringComparer.OrdinalIgnoreCase);
        var groups = def.RequiredGroups.Where(g => !g.Any(mapped.Contains)).ToList();
        var configured = sheet.TemplateSheet.Columns
            .Where(c => !string.IsNullOrWhiteSpace(c.FieldKey))
            .ToLookup(c => c.FieldKey!, StringComparer.OrdinalIgnoreCase);

        var fields = new List<MissingField>();
        foreach (var group in groups)
        {
            var configuredKeys = group.Where(configured.Contains).ToList();
            var expected = configuredKeys
                .SelectMany(k => configured[k])
                .SelectMany(TemplateSheetResolver.HeaderTexts)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var elsewhere = all
                .Where(s => !ReferenceEquals(s, sheet) && group.Any(k => s.Columns!.Headers.ContainsKey(k)))
                .Select(s => s.Inspection.Name)
                .ToList();

            fields.Add(new MissingField(
                GroupLabel(def, group),
                configuredKeys.Count == 0 ? MissingFieldReason.NotMapped : MissingFieldReason.HeaderNotFound,
                expected,
                elsewhere));
        }

        return new SheetShortfall(
            sheet.Inspection.SheetIndex,
            sheet.Inspection.Name,
            sheet.HeaderRow,
            fields,
            messages.Skip(groups.Count).ToList(),
            message);
    }

    private static string DisplayOf(ImportTypeDefinition def, string key) =>
        def.Fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase))?.Display ?? key;

    private static string GroupLabel(ImportTypeDefinition def, string[] group) =>
        group.Length == 1
            ? DisplayOf(def, group[0])
            : "one of " + string.Join(" / ", group.Select(k => DisplayOf(def, k)));

    // No readable sheet maps these required fields.
    private static string DescribeWorkbookShortfall(
        ImportTypeDefinition def, IReadOnlyList<ResolvedWorksheet> sheets, IEnumerable<string> pooled, IReadOnlyList<string> messages)
    {
        var mapped = new HashSet<string>(pooled, StringComparer.OrdinalIgnoreCase);
        var groups = def.RequiredGroups.Where(g => !g.Any(mapped.Contains)).ToList();

        var parts = new List<string>();
        if (groups.Count > 0)
        {
            var names = string.Join(", ", sheets.Select(s => $"\"{s.Inspection.Name}\""));
            parts.Add($"Required fields not mapped on any sheet that was read ({names}): " +
                      string.Join(", ", groups.Select(g => GroupLabel(def, g))) + ".");
        }
        // Dependency messages (e.g. Unit of Measure with Quantity) come after the group messages.
        parts.AddRange(messages.Skip(groups.Count));
        parts.Add("Check the column mappings and header rows in Template Management.");

        return string.Join(" ", parts);
    }

    // A sheet is missing required fields that other sheets do map.
    private static string DescribeSheetShortfall(
        ImportTypeDefinition def, ResolvedWorksheet sheet, IReadOnlyList<ResolvedWorksheet> all, IReadOnlyList<string> messages)
    {
        var mapped = new HashSet<string>(sheet.Columns!.Headers.Keys, StringComparer.OrdinalIgnoreCase);
        var groups = def.RequiredGroups.Where(g => !g.Any(mapped.Contains)).ToList();
        var configured = sheet.TemplateSheet.Columns
            .Where(c => !string.IsNullOrWhiteSpace(c.FieldKey))
            .ToLookup(c => c.FieldKey!, StringComparer.OrdinalIgnoreCase);

        var fields = new List<string>();
        var notConfigured = false;
        var headerMismatch = false;
        foreach (var group in groups)
        {
            var configuredKeys = group.Where(configured.Contains).ToList();
            string why;
            if (configuredKeys.Count == 0)
            {
                why = "the template doesn't map it for this sheet";
                notConfigured = true;
            }
            else
            {
                var headers = configuredKeys
                    .SelectMany(k => configured[k])
                    .SelectMany(TemplateSheetResolver.HeaderTexts)
                    .Select(h => $"\"{h}\"")
                    .Distinct()
                    .ToList();
                why = $"header {string.Join(" / ", headers)} wasn't found in header row {sheet.HeaderRow}";
                headerMismatch = true;
            }

            var elsewhere = all
                .Where(s => !ReferenceEquals(s, sheet) && group.Any(k => s.Columns!.Headers.ContainsKey(k)))
                .Select(s => $"\"{s.Inspection.Name}\"")
                .ToList();
            if (elsewhere.Count > 0) why += $"; mapped on {string.Join(", ", elsewhere)}";

            fields.Add($"{GroupLabel(def, group)} ({why})");
        }

        // anything involving an unmapped field is the "can't provide all required fields" case.
        var lead = headerMismatch && !notConfigured
            ? $"Sheet \"{sheet.Inspection.Name}\" is missing required headers in row {sheet.HeaderRow}."
            : $"Sheet \"{sheet.Inspection.Name}\" can't provide all required fields on its own.";
        var parts = new List<string> { lead };
        if (fields.Count > 0) parts.Add("Missing: " + string.Join("; ", fields) + ".");
        parts.AddRange(messages.Skip(groups.Count));
        if (notConfigured)
        {
            parts.Add("Each worksheet must independently map all required fields. Combining fields across worksheets is not supported.");
            parts.Add("Add the missing columns to this sheet's mapping in Template Management, or set it to Ignore if it shouldn't be read.");
        }
        if (headerMismatch)
        {
            // TemplateSheetResolver.Norm ignores case and collapses spaces and .
            parts.Add($"Compare the headers in row {sheet.HeaderRow} with the expected headers above. " +
                      "Case, spaces and the characters . # / - , : ( ) are ignored when matching headers. " +
                      "Also check that the template sheet is assigned to the correct worksheet.");
        }
        if (!notConfigured && !headerMismatch)
            parts.Add("Check this sheet's column mapping in Template Management.");

        return string.Join(" ", parts);
    }
}

public enum MissingFieldReason
{
    // The template doesn't map this field for the sheet.
    NotMapped,
    // The template maps it, but its header wasn't found in the header row.
    HeaderNotFound
}

// One required field (or one-of group) a sheet can't supply.
public sealed record MissingField(
    string Label,
    MissingFieldReason Reason,
    IReadOnlyList<string> ExpectedHeaders,
    IReadOnlyList<string> MappedOnSheets);

// A sheet that can't provide every required field on its own, as data.
public sealed record SheetShortfall(
    int SheetIndex,
    string SheetName,
    int? HeaderRow,
    IReadOnlyList<MissingField> MissingFields,
    IReadOnlyList<string> OtherMessages,
    string Message);