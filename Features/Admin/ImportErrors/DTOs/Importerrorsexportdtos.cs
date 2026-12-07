namespace STTproject.Features.Admin.ImportErrors.DTOs
{
    public enum ImportErrorExportContent
    {
        // Only the error report (XLSX or CSV).
        ErrorReport,
        // Only the original uploaded Excel files.
        OriginalFiles,
        // The report plus the original files, in one ZIP.
        Both
    }

    public enum ImportErrorExportFormat { Xlsx, Csv }

    // Which original files go into the export.
    public enum ImportErrorExportFileScope
    {
        // Every batch the selected errors appeared in, each batch once.
        RelatedToErrors,
        // Every uploaded original file, including batches without errors.
        All,
        // The batches in ImportErrorExportRequest.SelectedBatchIds.
        Selected
    }

    // Filters for the file picker.
    public class ImportFileFilter
    {
        public string? Search { get; set; }
        public int? SubDistributorId { get; set; }
        public int? UploadedBy { get; set; }
        public string? ImportType { get; set; }

        // Calendar dates in Philippine time (UTC+8), both inclusive.
        public DateTime? UploadedFrom { get; set; }
        public DateTime? UploadedTo { get; set; }
    }

    public class ImportErrorExportRequest
    {
        public ImportErrorExportContent Content { get; set; } = ImportErrorExportContent.ErrorReport;

        // True = every import error, ignoring the page filters.
        public bool AllErrors { get; set; }

        // The filter the admin had on screen (ignored when AllErrors is true).
        public ImportErrorFilter? Filter { get; set; }

        // True when the filter came from the "By Import File" view (it filters files, not errors).
        public bool IsImportBatchView { get; set; }

        // XLSX = one workbook.
        public ImportErrorExportFormat Format { get; set; } = ImportErrorExportFormat.Xlsx;

        // Report sections.
        public bool IncludeSummary { get; set; } = true;
        public bool IncludeImportHistory { get; set; } = true;

        // Original Excel row data, sheet name, row number and problematic values.
        public bool IncludeAffectedRows { get; set; }

        // Original files to include (ignored when Content is ErrorReport).
        public ImportErrorExportFileScope FileScope { get; set; } = ImportErrorExportFileScope.RelatedToErrors;

        // Filter the Selected files were picked under.
        public ImportFileFilter? FileFilter { get; set; }

        // ImportBatchIds picked by the admin (FileScope = Selected).
        public List<int> SelectedBatchIds { get; set; } = new();
    }

    public class ImportErrorExportResult
    {
        public byte[] Bytes { get; set; } = Array.Empty<byte>();
        public string FileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = "application/octet-stream";

        public int ErrorCount { get; set; }
        public int OriginalFileCount { get; set; }

        // Original files that were requested but could not be read.
        public List<string> MissingFiles { get; set; } = new();
    }

    public class ImportFileListItemDto
    {
        public int ImportBatchId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string ImportType { get; set; } = string.Empty;
        public string BatchStatus { get; set; } = string.Empty;
        public string? SubDistributorName { get; set; }
        public string? UploadedByName { get; set; }

        // Philippine time (UTC+8).
        public DateTime UploadedAtPht { get; set; }
    }

    public class ImportFilePage
    {
        public List<ImportFileListItemDto> Items { get; set; } = new();
        public int Total { get; set; }
    }

    public class ImportFileOption
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class ImportFileFilterOptions
    {
        public List<ImportFileOption> SubDistributors { get; set; } = new();
        public List<ImportFileOption> Uploaders { get; set; } = new();
        public List<string> ImportTypes { get; set; } = new();
    }

    // Thrown with a message that is safe to show to the admin as-is.
    public class ImportErrorExportException : Exception
    {
        public ImportErrorExportException(string message) : base(message) { }
    }
}