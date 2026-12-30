using System;
using System.IO;
using AssetManagement.Dto.Modules.Attendance;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AssetManagement.Server.Modules.Attendance
{
    public static class LeadershipInsightsExcel
    {
        public static byte[] Generate(LeadershipInsightsSummaryDto data)
        {
            using var ms = new MemoryStream();
            using (var doc = SpreadsheetDocument.Create(ms, SpreadsheetDocumentType.Workbook))
            {
                var wbPart = doc.AddWorkbookPart();
                wbPart.Workbook = new Workbook();
                var sheets = wbPart.Workbook.AppendChild(new Sheets());

                uint sheetId = 1U;

                // -------------------------------------------------------------
                // Sheet 1: Attendance Trend
                // -------------------------------------------------------------
                {
                    var wsPart = wbPart.AddNewPart<WorksheetPart>();
                    var sheetData = new SheetData();
                    wsPart.Worksheet = new Worksheet(sheetData);
                    sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = sheetId++, Name = "Attendance Trend" });

                    var header = new Row();
                    header.Append(
                        Text("Date"),
                        Text("Day"),
                        Text("Present"),
                        Text("Absent"),
                        Text("Half-Day"),
                        Text("Leave"),
                        Text("WFH"),
                        Text("Client Visit"),
                        Text("Total Active")
                    );
                    sheetData.Append(header);

                    foreach (var item in data.AttendanceTrends)
                    {
                        var row = new Row();
                        row.Append(
                            Text(item.Date.ToString("yyyy-MM-dd")),
                            Text(item.DayName),
                            Text(item.Present.ToString()),
                            Text(item.Absent.ToString()),
                            Text(item.HalfDay.ToString()),
                            Text(item.OnLeave.ToString()),
                            Text(item.Wfh.ToString()),
                            Text(item.ClientVisit.ToString()),
                            Text(item.TotalActive.ToString())
                        );
                        sheetData.Append(row);
                    }
                }

                // -------------------------------------------------------------
                // Sheet 2: Late Arrival Pattern
                // -------------------------------------------------------------
                {
                    var wsPart = wbPart.AddNewPart<WorksheetPart>();
                    var sheetData = new SheetData();
                    wsPart.Worksheet = new Worksheet(sheetData);
                    sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = sheetId++, Name = "Late Pattern" });

                    // Section 1: By Day of Week
                    var sec1 = new Row();
                    sec1.Append(Text("Late Arrivals by Day of Week"));
                    sheetData.Append(sec1);

                    var h1 = new Row();
                    h1.Append(Text("Day"), Text("Total Punches"), Text("Late Count"), Text("Late Rate (%)"));
                    sheetData.Append(h1);

                    foreach (var dow in data.LatePatterns.DayOfWeekBreakdown)
                    {
                        var row = new Row();
                        row.Append(
                            Text(dow.DayName),
                            Text(dow.TotalPunches.ToString()),
                            Text(dow.LateCount.ToString()),
                            Text($"{dow.LatePercent:0.0}%")
                        );
                        sheetData.Append(row);
                    }

                    sheetData.Append(new Row());

                    // Section 2: By Department
                    var sec2 = new Row();
                    sec2.Append(Text("Late Arrivals by Department"));
                    sheetData.Append(sec2);

                    var h2 = new Row();
                    h2.Append(Text("Department"), Text("Employees"), Text("Late Count"), Text("Total Late Minutes"), Text("Late Rate (%)"));
                    sheetData.Append(h2);

                    foreach (var dept in data.LatePatterns.DepartmentBreakdown)
                    {
                        var row = new Row();
                        row.Append(
                            Text(dept.Department),
                            Text(dept.EmployeeCount.ToString()),
                            Text(dept.LateCount.ToString()),
                            Text(dept.TotalLateMinutes.ToString()),
                            Text($"{dept.LateRate:0.0}%")
                        );
                        sheetData.Append(row);
                    }
                }

                // -------------------------------------------------------------
                // Sheet 3: Department Comparison
                // -------------------------------------------------------------
                {
                    var wsPart = wbPart.AddNewPart<WorksheetPart>();
                    var sheetData = new SheetData();
                    wsPart.Worksheet = new Worksheet(sheetData);
                    sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = sheetId++, Name = "Dept Comparison" });

                    var header = new Row();
                    header.Append(
                        Text("Rank"),
                        Text("Department"),
                        Text("Headcount"),
                        Text("Tracked Days"),
                        Text("Present Days"),
                        Text("Attendance Rate (%)"),
                        Text("Late Count"),
                        Text("Avg Late Mins / Emp"),
                        Text("Leave Days Used"),
                        Text("Leave Utilization (%)")
                    );
                    sheetData.Append(header);

                    foreach (var dept in data.DepartmentComparisons)
                    {
                        var row = new Row();
                        row.Append(
                            Text(dept.Rank.ToString()),
                            Text(dept.Department),
                            Text(dept.EmployeeCount.ToString()),
                            Text(dept.TotalTrackedDays.ToString()),
                            Text(dept.PresentDays.ToString()),
                            Text($"{dept.AttendancePercent:0.0}%"),
                            Text(dept.LateCount.ToString()),
                            Text($"{dept.AvgLateMinutesPerEmployee:0.0}"),
                            Text(dept.LeaveDaysUsed.ToString("0.#")),
                            Text($"{dept.LeaveUtilizationPercent:0.0}%")
                        );
                        sheetData.Append(row);
                    }
                }

                // -------------------------------------------------------------
                // Sheet 4: Leave Utilization
                // -------------------------------------------------------------
                {
                    var wsPart = wbPart.AddNewPart<WorksheetPart>();
                    var sheetData = new SheetData();
                    wsPart.Worksheet = new Worksheet(sheetData);
                    sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = sheetId++, Name = "Leave Utilization" });

                    var sec1 = new Row();
                    sec1.Append(Text("Leave Distribution by Type"));
                    sheetData.Append(sec1);

                    var h1 = new Row();
                    h1.Append(Text("Leave Type"), Text("Code"), Text("Total Days Taken"), Text("Share (%)"));
                    sheetData.Append(h1);

                    foreach (var lt in data.LeaveUtilization.TypeDistribution)
                    {
                        var row = new Row();
                        row.Append(
                            Text(lt.LeaveTypeName),
                            Text(lt.LeaveTypeCode),
                            Text(lt.TotalDaysTaken.ToString("0.#")),
                            Text($"{lt.Percentage:0.0}%")
                        );
                        sheetData.Append(row);
                    }

                    sheetData.Append(new Row());

                    var sec2 = new Row();
                    sec2.Append(Text("Seasonal Trend (Monthly Volume)"));
                    sheetData.Append(sec2);

                    var h2 = new Row();
                    h2.Append(Text("Month"), Text("Request Count"), Text("Total Days"));
                    sheetData.Append(h2);

                    foreach (var m in data.LeaveUtilization.SeasonalTrends)
                    {
                        var row = new Row();
                        row.Append(
                            Text(m.MonthName),
                            Text(m.RequestCount.ToString()),
                            Text(m.TotalDays.ToString("0.#"))
                        );
                        sheetData.Append(row);
                    }
                }

                // -------------------------------------------------------------
                // Sheet 5: Risk Flags
                // -------------------------------------------------------------
                {
                    var wsPart = wbPart.AddNewPart<WorksheetPart>();
                    var sheetData = new SheetData();
                    wsPart.Worksheet = new Worksheet(sheetData);
                    sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = sheetId++, Name = "Risk Flags" });

                    var header = new Row();
                    header.Append(
                        Text("Employee Code"),
                        Text("Employee Name"),
                        Text("Department"),
                        Text("Designation"),
                        Text("Late Count"),
                        Text("Client Visits"),
                        Text("Comp-Offs Earned"),
                        Text("Absent / Half-Days"),
                        Text("Triggered Flags"),
                        Text("Risk Summary")
                    );
                    sheetData.Append(header);

                    foreach (var flag in data.RiskFlags)
                    {
                        var row = new Row();
                        row.Append(
                            Text(flag.EmployeeCode),
                            Text(flag.EmployeeName),
                            Text(flag.Department),
                            Text(flag.Designation),
                            Text(flag.LateCount.ToString()),
                            Text(flag.ClientVisitCount.ToString()),
                            Text(flag.CompOffEarnedCount.ToString()),
                            Text(flag.AbsentAndHalfDays.ToString()),
                            Text(string.Join(", ", flag.TriggeredFlags)),
                            Text(flag.PrimaryRiskSummary)
                        );
                        sheetData.Append(row);
                    }
                }

                wbPart.Workbook.Save();
            }
            return ms.ToArray();
        }

        private static Cell Text(string? value) =>
            new(new CellValue(value ?? string.Empty)) { DataType = CellValues.String };
    }
}
