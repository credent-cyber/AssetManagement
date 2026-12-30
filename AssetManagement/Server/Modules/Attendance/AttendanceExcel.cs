using AssetManagement.Shared.Helpers;
using AssetManagement.Dto.Modules.Attendance;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AssetManagement.Server.Modules.Attendance
{
    /// <summary>Renders the attendance register (muster) to an .xlsx workbook — the canonical payroll artifact.</summary>
    public static class AttendanceExcel
    {
        public static byte[] Muster(MusterReport report)
        {
            using var ms = new MemoryStream();
            using (var doc = SpreadsheetDocument.Create(ms, SpreadsheetDocumentType.Workbook))
            {
                var wbPart = doc.AddWorkbookPart();
                wbPart.Workbook = new Workbook();
                var wsPart = wbPart.AddNewPart<WorksheetPart>();
                var sheetData = new SheetData();
                wsPart.Worksheet = new Worksheet(sheetData);

                var sheets = wbPart.Workbook.AppendChild(new Sheets());
                sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = 1U, Name = "Register" });

                var header = new Row();
                header.Append(Text("Employee"), Text("Code"));
                foreach (var d in report.Dates) header.Append(Text(d.ToDayMonth()));
                header.Append(Text("Present"), Text("Absent"), Text("Leave"), Text("Late"), Text("Worked (h)"), Text("OT (h)"));
                sheetData.Append(header);

                foreach (var row in report.Items)
                {
                    var tr = new Row();
                    tr.Append(Text(row.EmployeeName), Text(row.EmployeeCode));
                    foreach (var c in row.Cells) tr.Append(Text(c.Code));
                    tr.Append(
                        Text(row.PresentDays.ToString("0.#")),
                        Text(row.AbsentDays.ToString()),
                        Text(row.LeaveDays.ToString("0.#")),
                        Text(row.LateMarks.ToString()),
                        Text((row.WorkedMinutes / 60.0).ToString("0.0")),
                        Text((row.OvertimeMinutes / 60.0).ToString("0.0")));
                    sheetData.Append(tr);
                }

                wbPart.Workbook.Save();
            }
            return ms.ToArray();
        }

        public static byte[] EmployeeMonthlyRecord(AttendanceRecordMonthDto data)
        {
            using var ms = new MemoryStream();
            using (var doc = SpreadsheetDocument.Create(ms, SpreadsheetDocumentType.Workbook))
            {
                var wbPart = doc.AddWorkbookPart();
                wbPart.Workbook = new Workbook();
                var wsPart = wbPart.AddNewPart<WorksheetPart>();
                var sheetData = new SheetData();
                wsPart.Worksheet = new Worksheet(sheetData);

                var sheets = wbPart.Workbook.AppendChild(new Sheets());
                var monthName = new DateTime(data.Summary.Year, data.Summary.Month, 1).ToString("MMM yyyy");
                sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = 1U, Name = $"{monthName}" });

                // Employee Metadata Rows
                var r1 = new Row();
                r1.Append(Text("Attendance Record"), Text(monthName));
                sheetData.Append(r1);

                var r2 = new Row();
                r2.Append(Text("Employee Name:"), Text(data.Employee.EmployeeName), Text("Employee Code:"), Text(data.Employee.EmployeeId));
                sheetData.Append(r2);

                var r3 = new Row();
                r3.Append(Text("Designation:"), Text(data.Employee.Designation), Text("Department:"), Text(data.Employee.Department));
                sheetData.Append(r3);

                // Summary Row
                var r4 = new Row();
                r4.Append(
                    Text("Present Days:"), Text(data.Summary.PresentDays.ToString()),
                    Text("Absent Days:"), Text(data.Summary.AbsentDays.ToString()),
                    Text("Leaves:"), Text(data.Summary.LeavesTaken.ToString("0.#")),
                    Text("Late Count:"), Text(data.Summary.LateCount.ToString()),
                    Text("Total Worked Hours:"), Text((data.Summary.TotalWorkedMinutes / 60.0).ToString("0.0"))
                );
                sheetData.Append(r4);

                // Empty spacing row
                sheetData.Append(new Row());

                // Table Header
                var th = new Row();
                th.Append(
                    Text("Date"),
                    Text("Day"),
                    Text("Status"),
                    Text("Work Mode"),
                    Text("Check-In Time"),
                    Text("Check-Out Time"),
                    Text("Worked Hours"),
                    Text("Late (Minutes)"),
                    Text("Check-In Location"),
                    Text("Notes / Reason")
                );
                sheetData.Append(th);

                // Table Data Rows
                foreach (var day in data.Days)
                {
                    var row = new Row();
                    var mode = day.IsFieldCheckIn ? "Field Visit" : (day.IsWfh ? "Work From Home" : "Office");
                    var inTime = day.CheckInTime?.ToString("hh:mm tt") ?? "-";
                    var outTime = day.CheckOutTime?.ToString("hh:mm tt") ?? "-";
                    var workedHours = day.WorkedMinutes > 0 ? (day.WorkedMinutes / 60.0).ToString("0.0") : "-";
                    var lateMins = day.LateMinutes > 0 ? day.LateMinutes.ToString() : "-";
                    var loc = day.CheckInLocation ?? "-";
                    var notes = day.FieldReason ?? day.LeaveTypeName ?? day.HolidayName ?? day.WorkingDayTitle ?? string.Empty;

                    row.Append(
                        Text(day.Date.ToString("yyyy-MM-dd")),
                        Text(day.DayOfWeek),
                        Text(day.RawStatus),
                        Text(mode),
                        Text(inTime),
                        Text(outTime),
                        Text(workedHours),
                        Text(lateMins),
                        Text(loc),
                        Text(notes)
                    );
                    sheetData.Append(row);
                }

                wbPart.Workbook.Save();
            }
            return ms.ToArray();
        }

        public static byte[] EmployeeHistoryExcel(EmployeeAttendanceHistoryResultDto data)
        {
            using var ms = new MemoryStream();
            using (var doc = SpreadsheetDocument.Create(ms, SpreadsheetDocumentType.Workbook))
            {
                var wbPart = doc.AddWorkbookPart();
                wbPart.Workbook = new Workbook();
                var wsPart = wbPart.AddNewPart<WorksheetPart>();
                var sheetData = new SheetData();
                wsPart.Worksheet = new Worksheet(sheetData);

                var sheets = wbPart.Workbook.AppendChild(new Sheets());
                sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = 1U, Name = "Attendance Details" });

                // Title
                var r1 = new Row();
                r1.Append(Text("Employee Attendance Report"), Text($"{data.From:yyyy-MM-dd} to {data.To:yyyy-MM-dd}"));
                sheetData.Append(r1);

                // Employee Info
                var r2 = new Row();
                r2.Append(Text("Employee Name:"), Text(data.EmployeeName), Text("Employee Code:"), Text(data.EmployeeCode));
                sheetData.Append(r2);

                var r3 = new Row();
                r3.Append(Text("Designation:"), Text(data.Designation ?? "-"), Text("Department:"), Text(data.Department ?? "-"));
                sheetData.Append(r3);

                // Summary
                var r4 = new Row();
                r4.Append(
                    Text("Present Days:"), Text(data.PresentDays.ToString("0.#")),
                    Text("Absent Days:"), Text(data.AbsentDays.ToString()),
                    Text("Half Days:"), Text(data.HalfDays.ToString("0.#")),
                    Text("Leave Days:"), Text(data.LeaveDays.ToString("0.#")),
                    Text("Late Count:"), Text(data.LateCount.ToString()),
                    Text("Total Worked:"), Text($"{(data.TotalWorkedMinutes / 60.0):0.0} hrs"),
                    Text("Total OT:"), Text($"{(data.TotalOvertimeMinutes / 60.0):0.0} hrs")
                );
                sheetData.Append(r4);

                // Spacing row
                sheetData.Append(new Row());

                // Table Header
                var th = new Row();
                th.Append(
                    Text("Date"),
                    Text("Day"),
                    Text("Status"),
                    Text("Check-In Time"),
                    Text("Check-Out Time"),
                    Text("Break"),
                    Text("Worked Hours"),
                    Text("Overtime"),
                    Text("Late (mins)"),
                    Text("Check-In Location"),
                    Text("Remarks / Notes")
                );
                sheetData.Append(th);

                foreach (var r in data.Rows)
                {
                    var row = new Row();
                    var inStr = r.CheckInAt?.ToLocalTime().ToString("hh:mm tt") ?? "-";
                    var outStr = r.CheckOutAt?.ToLocalTime().ToString("hh:mm tt") ?? "-";
                    var breakStr = r.BreakMinutes > 0 ? $"{r.BreakMinutes / 60}h {r.BreakMinutes % 60:00}m" : "-";
                    var workedStr = r.WorkedMinutes > 0 ? $"{r.WorkedMinutes / 60}h {r.WorkedMinutes % 60:00}m" : "-";
                    var otStr = r.OvertimeMinutes > 0 ? $"{r.OvertimeMinutes / 60}h {r.OvertimeMinutes % 60:00}m" : "-";
                    var lateStr = r.LateMinutes > 0 ? $"{r.LateMinutes} mins" : "-";
                    var loc = r.CheckInLocation ?? "-";
                    var remarks = r.IsFieldCheckIn ? "Field Visit" : (r.Regularized ? "Regularized" : (r.AutoClosed ? "Auto-Closed" : ""));

                    row.Append(
                        Text(r.Date.ToString("yyyy-MM-dd")),
                        Text(r.Date.DayOfWeek.ToString()),
                        Text(r.Status.ToString()),
                        Text(inStr),
                        Text(outStr),
                        Text(breakStr),
                        Text(workedStr),
                        Text(otStr),
                        Text(lateStr),
                        Text(loc),
                        Text(remarks)
                    );
                    sheetData.Append(row);
                }

                wbPart.Workbook.Save();
            }
            return ms.ToArray();
        }

        private static Cell Text(string? value) =>
            new(new CellValue(value ?? string.Empty)) { DataType = CellValues.String };
    }
}

