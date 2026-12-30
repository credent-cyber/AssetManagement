using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Exit;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AssetManagement.Server.Modules.Exit
{
    public static class ExitReportExcel
    {
        public static byte[] Generate(List<ExitCase> cases, ExitAnalyticsDto analytics)
        {
            using var ms = new MemoryStream();
            using (var doc = SpreadsheetDocument.Create(ms, SpreadsheetDocumentType.Workbook))
            {
                var wbPart = doc.AddWorkbookPart();
                wbPart.Workbook = new Workbook();
                var sheets = wbPart.Workbook.AppendChild(new Sheets());

                uint sheetId = 1U;

                // -------------------------------------------------------------
                // Sheet 1: Exit Cases
                // -------------------------------------------------------------
                {
                    var wsPart = wbPart.AddNewPart<WorksheetPart>();
                    var sheetData = new SheetData();
                    wsPart.Worksheet = new Worksheet(sheetData);
                    sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = sheetId++, Name = "Exit Cases" });

                    var header = new Row();
                    header.Append(
                        Text("Case ID"),
                        Text("Employee Code"),
                        Text("Employee Name"),
                        Text("Department"),
                        Text("Designation"),
                        Text("Exit Type"),
                        Text("Status"),
                        Text("Submitted Date"),
                        Text("Requested LWD"),
                        Text("Approved LWD"),
                        Text("Notice Days"),
                        Text("Reason Category"),
                        Text("Reason / Remarks"),
                        Text("Total Tasks"),
                        Text("Cleared Tasks"),
                        Text("Completed Date")
                    );
                    sheetData.Append(header);

                    foreach (var c in cases)
                    {
                        var row = new Row();
                        var totalItems = c.Items?.Count ?? 0;
                        var clearedItems = c.Items?.Count(i => i.Status == ClearanceItemStatus.Cleared) ?? 0;

                        row.Append(
                            Text(c.Id.ToString()),
                            Text(c.Employee?.EmployeeId ?? "—"),
                            Text(c.Employee?.EmployeeName ?? "—"),
                            Text(c.Employee?.Department ?? "—"),
                            Text(c.Employee?.Designation ?? "—"),
                            Text(c.Type.ToString()),
                            Text(c.Status.ToString()),
                            Text(c.SubmittedAt.ToString("yyyy-MM-dd")),
                            Text(c.RequestedLwd?.ToString("yyyy-MM-dd") ?? "—"),
                            Text(c.ApprovedLwd?.ToString("yyyy-MM-dd") ?? "—"),
                            Text(c.NoticeDays.ToString()),
                            Text(c.ReasonCategory ?? "—"),
                            Text(c.Reason ?? "—"),
                            Text(totalItems.ToString()),
                            Text(clearedItems.ToString()),
                            Text(c.CompletedAt?.ToString("yyyy-MM-dd") ?? "—")
                        );
                        sheetData.Append(row);
                    }
                }

                // -------------------------------------------------------------
                // Sheet 2: Clearance Checklist Items
                // -------------------------------------------------------------
                {
                    var wsPart = wbPart.AddNewPart<WorksheetPart>();
                    var sheetData = new SheetData();
                    wsPart.Worksheet = new Worksheet(sheetData);
                    sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = sheetId++, Name = "Clearance Checklist" });

                    var header = new Row();
                    header.Append(
                        Text("Case ID"),
                        Text("Employee Code"),
                        Text("Employee Name"),
                        Text("Department Desk"),
                        Text("Task Title"),
                        Text("Mandatory"),
                        Text("Status"),
                        Text("Due Date"),
                        Text("Decided By"),
                        Text("Decided At"),
                        Text("Remark / Note"),
                        Text("Recovery Amount")
                    );
                    sheetData.Append(header);

                    foreach (var c in cases)
                    {
                        var empCode = c.Employee?.EmployeeId ?? "—";
                        var empName = c.Employee?.EmployeeName ?? "—";

                        if (c.Items != null)
                        {
                            foreach (var it in c.Items)
                            {
                                var row = new Row();
                                row.Append(
                                    Text(c.Id.ToString()),
                                    Text(empCode),
                                    Text(empName),
                                    Text(it.Team.ToString()),
                                    Text(it.Title),
                                    Text(it.Mandatory ? "Yes" : "No"),
                                    Text(it.Status.ToString()),
                                    Text(it.DueDate?.ToString("yyyy-MM-dd") ?? "—"),
                                    Text(it.DecidedBy ?? "—"),
                                    Text(it.DecidedAt?.ToString("yyyy-MM-dd HH:mm") ?? "—"),
                                    Text(it.Remark ?? "—"),
                                    Text(it.RecoveryAmount.HasValue ? it.RecoveryAmount.Value.ToString("F2") : "0.00")
                                );
                                sheetData.Append(row);
                            }
                        }
                    }
                }

                // -------------------------------------------------------------
                // Sheet 3: Analytics & KPIs Summary
                // -------------------------------------------------------------
                {
                    var wsPart = wbPart.AddNewPart<WorksheetPart>();
                    var sheetData = new SheetData();
                    wsPart.Worksheet = new Worksheet(sheetData);
                    sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = sheetId++, Name = "Executive Summary" });

                    var header = new Row();
                    header.Append(Text("Executive KPI"), Text("Metric Value"));
                    sheetData.Append(header);

                    sheetData.Append(MakeKpiRow("Total Exit Cases", analytics.TotalExitsCount.ToString()));
                    sheetData.Append(MakeKpiRow("Active In Clearance", analytics.ActiveInClearanceCount.ToString()));
                    sheetData.Append(MakeKpiRow("Completed Exits", analytics.CompletedExitsCount.ToString()));
                    sheetData.Append(MakeKpiRow("Withdrawn Exits", analytics.WithdrawnExitsCount.ToString()));
                    sheetData.Append(MakeKpiRow("Average Turnaround Days", $"{analytics.AverageTurnaroundDays:F1} days"));
                    sheetData.Append(MakeKpiRow("Average Notice Days", $"{analytics.AverageNoticeDays:F1} days"));
                    sheetData.Append(MakeKpiRow("Total Recovery Dues (INR)", analytics.TotalRecoveryDuesAmount.ToString("N2")));

                    sheetData.Append(new Row());

                    var rHeader = new Row();
                    rHeader.Append(Text("Exit Reason Category"), Text("Cases Count"), Text("Share (%)"));
                    sheetData.Append(rHeader);

                    foreach (var r in analytics.ReasonDistribution)
                    {
                        var row = new Row();
                        row.Append(Text(r.ReasonCategory), Text(r.Count.ToString()), Text($"{r.Percentage:F1}%"));
                        sheetData.Append(row);
                    }

                    sheetData.Append(new Row());

                    var dHeader = new Row();
                    dHeader.Append(Text("Clearance Desk"), Text("Total Tasks"), Text("Cleared"), Text("Blocked"), Text("Pending"), Text("Avg Clearance Hours"));
                    sheetData.Append(dHeader);

                    foreach (var d in analytics.DepartmentTurnaround)
                    {
                        var row = new Row();
                        row.Append(
                            Text(d.TeamName),
                            Text(d.TotalItems.ToString()),
                            Text(d.ClearedCount.ToString()),
                            Text(d.BlockedCount.ToString()),
                            Text(d.PendingCount.ToString()),
                            Text($"{d.AverageHoursToClear:F1} hrs")
                        );
                        sheetData.Append(row);
                    }
                }
            }

            return ms.ToArray();
        }

        private static Row MakeKpiRow(string label, string val)
        {
            var r = new Row();
            r.Append(Text(label), Text(val));
            return r;
        }

        private static Cell Text(string val) => new()
        {
            DataType = CellValues.String,
            CellValue = new CellValue(val ?? "")
        };
    }
}
