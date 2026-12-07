namespace STTproject.Features.Admin.ImportErrors.DTOs
{
    // Everything the import file details page shows: one ImportBatch plus the unique errors found in it.
    public class ImportBatchDetailsDto
    {
        public int ImportBatchId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string ImportType { get; set; } = string.Empty;
        public string BatchStatus { get; set; } = string.Empty;

        public int? SubDistributorId { get; set; }
        public string? SubDistributorName { get; set; }
        public string? UploadedByName { get; set; }

        // Philippine time (UTC+8).
        public DateTime UploadedAtPht { get; set; }

        public int UniqueErrors { get; set; }

        // Sum of ImportErrorBatch.Occurrences for this batch only.
        public int Occurrences { get; set; }

        // Status lives on ImportError, so a pending error here is pending in every file it appeared in.
        public int PendingErrors { get; set; }

        // Pending first, then most occurrences, then id.
        public List<ImportBatchErrorDto> Errors { get; set; } = new();
    }

    // One unique ImportError as it appeared in this batch.
    public class ImportBatchErrorDto
    {
        public int ImportErrorId { get; set; }
        public string ErrorType { get; set; } = string.Empty;
        public string? FieldName { get; set; }

        // The problematic value (ImportErrorPresentation.ExtractProblemValue, falling back to the message).
        public string Value { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;

        // Occurrences in this batch only.
        public int Occurrences { get; set; }
    }
}