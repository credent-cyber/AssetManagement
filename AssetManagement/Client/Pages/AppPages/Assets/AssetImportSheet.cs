using System.Globalization;
using System.Text.RegularExpressions;
using AssetManagement.Dto.Models;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AssetManagement.Client.Pages.AppPages.Assets
{
    /// <summary>
    /// Reads the Assets page's import workbook — the layout of wwwroot/sample-data/AssetImportTemplate.xlsx:
    /// a header row, then one asset per row in columns A–J. Every problem is collected with its row
    /// and column so the whole sheet can be fixed in one pass; rows are only returned when there are none.
    /// </summary>
    public static class AssetImportSheet
    {
        /// <summary>What each template column holds, in order. The header cell must start with the key.</summary>
        private static readonly (string Key, string Title)[] Template =
        {
            ("companycode", "Company Code"),
            ("assetcateg", "Asset Category"),
            ("subcateg", "SubCategory"),
            ("make", "Make (Brand)"),
            ("model", "Model"),
            ("serialnumber", "SerialNumber"),
            ("macaddress", "Mac Address"),
            ("description", "Description"),
            ("acquiredate", "Acquire Date"),
            ("vendorname", "Vendor Name"),
        };

        // What people type into a text-formatted date cell. The template asks for dd-MM-yyyy.
        private static readonly string[] DateFormats =
            { "dd-MM-yyyy", "d-M-yyyy", "dd/MM/yyyy", "d/M/yyyy", "dd.MM.yyyy", "yyyy-MM-dd" };

        public sealed record Result(List<AssetImport> Rows, List<string> Errors);

        public static Result Parse(Stream workbook)
        {
            var rows = new List<AssetImport>();
            var errors = new List<string>();

            using var document = SpreadsheetDocument.Open(workbook, false);
            var book = document.WorkbookPart;
            var firstSheet = book?.Workbook.Sheets?.Elements<Sheet>().FirstOrDefault();
            if (book is null || firstSheet?.Id?.Value is not { } partId)
            {
                errors.Add("The workbook has no sheets.");
                return new Result(rows, errors);
            }

            var sheet = (WorksheetPart)book.GetPartById(partId);
            // InnerText rather than .Text: a string with mixed formatting is stored as runs, not one text.
            var shared = book.SharedStringTablePart?.SharedStringTable.Elements<SharedStringItem>()
                             .Select(s => s.InnerText).ToList() ?? new List<string>();

            var sheetRows = sheet.Worksheet.Descendants<Row>().ToList();
            var header = sheetRows.FirstOrDefault();
            if (header is null)
            {
                errors.Add("The sheet is empty. Start from the Template.");
                return new Result(rows, errors);
            }

            var headings = ReadCells(header, shared);
            for (var i = 0; i < Template.Length; i++)
            {
                var found = headings.TryGetValue(i, out var h) ? h : "";
                if (!Normalize(found).StartsWith(Template[i].Key, StringComparison.Ordinal))
                {
                    errors.Add($"This isn't the asset import template: column {ColumnName(i)} should be \"{Template[i].Title}\""
                               + (found.Length > 0 ? $", not \"{found}\"." : ", but it is empty.")
                               + " Download the Template and copy your rows into it.");
                    return new Result(rows, errors);
                }
            }

            var serialRows = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in sheetRows.Skip(1))
            {
                var cells = ReadCells(row, shared);
                // A template keeps formatting on rows nobody filled in; those are not assets.
                if (cells.Values.All(string.IsNullOrWhiteSpace)) continue;

                var rowNo = row.RowIndex?.Value ?? 0;
                string Text(int col) => cells.TryGetValue(col, out var v) ? v.Trim() : "";
                string Required(int col)
                {
                    var v = Text(col);
                    if (v.Length == 0) errors.Add($"Row {rowNo}: {Template[col].Title} (column {ColumnName(col)}) is empty.");
                    return v;
                }

                var asset = new AssetImport
                {
                    CompanyCode = Required(0).ToUpperInvariant(),
                    AssetType = Required(1),
                    SubAssetType = Text(2) is { Length: > 0 } sub ? sub : null,
                    Brand = Required(3),
                    Model = Required(4),
                    SerialNumber = Required(5),
                    MacAddress = Text(6),
                    Description = Required(7),
                    VendorName = Text(9),
                };

                var acquired = Required(8);
                if (acquired.Length > 0)
                {
                    if (TryParseDate(acquired, out var date)) asset.AcquireDate = date;
                    else errors.Add($"Row {rowNo}: Acquire Date \"{acquired}\" isn't a date. Use dd-MM-yyyy, e.g. 25-09-2026.");
                }

                if (asset.SerialNumber.Length > 0)
                {
                    if (serialRows.TryGetValue(asset.SerialNumber, out var firstRow))
                        errors.Add($"Row {rowNo}: serial number {asset.SerialNumber} is already on row {firstRow}.");
                    else
                        serialRows[asset.SerialNumber] = rowNo;
                }

                rows.Add(asset);
            }

            if (errors.Count > 0) rows.Clear();
            return new Result(rows, errors);
        }

        /// <summary>A row's cell text by zero-based column. Cells a writer left out are simply absent.</summary>
        private static Dictionary<int, string> ReadCells(Row row, List<string> shared)
        {
            var cells = new Dictionary<int, string>();
            var next = 0;
            foreach (var cell in row.Elements<Cell>())
            {
                // Some writers omit the reference and rely on order.
                var col = cell.CellReference?.Value is { } reference ? ColumnIndex(reference) : next;
                next = col + 1;

                // The raw t attribute, not DataType.Value: CellValues is an enum in OpenXml 2 (what this
                // client ships with) and a struct in OpenXml 3 (what the server loads), and comparing
                // it compiled against one and run against the other silently never matches.
                var type = cell.DataType?.InnerText;
                string value;
                if (type == "s")
                    value = int.TryParse(cell.CellValue?.Text, out var i) && i >= 0 && i < shared.Count ? shared[i] : "";
                else if (type == "inlineStr")
                    value = cell.InlineString?.InnerText ?? "";
                else
                    value = cell.CellValue?.Text ?? "";
                cells[col] = value;
            }
            return cells;
        }

        // An Excel date is a serial day number; a text cell holds whatever was typed.
        private static bool TryParseDate(string value, out DateTime date)
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial)
                && serial is > 0 and < 2958466)
            {
                date = DateTime.FromOADate(serial).Date;
                return true;
            }
            return DateTime.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }

        private static string Normalize(string heading) => Regex.Replace(heading.ToLowerInvariant(), "[^a-z]", "");

        private static int ColumnIndex(string reference)
        {
            var index = 0;
            foreach (var ch in reference)
            {
                if (ch is < 'A' or > 'Z') break;
                index = index * 26 + (ch - 'A' + 1);
            }
            return index - 1;
        }

        private static string ColumnName(int index) => ((char)('A' + index)).ToString();
    }
}
