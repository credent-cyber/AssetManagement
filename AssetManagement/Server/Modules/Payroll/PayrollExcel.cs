using AssetManagement.Shared.Helpers;
using AssetManagement.Dto.Modules.Payroll;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AssetManagement.Server.Modules.Payroll
{
    /// <summary>
    /// Renders a payroll run to .xlsx for Accounts.
    ///
    /// Money is written as real numbers with a currency format, not as text. A register that arrives
    /// as strings cannot be summed, sorted or reconciled in the spreadsheet it was exported to, which
    /// defeats the point of exporting it — and the existing attendance export makes exactly that
    /// mistake, so this does not follow it.
    /// </summary>
    public static class PayrollExcel
    {
        // Style indices, in the order they are appended to CellFormats below.
        private const uint StyleDefault = 0;
        private const uint StyleTitle = 1;
        private const uint StyleSubtitle = 2;
        private const uint StyleHeader = 3;
        private const uint StyleText = 4;
        private const uint StyleMoney = 5;
        private const uint StyleDays = 6;
        private const uint StyleInt = 7;
        private const uint StyleTotalLabel = 8;
        private const uint StyleTotalMoney = 9;

        public static byte[] Register(PayrollRunDetail detail)
        {
            var run = detail.Run;
            var lines = detail.Lines;

            using var ms = new MemoryStream();
            using (var doc = SpreadsheetDocument.Create(ms, SpreadsheetDocumentType.Workbook))
            {
                var wbPart = doc.AddWorkbookPart();
                wbPart.Workbook = new Workbook();

                wbPart.AddNewPart<WorkbookStylesPart>().Stylesheet = BuildStylesheet();
                wbPart.WorkbookStylesPart!.Stylesheet.Save();

                var wsPart = wbPart.AddNewPart<WorksheetPart>();
                var sheetData = new SheetData();

                var worksheet = new Worksheet();
                worksheet.Append(Columns());

                // The header sits on row 5; freezing below it keeps the column names visible while
                // scrolling a register that is one row per employee.
                var views = new SheetViews(new SheetView
                {
                    WorkbookViewId = 0U,
                    Pane = new Pane
                    {
                        VerticalSplit = 5D,
                        TopLeftCell = "A6",
                        ActivePane = PaneValues.BottomLeft,
                        State = PaneStateValues.Frozen,
                    },
                });
                worksheet.InsertAt(views, 0);
                worksheet.Append(sheetData);
                wsPart.Worksheet = worksheet;

                var sheets = wbPart.Workbook.AppendChild(new Sheets());
                sheets.Append(new Sheet
                {
                    Id = wbPart.GetIdOfPart(wsPart),
                    SheetId = 1U,
                    Name = $"{Month(run.Month)} {run.Year}",
                });

                // --- title block ---------------------------------------------------------------
                sheetData.Append(Row(1, Cell("A", 1, $"Payroll register — {Month(run.Month)} {run.Year}", StyleTitle)));

                var status = run.Status == PayrollRunStatus.Finalised
                    ? $"Finalised {run.FinalisedAt.ToDisplayDate()}" + (string.IsNullOrWhiteSpace(run.FinalisedBy) ? "" : $" by {run.FinalisedBy}")
                    : "Draft — not yet finalised";
                sheetData.Append(Row(2, Cell("A", 2, status, StyleSubtitle)));

                sheetData.Append(Row(3, Cell("A", 3,
                    $"{lines.Count} employee(s) · {run.WorkingDays} working days · generated {run.GeneratedAt.ToDisplayDateTime()}" +
                    (string.IsNullOrWhiteSpace(run.GeneratedBy) ? "" : $" by {run.GeneratedBy}"),
                    StyleSubtitle)));

                // row 4 left blank as a spacer

                // --- header --------------------------------------------------------------------
                var headers = new[]
                {
                    "Employee", "Code", "Department", "Designation",
                    "Monthly CTC", "Basic", "HRA", "Conveyance", "Gross",
                    "Working days", "Payable days", "LOP days",
                    "Present", "Leave", "Half days", "Absent",
                    "Earned basic", "Earned HRA", "Earned conveyance", "Earned gross",
                    "LOP amount", "Deductions", "Net pay",
                };

                var headerRow = new Row { RowIndex = 5U, Height = 30D, CustomHeight = true };
                for (var i = 0; i < headers.Length; i++)
                    headerRow.Append(Cell(ColumnName(i + 1), 5, headers[i], StyleHeader));
                sheetData.Append(headerRow);

                // --- one row per employee ------------------------------------------------------
                var r = 6U;
                foreach (var l in lines)
                {
                    var row = new Row { RowIndex = r };
                    var c = 1;

                    row.Append(Cell(ColumnName(c++), r, l.EmployeeName, StyleText));
                    row.Append(Cell(ColumnName(c++), r, l.EmployeeCode ?? "", StyleText));
                    row.Append(Cell(ColumnName(c++), r, l.Department ?? "", StyleText));
                    row.Append(Cell(ColumnName(c++), r, l.Designation ?? "", StyleText));

                    row.Append(Num(ColumnName(c++), r, l.MonthlyCtc, StyleMoney));
                    row.Append(Num(ColumnName(c++), r, l.Basic, StyleMoney));
                    row.Append(Num(ColumnName(c++), r, l.Hra, StyleMoney));
                    row.Append(Num(ColumnName(c++), r, l.Conveyance, StyleMoney));
                    row.Append(Num(ColumnName(c++), r, l.GrossMonthly, StyleMoney));

                    row.Append(Num(ColumnName(c++), r, l.WorkingDays, StyleInt));
                    row.Append(Num(ColumnName(c++), r, l.PayableDays, StyleDays));
                    row.Append(Num(ColumnName(c++), r, l.LopDays, StyleDays));

                    row.Append(Num(ColumnName(c++), r, l.PresentDays, StyleInt));
                    row.Append(Num(ColumnName(c++), r, l.PaidLeaveDays, StyleInt));
                    row.Append(Num(ColumnName(c++), r, l.HalfDays, StyleInt));
                    row.Append(Num(ColumnName(c++), r, l.AbsentDays, StyleInt));

                    row.Append(Num(ColumnName(c++), r, l.EarnedBasic, StyleMoney));
                    row.Append(Num(ColumnName(c++), r, l.EarnedHra, StyleMoney));
                    row.Append(Num(ColumnName(c++), r, l.EarnedConveyance, StyleMoney));
                    row.Append(Num(ColumnName(c++), r, l.EarnedGross, StyleMoney));
                    row.Append(Num(ColumnName(c++), r, l.LopAmount, StyleMoney));
                    row.Append(Num(ColumnName(c++), r, l.TotalDeductions, StyleMoney));
                    row.Append(Num(ColumnName(c), r, l.NetPay, StyleMoney));

                    sheetData.Append(row);
                    r++;
                }

                // --- totals --------------------------------------------------------------------
                if (lines.Count > 0)
                {
                    var totals = new Row { RowIndex = r };
                    totals.Append(Cell("A", r, "Total", StyleTotalLabel));
                    for (var i = 2; i <= 16; i++) totals.Append(Cell(ColumnName(i), r, "", StyleTotalLabel));

                    // Real SUM formulas rather than baked numbers: Accounts can delete a row and the
                    // total follows, which is what a register in a spreadsheet is for.
                    var first = 6;
                    var last = (int)r - 1;
                    foreach (var col in new[] { 17, 18, 19, 20, 21, 22, 23 })
                    {
                        var name = ColumnName(col);
                        totals.Append(Formula(name, r, $"SUM({name}{first}:{name}{last})", StyleTotalMoney));
                    }
                    sheetData.Append(totals);
                }

                wbPart.Workbook.Save();
            }

            return ms.ToArray();
        }

        // --- sheet furniture -----------------------------------------------------------------

        private static Columns Columns() => new(
            new Column { Min = 1U, Max = 1U, Width = 26D, CustomWidth = true },   // employee
            new Column { Min = 2U, Max = 2U, Width = 12D, CustomWidth = true },   // code
            new Column { Min = 3U, Max = 4U, Width = 18D, CustomWidth = true },   // dept / designation
            new Column { Min = 5U, Max = 9U, Width = 14D, CustomWidth = true },   // agreed figures
            new Column { Min = 10U, Max = 16U, Width = 11D, CustomWidth = true }, // day counts
            new Column { Min = 17U, Max = 23U, Width = 15D, CustomWidth = true }); // earned figures

        private static Row Row(uint index, params Cell[] cells)
        {
            var row = new Row { RowIndex = index };
            foreach (var c in cells) row.Append(c);
            return row;
        }

        private static Cell Cell(string column, uint row, string value, uint style) => new()
        {
            CellReference = column + row,
            StyleIndex = style,
            DataType = CellValues.InlineString,
            InlineString = new InlineString(new Text(value ?? string.Empty)),
        };

        private static Cell Num(string column, uint row, decimal value, uint style) => new()
        {
            CellReference = column + row,
            StyleIndex = style,
            DataType = CellValues.Number,
            CellValue = new CellValue(value.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };

        private static Cell Formula(string column, uint row, string formula, uint style) => new()
        {
            CellReference = column + row,
            StyleIndex = style,
            CellFormula = new CellFormula(formula),
        };

        private static string ColumnName(int index)
        {
            var name = string.Empty;
            while (index > 0)
            {
                var rem = (index - 1) % 26;
                name = (char)('A' + rem) + name;
                index = (index - 1) / 26;
            }
            return name;
        }

        private static string Month(int month) => month is >= 1 and <= 12
            ? System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month)
            : month.ToString();

        /// <summary>
        /// Fonts, fills, borders and number formats, in the exact order the Style* constants index
        /// into. OpenXML addresses these positionally, so appending one in the middle silently
        /// restyles every cell below it.
        /// </summary>
        private static Stylesheet BuildStylesheet() => new(
            new NumberingFormats(
                new NumberingFormat { NumberFormatId = 164U, FormatCode = "#,##0.00" },
                new NumberingFormat { NumberFormatId = 165U, FormatCode = "0.##" })
            { Count = 2U },

            new Fonts(
                new Font(new FontSize { Val = 11D }, new FontName { Val = "Calibri" }),                                  // 0 body
                new Font(new Bold(), new FontSize { Val = 15D }, new FontName { Val = "Calibri" }),                      // 1 title
                new Font(new FontSize { Val = 9D }, new Color { Rgb = "FF6B7280" }, new FontName { Val = "Calibri" }),   // 2 subtitle
                new Font(new Bold(), new FontSize { Val = 10D }, new Color { Rgb = "FFFFFFFF" }, new FontName { Val = "Calibri" }), // 3 header
                new Font(new Bold(), new FontSize { Val = 11D }, new FontName { Val = "Calibri" }))                      // 4 totals
            { Count = 5U },

            new Fills(
                new Fill(new PatternFill { PatternType = PatternValues.None }),                                          // 0 required
                new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),                                       // 1 required
                new Fill(new PatternFill(new ForegroundColor { Rgb = "FF1F2937" }) { PatternType = PatternValues.Solid }))// 2 header
            { Count = 3U },

            new Borders(
                new Border(),                                                                                            // 0 none
                new Border(new BottomBorder(new Color { Rgb = "FFE5E7EB" }) { Style = BorderStyleValues.Thin }),          // 1 row rule
                new Border(new TopBorder(new Color { Rgb = "FF9CA3AF" }) { Style = BorderStyleValues.Medium }))           // 2 totals rule
            { Count = 3U },

            new CellFormats(
                new CellFormat(),                                                                                        // 0 default
                new CellFormat { FontId = 1U, ApplyFont = true },                                                        // 1 title
                new CellFormat { FontId = 2U, ApplyFont = true },                                                        // 2 subtitle
                new CellFormat                                                                                          // 3 header
                {
                    FontId = 3U, FillId = 2U, ApplyFont = true, ApplyFill = true,
                    Alignment = new Alignment { WrapText = true, Vertical = VerticalAlignmentValues.Center, Horizontal = HorizontalAlignmentValues.Center },
                    ApplyAlignment = true,
                },
                new CellFormat { BorderId = 1U, ApplyBorder = true },                                                    // 4 text
                new CellFormat { NumberFormatId = 164U, BorderId = 1U, ApplyNumberFormat = true, ApplyBorder = true },    // 5 money
                new CellFormat { NumberFormatId = 165U, BorderId = 1U, ApplyNumberFormat = true, ApplyBorder = true },    // 6 days
                new CellFormat { NumberFormatId = 1U, BorderId = 1U, ApplyNumberFormat = true, ApplyBorder = true },      // 7 integer
                new CellFormat { FontId = 4U, BorderId = 2U, ApplyFont = true, ApplyBorder = true },                      // 8 totals label
                new CellFormat                                                                                          // 9 totals money
                {
                    FontId = 4U, NumberFormatId = 164U, BorderId = 2U,
                    ApplyFont = true, ApplyNumberFormat = true, ApplyBorder = true,
                })
            { Count = 10U });
    }
}
