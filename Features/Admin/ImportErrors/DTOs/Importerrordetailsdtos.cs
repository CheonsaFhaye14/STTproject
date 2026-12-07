namespace STTproject.Features.Admin.ImportErrors.DTOs
{
    // Everything the error details page shows.
    public class ImportErrorDetailsDto
    {
        public int ImportErrorId { get; set; }
        public string ErrorType { get; set; } = string.Empty;
        public string? FieldName { get; set; }
        public string Message { get; set; } = string.Empty;

        // The problematic value (ImportErrorPresentation.ExtractProblemValue, falling back to the message).
        public string Value { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;
        public string? ResolutionType { get; set; }
        public string? ResolvedByName { get; set; }

        // Philippine time (UTC+8).
        public DateTime? ResolvedAtPht { get; set; }

        public int? SubDistributorId { get; set; }
        public string? SubDistributorName { get; set; }

        public int Occurrences { get; set; }
        public int AffectedInvoices { get; set; }

        // The invoice numbers behind AffectedInvoices, from every batch's stored evidence.
        public List<string> AffectedInvoiceCodes { get; set; } = new();

        // The batch whose file verified the fix.
        public int? VerifiedImportBatchId { get; set; }

        // Only for an error resolved by a recheck.
        public List<int> RecheckedImportBatchIds { get; set; } = new();

        // The way the admin chose in the Fix window the last time.
        public string? FixChoice { get; set; }
        public DateTime? FixChoiceAtPht { get; set; }

        // True when Entriel can check this error against a corrected file.
        public bool CanVerify { get; set; }
        public DateTime? FirstSeenAtPht { get; set; }
        public DateTime? LastSeenAtPht { get; set; }

        // Newest first.
        public List<ImportErrorBatchDetailDto> Batches { get; set; } = new();

        // The same batches as Batches, newest first, with batches that uploaded the identical file.
        public List<ImportErrorUploadGroupDto> UploadGroups { get; set; } = new();

        // Affected Excel rows across all batches, newest batch first, then sheet and row number.
        public List<ImportErrorAffectedRowDto> Rows { get; set; } = new();

        // The same rows as Rows, one entry per logical Excel row.
        public List<ImportErrorLogicalRowDto> LogicalRows { get; set; } = new();

        // The error's own facts shown in the Overview for types that need more than one value.
        public List<ImportErrorFactDto> Facts { get; set; } = new();

        // One of ImportErrorCorrectionState.
        public string CorrectionState { get; set; } = ImportErrorCorrectionState.StillReported;
        public string CorrectionNote { get; set; } = string.Empty;

        // The upload that confirmed the correction.
        public int? CorrectionBatchId { get; set; }

        // Set when this error is a recurrence: the same problem came back after an earlier error was closed.
        public ImportErrorRecurrenceDto? Recurrence { get; set; }

        // True when at least one batch hit ImportLogService.MaxAffectedRows, so Rows is not the full list.
        public bool RowsTruncated { get; set; }
    }

    // The earlier error this one follows (ImportError.PreviousImportErrorId).
    public class ImportErrorRecurrenceDto
    {
        public int PreviousImportErrorId { get; set; }
        public string PreviousStatus { get; set; } = string.Empty;
        public string? PreviousResolutionType { get; set; }
        public string? PreviousResolvedByName { get; set; }

        // Philippine time (UTC+8).
        public DateTime? PreviousResolvedAtPht { get; set; }

        // Total occurrences the earlier error had across its batches.
        public int PreviousOccurrences { get; set; }
    }

    // One ImportErrorBatch link: this error in one uploaded file.
    public class ImportErrorBatchDetailDto
    {
        public int ImportBatchId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string BatchStatus { get; set; } = string.Empty;
        public string? UploadedByName { get; set; }
        public DateTime UploadedAtPht { get; set; }
        public int Occurrences { get; set; }
        public DateTime? FirstSeenAtPht { get; set; }
        public DateTime? LastSeenAtPht { get; set; }

        // The shared file this batch uploaded.
        public int? ImportFileId { get; set; }

        // The Excel row(s) the importer reported for this error in this attempt, for example "Sales · 165".
        public string? ReportedRowsText { get; set; }
    }

    // Upload attempts of one identical file, newest first.
    public class ImportErrorUploadGroupDto
    {
        public int? ImportFileId { get; set; }

        // The newest attempt's file name.
        public string FileName { get; set; } = string.Empty;

        public List<ImportErrorBatchDetailDto> Batches { get; set; } = new();

        public int AttemptCount => Batches.Count;
        public int Occurrences => Batches.Sum(b => b.Occurrences);
        public DateTime FirstUploadedAtPht => Batches.Min(b => b.UploadedAtPht);
        public DateTime LastUploadedAtPht => Batches.Max(b => b.UploadedAtPht);
    }

    public class ImportErrorAffectedRowDto
    {
        public int ImportBatchId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string? Sheet { get; set; }
        public int? RowNumber { get; set; }
        public string? Invoice { get; set; }

        // True for a row the importer reported.
        public bool IsReportedRow { get; set; } = true;

        // The source file's own headers and cell text in column order, or null when no snapshot was stored.
        public List<KeyValuePair<string, string>>? Data { get; set; }

        // The template field this error is about when it is one field (for example "SalesManName").
        public string? ProblemField { get; set; }

        // That field's value in this row.
        public string? ProblemValue { get; set; }
        public bool HasProblemValue { get; set; }

        // Structured facts stored with a reported row.
        public Dictionary<string, string?>? Details { get; set; }
    }

    // One Excel row (sheet + row number) of an error, with the snapshot each upload kept of it.
    public class ImportErrorLogicalRowDto
    {
        public string? Sheet { get; set; }
        public int? RowNumber { get; set; }
        public string? Invoice { get; set; }

        // True when at least one upload reported this row.
        public bool IsReportedRow { get; set; }

        // From the newest snapshot that has one.
        public string? ProblemField { get; set; }
        public string? ProblemValue { get; set; }
        public bool HasProblemValue { get; set; }
        public List<KeyValuePair<string, string>>? Data { get; set; }

        // Compact facts from the newest snapshot that has them.
        public Dictionary<string, string?>? Details { get; set; }

        // What the newest recheck read for this row's field with the template of that moment.
        public string? CheckedValue { get; set; }
        public bool HasCheckedValue { get; set; }
        public DateTime? CheckedAtPht { get; set; }

        // True when the uploads disagree about what the row contained.
        public bool SnapshotsDiffer { get; set; }

        public List<ImportErrorRowSnapshotDto> Snapshots { get; set; } = new();
        public int ReportedInUploads => Snapshots.Count(s => s.IsReportedRow);
    }

    // What one upload kept of one row.
    public class ImportErrorRowSnapshotDto
    {
        public int ImportBatchId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public DateTime UploadedAtPht { get; set; }
        public bool IsReportedRow { get; set; }
        public string? ProblemValue { get; set; }
        public bool HasProblemValue { get; set; }
        public List<KeyValuePair<string, string>>? Data { get; set; }
    }

    // A labeled value for the Overview.
    public sealed record ImportErrorFactDto(string Label, string Value);

    // Whether an error has been fixed, judged only from evidence Entriel already holds.
    public static class ImportErrorCorrectionState
    {
        // Reported in the most recent checked upload for this subdistributor and import type.
        public const string StillReported = "Still reported";

        // A later validation confirmed it.
        public const string Corrected = "Corrected";

        // Reported earlier, and no later validation confirms either way.
        public const string PreviouslyReported = "Previously reported";
    }

    // One batch this error appeared in, with the import context a template is chosen by.
    public sealed record FixContextDto(int ImportBatchId, int? SubDistributorId, string? SubDistributorName, string ImportType, DateTime UploadedAtPht);

    // A later upload the admin can verify against.
    public sealed record VerificationCandidateDto(int ImportBatchId, string FileName, string BatchStatus, string? UploadedByName, DateTime UploadedAtPht);

    public enum VerificationOutcome
    {
        // Every affected invoice passed: the error is now Resolved.
        Verified,
        // The same problem is still reported in the file.
        StillInvalid,
        // Some affected invoices are not in the file, so they could not be checked.
        RecordsNotFound,
        // The check could not be run (unreadable file, wrong batch, unsupported error).
        Unverifiable,
        // The error is no longer Pending, so nothing was changed.
        NotPending
    }

    public sealed record VerificationIssueDto(string? Invoice, string? Sheet, int? RowNumber, string Reason);

    public sealed class VerificationResultDto
    {
        public VerificationOutcome Outcome { get; set; }
        public string Message { get; set; } = string.Empty;
        public int InvoicesChecked { get; set; }
        public List<VerificationIssueDto> Issues { get; set; } = new();
    }

    // An import template the admin can open to fix an error caused by the template.
    public sealed record FixTemplateOption(int ImportTemplateId, string TemplateName, bool IsGlobalDefault);

    // A stored original file, ready to hand to the browser.
    public sealed record ImportOriginalFile(string FileName, string ContentType, byte[] Bytes);

    // What an uploaded workbook contains, read from the stored original file.
    public sealed class ImportSheetPreviewDto
    {
        public int ImportBatchId { get; set; }
        public string FileName { get; set; } = string.Empty;
        // Set when the file could not be found or opened; Sheets is then empty.
        public string? Problem { get; set; }
        public List<ImportSheetDto> Sheets { get; set; } = new();
    }

    public sealed class ImportSheetDto
    {
        public string Name { get; set; } = string.Empty;
        public bool IsHidden { get; set; }
        // Last used row and column in the sheet.
        public int RowCount { get; set; }
        public int ColumnCount { get; set; }
        // How many columns the preview rows show (the sheet may have more).
        public int ShownColumns { get; set; }
        // The first non-empty rows, with their Excel row numbers.
        public List<ImportSheetRowDto> Rows { get; set; } = new();
    }

    public sealed class ImportSheetRowDto
    {
        public int RowNumber { get; set; }
        public List<string> Cells { get; set; } = new();
    }
}