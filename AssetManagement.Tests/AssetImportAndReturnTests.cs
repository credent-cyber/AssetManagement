using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.Client.Pages.AppPages.Assets;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Repositories;
using AssetManagement.Shared.Helpers;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Two halves of an asset's life that the web client had left unwired: the Assets page's
    /// Import (whose upload handler was an empty placeholder) and the Un-allocate dialog's Return
    /// Date (asked for, then never sent, so the log always said "returned now").
    /// </summary>
    public class AssetImportAndReturnTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private int _seq;

        public AssetImportAndReturnTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();

            var company = new Company { CompanyCode = "CIS", Name = "Credent", EmployeeIdPrefix = "CIS" };
            foreach (var p in typeof(Company).GetProperties())
                if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(company) is null)
                    p.SetValue(company, string.Empty);
            _db.Company.Add(company);
            _db.AssetType.Add(new AssetType { Name = "Laptop" });
            _db.SaveChanges();
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }

        private AppRepository App => new(NullLogger<AppRepository>.Instance, _db);

        private int CompanyId => _db.Company.AsNoTracking().First().Id;

        // --- Return date -------------------------------------------------------------------------

        private async Task<Allocation> AllocateNewAsset(DateTime issued)
        {
            var employee = await App.UpsertEmployeeAsync(new Employee
            {
                CompanyId = CompanyId,
                CompanyCode = "CIS",
                EmployeeId = $"CIS{++_seq:D4}",
                EmployeeName = "Test Person",
                EmailId = $"person{_seq}@x.com",
                MobileNumber = $"90000000{_seq:D2}",
                DateOfJoin = new DateTime(2024, 1, 1),
                DateOfBirth = new DateTime(1990, 1, 1),
                Designation = "Engineer",
                Status = EmployeeStatus.Permanent,
            });
            Assert.True(employee.IsSuccess, employee.Message);

            var asset = await App.UpsertAssetAsync(new Asset
            {
                CompanyId = CompanyId,
                CompanyCode = "CIS",
                SerialNumber = $"SN-{_seq}",
                AssetTypeId = 1,
                AssetType = "Laptop",
                Brand = "Lenovo",
                Model = "X1",
                Description = "Laptop",
                Status = AllocationStatus.Free,
            });
            Assert.True(asset.IsSuccess, asset.Message);
            _db.ChangeTracker.Clear();

            var allocation = await App.UpsertAllocationAsync(new Allocation
            {
                AssetId = asset.Result.Id,
                EmployeeId = employee.Result.Id,
                CompanyId = CompanyId,
                CompanyCode = "CIS",
                AssetType = "Laptop",
                AssetModel = "X1",
                EmployeeName = employee.Result.EmployeeName,
                EmployeeEmail = employee.Result.EmailId,
                EmployeeCompanyCode = "CIS",
                AllocationType = AllocationType.Permanent,
                IssueDate = issued,
            });
            Assert.True(allocation.IsSuccess, allocation.Message);
            _db.ChangeTracker.Clear();
            return allocation.Result;
        }

        private AllocationLog LogFor(Allocation a) =>
            _db.AllocationLog.AsNoTracking().Single(l => l.AllocationId == a.Id);

        [Fact]
        public async Task The_chosen_return_date_is_what_the_log_records()
        {
            var allocation = await AllocateNewAsset(new DateTime(2025, 3, 10));
            var returned = new DateTime(2025, 4, 2);

            Assert.True(await App.UnAllocation(allocation.Id, returned));

            _db.ChangeTracker.Clear();
            var log = LogFor(allocation);
            Assert.Equal(returned, log.ReturnDate);
            Assert.False(_db.Allocation.Any(a => a.Id == allocation.Id));
        }

        [Fact]
        public async Task A_return_before_the_issue_date_is_refused_and_nothing_changes()
        {
            var allocation = await AllocateNewAsset(new DateTime(2025, 3, 10));

            Assert.False(await App.UnAllocation(allocation.Id, new DateTime(2025, 3, 9)));

            _db.ChangeTracker.Clear();
            Assert.True(_db.Allocation.Any(a => a.Id == allocation.Id));
            Assert.Null(LogFor(allocation).ReturnDate);
        }

        [Fact]
        public async Task A_return_in_the_future_is_refused()
        {
            var allocation = await AllocateNewAsset(new DateTime(2025, 3, 10));

            Assert.False(await App.UnAllocation(allocation.Id, IndianStandardTime.Now.Date.AddDays(1)));
        }

        [Fact]
        public async Task Without_a_date_the_return_is_recorded_as_now()
        {
            // Transfers and resignations un-allocate in passing and send no date.
            var allocation = await AllocateNewAsset(new DateTime(2025, 3, 10));

            Assert.True(await App.UnAllocation(allocation.Id));

            _db.ChangeTracker.Clear();
            Assert.Equal(IndianStandardTime.Now.Date, LogFor(allocation).ReturnDate?.Date);
        }

        [Theory]
        [InlineData("2025-03-10 14:30", "2025-03-10", true)]   // same day, even though issued in the afternoon
        [InlineData("2025-03-10 00:00", "2025-03-09", false)]  // before the issue day
        public void A_return_date_is_a_whole_day_from_the_issue_day(string issued, string returned, bool valid)
        {
            Assert.Equal(valid, Allocation.IsValidReturnDate(DateTime.Parse(issued), DateTime.Parse(returned)));
        }

        /// <summary>
        /// Both transfers issue the new allocation for tomorrow. Without this, a transfer made by
        /// mistake could not be undone from the grid until the next day.
        /// </summary>
        [Fact]
        public async Task An_allocation_issued_for_tomorrow_can_be_returned_today()
        {
            var today = IndianStandardTime.Now.Date;
            var allocation = await AllocateNewAsset(today.AddDays(1));

            Assert.True(await App.UnAllocation(allocation.Id, today));
        }

        // --- Import: the sheet -------------------------------------------------------------------

        private static readonly string[] TemplateHeader =
        {
            "Company Code", "Asset Categoty(ex. Desktop,laptop etc)", "SubCategory", "Make(Brand)", "Model",
            "SerialNumber", "Mac Address", "Description", "Acquire Date(dd-MM-yyyy)", "Vendor Name",
        };

        /// <summary>
        /// A workbook the way Excel saves one: text in the shared-string table, dates as serial
        /// numbers. A cell given as a double is written as a number; null leaves the cell out.
        /// </summary>
        private static MemoryStream Workbook(params object?[][] rows)
        {
            var stream = new MemoryStream();
            using (var doc = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
            {
                var book = doc.AddWorkbookPart();
                book.Workbook = new Workbook();
                var strings = book.AddNewPart<SharedStringTablePart>();
                strings.SharedStringTable = new SharedStringTable();
                var sheetPart = book.AddNewPart<WorksheetPart>();
                var data = new SheetData();
                sheetPart.Worksheet = new Worksheet(data);
                book.Workbook.AppendChild(new Sheets(new Sheet { Id = book.GetIdOfPart(sheetPart), SheetId = 1, Name = "Assets" }));

                for (var r = 0; r < rows.Length; r++)
                {
                    var row = new Row { RowIndex = (uint)(r + 1) };
                    for (var c = 0; c < rows[r].Length; c++)
                    {
                        var reference = $"{(char)('A' + c)}{r + 1}";
                        switch (rows[r][c])
                        {
                            case null:
                                break;
                            case double number:
                                row.AppendChild(new Cell { CellReference = reference, CellValue = new CellValue(number) });
                                break;
                            case var text:
                                strings.SharedStringTable.AppendChild(new SharedStringItem(new Text(text.ToString()!)));
                                var index = strings.SharedStringTable.Count() - 1;
                                row.AppendChild(new Cell { CellReference = reference, DataType = CellValues.SharedString, CellValue = new CellValue(index) });
                                break;
                        }
                    }
                    data.AppendChild(row);
                }
            }
            stream.Position = 0;
            return stream;
        }

        private static object?[] Header() => TemplateHeader.Cast<object?>().ToArray();

        [Fact]
        public void The_shipped_template_is_accepted_and_holds_no_rows()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AssetManagement.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);

            using var template = File.OpenRead(Path.Combine(dir!.FullName, "AssetManagement", "Client", "wwwroot", "sample-data", "AssetImportTemplate.xlsx"));
            var sheet = AssetImportSheet.Parse(template);

            Assert.True(sheet.Errors.Count == 0, string.Join(" | ", sheet.Errors));
            Assert.Empty(sheet.Rows);
        }

        [Fact]
        public void Rows_are_read_with_both_kinds_of_date()
        {
            var excelDate = new DateTime(2025, 6, 15).ToOADate();
            using var book = Workbook(
                Header(),
                new object?[] { "cis", "Laptop", "Ultrabook", "Lenovo", "X1", "SN-100", "aa:bb", "Carbon", excelDate, "Acme" },
                new object?[] { " CIS ", "Laptop", null, "Dell", "5440", "SN-101", null, "Latitude", "02-01-2024", null },
                new object?[] { null, null, null, null, null, null, null, null, null, null });  // a formatted but empty row

            var sheet = AssetImportSheet.Parse(book);

            Assert.True(sheet.Errors.Count == 0, string.Join(" | ", sheet.Errors));
            Assert.Equal(2, sheet.Rows.Count);
            Assert.Equal("CIS", sheet.Rows[0].CompanyCode);
            Assert.Equal("Ultrabook", sheet.Rows[0].SubAssetType);
            Assert.Equal(new DateTime(2025, 6, 15), sheet.Rows[0].AcquireDate);
            Assert.Equal("Acme", sheet.Rows[0].VendorName);
            Assert.Equal("CIS", sheet.Rows[1].CompanyCode);
            Assert.Null(sheet.Rows[1].SubAssetType);
            Assert.Equal(new DateTime(2024, 1, 2), sheet.Rows[1].AcquireDate);
        }

        [Fact]
        public void Every_problem_is_reported_by_row_and_no_rows_are_returned()
        {
            using var book = Workbook(
                Header(),
                new object?[] { "CIS", "Laptop", null, "Lenovo", "X1", "SN-1", null, "Carbon", "15-06-2025", null },
                new object?[] { "CIS", "Laptop", null, null, "X1", "SN-2", null, "Carbon", "tomorrow", null },
                new object?[] { "CIS", "Laptop", null, "Lenovo", "X1", "sn-1", null, "Carbon", "15-06-2025", null });

            var sheet = AssetImportSheet.Parse(book);

            Assert.Empty(sheet.Rows);
            Assert.Contains(sheet.Errors, e => e.StartsWith("Row 3:") && e.Contains("Make (Brand)"));
            Assert.Contains(sheet.Errors, e => e.StartsWith("Row 3:") && e.Contains("\"tomorrow\""));
            Assert.Contains(sheet.Errors, e => e.StartsWith("Row 4:") && e.Contains("already on row 2"));
        }

        [Fact]
        public void A_sheet_in_another_layout_is_refused_by_its_header()
        {
            var header = Header();
            (header[4], header[5]) = (header[5], header[4]);   // Model and SerialNumber swapped
            using var book = Workbook(header, new object?[] { "CIS", "Laptop", null, "Lenovo", "SN-1", "X1", null, "Carbon", "15-06-2025", null });

            var sheet = AssetImportSheet.Parse(book);

            Assert.Empty(sheet.Rows);
            var error = Assert.Single(sheet.Errors);
            Assert.Contains("column E should be \"Model\"", error);
        }

        // --- Import: the save --------------------------------------------------------------------

        private static AssetImport Row(string company, string type, string serial) => new()
        {
            CompanyCode = company,
            AssetType = type,
            Brand = "Lenovo",
            Model = "X1",
            Description = "Laptop",
            SerialNumber = serial,
            AcquireDate = new DateTime(2025, 6, 15),
        };

        [Fact]
        public async Task Company_and_type_match_whatever_their_case_and_the_result_counts_what_happened()
        {
            // "cis" and "laptop" pass the up-front checks, which ignore case; the save used to look
            // the company up case-sensitively and throw on it.
            _db.Asset.Add(new Asset
            {
                CompanyId = CompanyId, CompanyCode = "CIS", AssetTypeId = 1, AssetType = "Laptop",
                Brand = "Dell", Model = "5440", Description = "Old", SerialNumber = "SN-ON-FILE",
            });
            _db.SaveChanges();
            _db.ChangeTracker.Clear();

            var result = await App.UpsertImportAssetAsync(new()
            {
                Row("cis", "laptop", "SN-NEW-1"),
                Row("CIS", "Laptop", "SN-ON-FILE"),
                Row("CIS", "Laptop", "SN-NEW-2"),
            });

            Assert.True(result.IsSuccess, result.Message);
            Assert.Equal("Imported 2 new assets. Skipped 1 whose serial number is already on file.", result.Message);

            _db.ChangeTracker.Clear();
            var added = _db.Asset.AsNoTracking().Single(a => a.SerialNumber == "SN-NEW-1");
            Assert.Equal("CIS", added.CompanyCode);
            Assert.Equal("Laptop", added.AssetType);
            Assert.Equal(AllocationStatus.Free, added.Status);
            Assert.Equal("Old", _db.Asset.AsNoTracking().Single(a => a.SerialNumber == "SN-ON-FILE").Description);
        }
    }
}
