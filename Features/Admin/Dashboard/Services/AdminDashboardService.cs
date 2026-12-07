using Microsoft.EntityFrameworkCore;
using STTproject.Data;
using STTproject.Features.Admin.Dashboard.DTOs;

namespace STTproject.Features.Admin.Dashboard.Services
{
    public class AdminDashboardService : IAdminDashboardService
    {
        private const string OrderTypeCredit = "Credit";
        private const string ErrorStatusPending = "Pending";

        private readonly IDbContextFactory<EntrielContext> _dbContextFactory;

        public AdminDashboardService(IDbContextFactory<EntrielContext> dbContextFactory)
        {
            _dbContextFactory = dbContextFactory;
        }

        // SALES One row per (sub distributor, year, month).
        public async Task<SalesDashboardDto> GetSalesAsync()
        {
            await using var db = _dbContextFactory.CreateDbContext();

            var subds = await db.SubDistributors
                .AsNoTracking()
                .OrderBy(s => s.SubdName)
                .Select(s => new SubdLookupDto
                {
                    SubDistributorId = s.SubDistributorId,
                    SubdCode = s.SubdCode,
                    SubdName = s.SubdName,
                    IsActive = s.IsActive
                })
                .ToListAsync();

            var amounts = await SalesAmountsQuery(db).ToListAsync();

            // Every SalesInvoice header, invoices and credit counted separately.
            var counts = await db.SalesInvoices
                .AsNoTracking()
                .Select(s => new
                {
                    s.SubDistributorId,
                    s.SalesInvoiceDate.Year,
                    s.SalesInvoiceDate.Month,
                    IsCredit = s.OrderType == OrderTypeCredit ? 1 : 0
                })
                .GroupBy(s => new { s.SubDistributorId, s.Year, s.Month })
                .Select(g => new
                {
                    g.Key.SubDistributorId,
                    g.Key.Year,
                    g.Key.Month,
                    Credits = g.Sum(x => x.IsCredit),
                    All = g.Count()
                })
                .ToListAsync();

            var amountLookup = amounts.ToDictionary(a => (a.SubDistributorId, a.Year, a.Month));
            var countLookup = counts.ToDictionary(c => (c.SubDistributorId, c.Year, c.Month));

            // Union of both: a month can have invoice headers but no lines.
            var months = amountLookup.Keys.Union(countLookup.Keys)
                .Select(k =>
                {
                    amountLookup.TryGetValue(k, out var a);
                    countLookup.TryGetValue(k, out var c);
                    return new SalesMonthDto
                    {
                        SubDistributorId = k.SubDistributorId,
                        Year = k.Year,
                        Month = k.Month,
                        InvoiceAmount = a?.Invoice ?? 0m,
                        CreditAmount = Math.Abs(a?.Credit ?? 0m),
                        InvoiceCount = c is null ? 0 : c.All - c.Credits,
                        CreditCount = c?.Credits ?? 0
                    };
                })
                .ToList();

            return new SalesDashboardDto { SubDistributors = subds, Months = months };
        }

        // One row of SalesAmountsQuery: line amounts of one sub distributor's month.
        internal sealed record SalesAmountRow(int SubDistributorId, int Year, int Month, decimal Invoice, decimal Credit);

        // Invoice and credit line amounts per (sub distributor, year, month).
        internal static IQueryable<SalesAmountRow> SalesAmountsQuery(EntrielContext db) =>
            from line in db.SalesInvoiceItems.AsNoTracking()
            join invoice in db.SalesInvoices.AsNoTracking() on line.SalesInvoiceId equals invoice.SalesInvoiceId
            group new { line.Amount, invoice.OrderType }
                by new { invoice.SubDistributorId, invoice.SalesInvoiceDate.Year, invoice.SalesInvoiceDate.Month } into g
            select new SalesAmountRow(
                g.Key.SubDistributorId,
                g.Key.Year,
                g.Key.Month,
                g.Sum(x => x.OrderType == OrderTypeCredit ? 0m : x.Amount),
                g.Sum(x => x.OrderType == OrderTypeCredit ? x.Amount : 0m));

