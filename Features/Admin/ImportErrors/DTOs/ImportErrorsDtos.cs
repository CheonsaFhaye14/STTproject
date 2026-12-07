namespace STTproject.Features.Admin.ImportErrors.DTOs
{
    // One row of the "All Errors" view: one unique ImportError.
    public class ImportErrorListDto
    {
        public int ImportErrorId { get; set; }
        public string ErrorType { get; set; } = string.Empty;
        public string? FieldName { get; set; }

        // The problematic value from the Excel file (see ImportErrorPresentation.ExtractProblemValue).
        public string Value { get; set; } = string.Empty;

        public int? SubDistributorId { get; set; }
        public string? SubDistributorName { get; set; }

        // Sum of ImportErrorBatch.Occurrences across every batch this error appeared in.
        public int Occurrences { get; set; }
        public DateTime? LastSeenAt { get; set; }

        public string Status { get; set; } = string.Empty;
        public string? ResolutionType { get; set; }
        public DateTime? ResolvedAt { get; set; }
    }

    // One row of the "By Import File" view: one ImportBatch that has errors.
    public class ImportBatchListDto
    {
        public int ImportBatchId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public int? SubDistributorId { get; set; }
        public string? SubDistributorName { get; set; }
        public string BatchStatus { get; set; } = string.Empty;
        public DateTime UploadedAt { get; set; }

        // Distinct ImportErrors linked to this batch (ImportErrorBatch rows).
        public int UniqueErrors { get; set; }
        public int Occurrences { get; set; }

        // How many of those unique errors are still Pending.
        public int PendingErrors { get; set; }
    }

    public class ImportErrorStatusCounts
    {
        public int Total { get; set; }
        public int Pending { get; set; }
        public int Ignored { get; set; }
        public int Resolved { get; set; }
    }

    public class ImportErrorFilter
    {
        public string? Search { get; set; }

        // All Errors view: "", "pending", "ignored" or "resolved".
        public string? Status { get; set; }

        // An ImportError.ErrorType value, for example "SkuNotFound".
        public string? ErrorType { get; set; }

        public int? SubDistributorId { get; set; }

        // All Errors view only: keep errors last seen.
        public DateTime? DateFrom { get; set; }
        public DateTime? DateTo { get; set; }

        public string SortColumn { get; set; } = string.Empty;
        public bool SortAscending { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 50;
    }
}