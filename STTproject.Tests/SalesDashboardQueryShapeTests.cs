using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using STTproject.Data;
using STTproject.Features.Admin.Dashboard.Services;

namespace STTproject.Tests
{
    /// <summary>
    /// Guards the SQL shape of the dashboard's Sales query (perf step 2a). The old LINQ produced two correlated
    /// subqueries per group, re-joining every invoice line, and took ~10 s. No database is needed: ToQueryString
    /// only generates the SQL.
    /// </summary>
    public class SalesDashboardQueryShapeTests
    {
        private sealed class SqlOnlyContext(DbContextOptions<EntrielContext> options) : EntrielContext(options)
        {
            // The real context reads the connection string from configuration; generating SQL doesn't need one.
            protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) { }
        }

        private static string SalesSql()
        {
            var options = new DbContextOptionsBuilder<EntrielContext>()
                .UseSqlServer("Server=unused;Database=unused", sql => sql.UseCompatibilityLevel(120))
                .Options;
            using var db = new SqlOnlyContext(options);
            return AdminDashboardService.SalesAmountsQuery(db).ToQueryString();
        }

        private static int Count(string sql, string pattern) => Regex.Matches(sql, pattern).Count;

        [Fact]
        public void Reads_invoice_lines_once_with_a_single_group_by()
        {
            var sql = SalesSql();

            Assert.Equal(1, Count(sql, @"FROM \[SalesInvoiceItem\]"));
            Assert.Equal(1, Count(sql, @"INNER JOIN \[SalesInvoice\]"));
            Assert.Equal(1, Count(sql, @"GROUP BY"));
            Assert.Equal(2, Count(sql, @"SUM\(CASE"));
        }

        [Fact]
        public void Has_no_correlated_subquery_per_group()
        {
            var sql = SalesSql();

            // The old shape's sums were subqueries: "(SELECT COALESCE(SUM(...)) FROM ... WHERE [s1].[SubDistributorId] = ...)".
            Assert.DoesNotMatch(@"\(\s*SELECT COALESCE\(SUM", sql);
            Assert.Equal(2, Count(sql, @"SELECT"));  // the outer query and the flattened join only
        }

        [Fact]
        public void Groups_by_sub_distributor_year_and_month()
        {
            var sql = SalesSql();

            Assert.Matches(@"GROUP BY \[\w+\]\.\[SubDistributorId\], \[\w+\]\.\[Year\], \[\w+\]\.\[Month\]", sql);
            Assert.Contains("DATEPART(year, ", sql);
            Assert.Contains("DATEPART(month, ", sql);
        }
    }
}