        // PENDING IMPORT ERRORS A master ImportError can be seen in several batches (ImportErrorBatch).
        public async Task<PendingErrorsSummaryDto> GetPendingErrorsAsync()
        {
            await using var db = _dbContextFactory.CreateDbContext();

            var pending = await db.ImportErrors
                .AsNoTracking()
                .Where(e => e.Status == ErrorStatusPending)
                .Select(e => new
                {
                    e.ImportErrorId,
                    e.ErrorType,
                    e.CreatedAt,
                    BatchId = e.ImportErrorBatches
                        .OrderByDescending(b => b.LastSeenAt)
                        .ThenByDescending(b => b.ImportBatchId)
                        .Select(b => (int?)b.ImportBatchId)
                        .FirstOrDefault() ?? e.ImportBatchId
                })
                .ToListAsync();

            if (pending.Count == 0)
                return new PendingErrorsSummaryDto();

            var batchIds = pending.Select(p => p.BatchId).Distinct().ToList();

            var batches = await db.ImportBatches
                .AsNoTracking()
                .Where(b => batchIds.Contains(b.ImportBatchId))
                .Select(b => new
                {
                    b.ImportBatchId,
                    b.FileName,
                    b.SubDistributorId,
                    SubdCode = b.SubDistributor != null ? b.SubDistributor.SubdCode : "",
                    SubdName = b.SubDistributor != null ? b.SubDistributor.SubdName : "",
                    b.UploadedAt,
                    b.BatchStatus,
                    TimesUploaded = b.ImportFileId == null
                        ? 1
                        : db.ImportBatches.Count(x => x.ImportFileId == b.ImportFileId)
                })
                .ToDictionaryAsync(b => b.ImportBatchId);

            var weekAgo = DateTime.Now.AddDays(-7);

            var batchDtos = pending
                .GroupBy(p => p.BatchId)
                .Where(g => batches.ContainsKey(g.Key))
                .Select(g =>
                {
                    var b = batches[g.Key];
                    return new PendingErrorBatchDto
                    {
                        ImportBatchId = b.ImportBatchId,
                        FileName = b.FileName,
                        SubDistributorId = b.SubDistributorId,
                        SubdCode = b.SubdCode,
                        SubdName = b.SubdName,
                        UploadedAt = b.UploadedAt,
                        BatchStatus = b.BatchStatus,
                        TimesUploaded = b.TimesUploaded,
                        PendingCount = g.Count(),
                        OldestPendingAt = g.Min(x => x.CreatedAt),
                        Types = g.GroupBy(x => x.ErrorType)
                                 .Select(t => new ErrorTypeCountDto { ErrorType = t.Key, Count = t.Count() })
                                 .OrderByDescending(t => t.Count)
                                 .ToList()
                    };
                })
                .OrderByDescending(b => b.PendingCount)
                .ToList();

            return new PendingErrorsSummaryDto
            {
                PendingCount = pending.Count,
                NewThisWeek = pending.Count(p => p.CreatedAt >= weekAgo),
                Batches = batchDtos
            };
        }

        // Price increases not yet applied. Overdue = effectivity date passed but not applied.
        public async Task<List<PendingPriceIncreaseDto>> GetPendingPriceIncreasesAsync()
        {
            await using var db = _dbContextFactory.CreateDbContext();
            var today = DateTime.Today;

            return await db.CompanyItemPriceHistories
                .AsNoTracking()
                .Where(h => h.AppliedDate == null)
                .OrderBy(h => h.EffectivityDate)
                .Select(h => new PendingPriceIncreaseDto
                {
                    CompanyItemPriceHistoryId = h.CompanyItemPriceHistoryId,
                    CompanyItemId = h.CompanyItemId,
                    ItemCode = h.CompanyItem.ItemCode,
                    ItemName = h.CompanyItem.ItemName,
                    Principal = h.CompanyItem.Principal,
                    PriceListType = h.PriceListType,
                    EffectivityDate = h.EffectivityDate,
                    OldPrice = h.OldPrice,
                    IncreaseAmount = h.PriceIncreaseAmount,
                    NewPrice = h.NewPrice,
                    IsOverdue = h.EffectivityDate < today,
                    SubdItemsAffected = db.SubdItems.Count(si =>
                        si.CompanyItemId == h.CompanyItemId
                        && si.IsActive
                        && (h.PriceListType == null || si.SubDistributor.PriceListType == h.PriceListType))
                })
                .ToListAsync();
        }

        // RECORDS
        public async Task<RecordsDto> GetRecordsAsync()
        {
            await using var db = _dbContextFactory.CreateDbContext();

            var perSubd = await db.SubDistributors
                .AsNoTracking()
                .Select(s => new SubdRecordDto
                {
                    SubDistributorId = s.SubDistributorId,
                    SubdCode = s.SubdCode,
                    SubdName = s.SubdName,
                    IsActive = s.IsActive,
                    CustomersActive = s.Customers.Count(c => c.IsActive),
                    CustomersInactive = s.Customers.Count(c => !c.IsActive),
                    SubdItemsActive = s.SubdItems.Count(i => i.IsActive),
                    SubdItemsInactive = s.SubdItems.Count(i => !i.IsActive),
                    PrincipalCount = s.SubdItems.Select(i => i.CompanyItem.Principal).Distinct().Count()
                })
                .ToListAsync();

            var companyItems = await db.CompanyItems
                .AsNoTracking()
                .GroupBy(c => c.IsActive)
                .Select(g => new { IsActive = g.Key, Count = g.Count() })
                .ToListAsync();

            return new RecordsDto
            {
                CompanyItemsActive = companyItems.Where(c => c.IsActive).Sum(c => c.Count),
                CompanyItemsInactive = companyItems.Where(c => !c.IsActive).Sum(c => c.Count),
                PerSubd = perSubd
            };
        }

