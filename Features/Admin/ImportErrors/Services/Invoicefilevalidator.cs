using STTproject.Features.User.SalesInvoice.Services;
using STTproject.Services;

namespace STTproject.Features.Admin.ImportErrors.Services
{
    // Result of validating one stored file.
    public sealed record InvoiceFileValidation(
        int RowsRead,
        IReadOnlyList<ImportErrorEntry> Errors,
        IReadOnlySet<string> InvoiceCodes,
        IReadOnlyList<ValidatedRow>? Rows = null);

    // One row as the importer read it.
    public sealed record ValidatedRow(string? Sheet, int RowNumber, IReadOnlyDictionary<string, string?> Values);

    // Validates a stored invoice workbook with the importer's rules and current data.
    public interface IInvoiceFileValidator
    {
        Task<InvoiceFileValidation> ValidateAsync(byte[] fileBytes, int subDistributorId, int userId, CancellationToken ct = default);
    }

    // Production validator.
    public sealed class SalesInvoiceFileValidator : IInvoiceFileValidator
    {
        private readonly ImportSalesInvoiceService _importer;

        public SalesInvoiceFileValidator(ImportSalesInvoiceService importer) => _importer = importer;

        public async Task<InvoiceFileValidation> ValidateAsync(byte[] fileBytes, int subDistributorId, int userId, CancellationToken ct = default)
        {
            using var stream = new MemoryStream(fileBytes, writable: false);

            var run = await _importer.PrepareFromExcelAsync(
                stream,
                subDistributorId,
                userId,
                template: null,            // resolve the current template, exactly like a real import would
                maxRows: int.MaxValue,
                cancellationToken: ct,
                fileName: null);           // null = validate-only: no batch, no stored file, nothing logged

            var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in run.RawValuesByRow.Values)
                if (row.TryGetValue("InvoiceCode", out var code) && !string.IsNullOrWhiteSpace(code))
                    codes.Add(code.Trim());

            // Same aggregation the import log uses, so fingerprints match.
            var errors = ImportRowErrorAggregator.Aggregate(run, subDistributorId).ToList();

            var rows = new List<ValidatedRow>();
            foreach (var (key, values) in run.RawValuesByRow)
            {
                if (key.IsFileLevel || key.RowNumber <= 0) continue;
                rows.Add(new ValidatedRow(run.Sheets.TryGetValue(key.SheetIndex, out var sheet) ? sheet.Name : null, key.RowNumber, values));
            }

            return new InvoiceFileValidation(run.TotalRowsProcessed, errors, codes, rows);
        }
    }
}