        // OLD SECTIONS — unchanged.
        public async Task<List<CustomerPerSubdDto>> GetCustomersPerSubdAsync()
        {
            await using var db = _dbContextFactory.CreateDbContext();
            return await db.SubDistributors
                .AsNoTracking()
                .Select(s => new CustomerPerSubdDto
                {
                    SubDistributorId = s.SubDistributorId,
                    SubdName = s.SubdName,
                    SubdCode = s.SubdCode,
                    ActiveCount = s.Customers.Count(c => c.IsActive),
                    InactiveCount = s.Customers.Count(c => !c.IsActive),
                })
                .OrderBy(s => s.SubdName)
                .ToListAsync();
        }

        public async Task<int> GetTotalCustomersAsync()
        {
            await using var db = _dbContextFactory.CreateDbContext();
            return await db.Customers.CountAsync();
        }

        public async Task<List<TotalPricesPerSubdMonthlyAnnualDto>> GetTotalPricesPerSubdMonthlyAsync(int year, int month)
        {
            await using var db = _dbContextFactory.CreateDbContext();

            var startDate = new DateOnly(year, month, 1);
            var endDate = startDate.AddMonths(1);

            return await db.SalesInvoiceItems
                .AsNoTracking()
                .Where(sii => sii.SalesInvoice.SalesInvoiceDate >= startDate
                        && sii.SalesInvoice.SalesInvoiceDate < endDate)
                .GroupBy(sii => new
                {
                    sii.SalesInvoice.SubDistributorId,
                    sii.SalesInvoice.SubDistributor.SubdCode,
                    sii.SalesInvoice.SubDistributor.SubdName
                })
                .Select(g => new TotalPricesPerSubdMonthlyAnnualDto
                {
                    SubDistributorId = g.Key.SubDistributorId,
                    SubdCode = g.Key.SubdCode,
                    SubdName = g.Key.SubdName,
                    TotalPrice = g.Sum(x => x.Amount)
                })
                .OrderByDescending(x => x.TotalPrice)
                .ToListAsync();
        }

        public async Task<List<TotalPricesPerSubdMonthlyAnnualDto>> GetTotalPricesPerSubdAnnualAsync(int year)
        {
            await using var db = _dbContextFactory.CreateDbContext();

            var startDate = new DateOnly(year, 1, 1);
            var endDate = startDate.AddYears(1);

            return await db.SalesInvoiceItems
                .AsNoTracking()
                .Where(sii => sii.SalesInvoice.SalesInvoiceDate >= startDate
                        && sii.SalesInvoice.SalesInvoiceDate < endDate)
                .GroupBy(sii => new
                {
                    sii.SalesInvoice.SubDistributorId,
                    sii.SalesInvoice.SubDistributor.SubdCode,
                    sii.SalesInvoice.SubDistributor.SubdName
                })
                .Select(g => new TotalPricesPerSubdMonthlyAnnualDto
                {
                    SubDistributorId = g.Key.SubDistributorId,
                    SubdCode = g.Key.SubdCode,
                    SubdName = g.Key.SubdName,
                    TotalPrice = g.Sum(x => x.Amount)
                })
                .OrderByDescending(x => x.TotalPrice)
                .ToListAsync();
        }

        public async Task<List<SubdItemPerSubdDto>> GetTotalSubdItemsPerSubdAsync()
        {
            await using var db = _dbContextFactory.CreateDbContext();

            return await db.SubDistributors
                .AsNoTracking()
                .Select(s => new SubdItemPerSubdDto
                {
                    SubDistributorId = s.SubDistributorId,
                    SubdCode = s.SubdCode,
                    SubdName = s.SubdName,
                    SubdItemCount = s.SubdItems.Count(),
                    Principals = s.SubdItems.Select(si => si.CompanyItem.Principal).Distinct().ToList(),
                    ActiveCount = s.SubdItems.Count(si => si.IsActive),
                    InactiveCount = s.SubdItems.Count(si => !si.IsActive),
                })
                .OrderBy(s => s.SubdName)
                .ToListAsync();
        }
    }
}