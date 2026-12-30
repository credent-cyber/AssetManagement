using AssetManagement.Shared.Helpers;
using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Dashboard;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Security;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using A = DocumentFormat.OpenXml.Drawing;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// Excel exports. These are the same data as the on-screen reports, in a file — so they are
    /// gated on the same permission, at the controller, because an export nobody may run on screen
    /// is not one anybody should be able to download.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [RequiresPermission(Permissions.Reports.View)]
    public class ReportController : Controller
    {
        readonly IReportRepository _reportRepository;
        readonly Microsoft.Extensions.Logging.ILogger _logger;
        readonly IConfiguration _configuration;
        private readonly IMailService _mailService;
        private readonly IWebHostEnvironment _env;
        private readonly DataContext.AppDbContext _db;
        private readonly ScopedQuery _scope;

        public ReportController(
            ILogger<ReportController> logger,
            IConfiguration appConfig,
            IReportRepository reportRepository,
            IMailService mailService,
            IWebHostEnvironment env,
            DataContext.AppDbContext db,
            ScopedQuery scope) : base()
        {
            _reportRepository = reportRepository;
            _logger = logger;
            _configuration = appConfig;
            _mailService = mailService;
            _env = env;
            _db = db;
            _scope = scope;
        }

        #region ReportGenerate

        [HttpGet("AllocationlogExcelReport")]
        public async Task<IActionResult> AllocationlogExcelReport([FromQuery] AllocationlogReportGenerate data)
        {
           
            var allocationLogs = await _reportRepository.GetAllAllocationLog();

            var scope = await _scope.ForAsync(User, Permissions.Reports.View);
            if (!scope.IsUnrestricted)
                allocationLogs = allocationLogs.Where(o => scope.Reaches(o.EmployeeId)).ToList();

            if (data.CompanyCode && !(data.CompanyCodeSelected[0] == null))
            {
                var companyCodeString = string.Join(",", data.CompanyCodeSelected);
                var companyCodes = companyCodeString.Split(',');
                allocationLogs = allocationLogs.Where(o => companyCodes.Any(companyCode => companyCode == o.CompanyCode)).ToList();
            }

            if (data.AssetType && !(data.AssetTypeSelected[0] == null))
            {
                var assetTypeString = string.Join(",", data.AssetTypeSelected);
                var assetTypes = assetTypeString.Split(',');
                allocationLogs = allocationLogs.Where(o => assetTypes.Any(assetType => assetType == o.AssetType)).ToList();
            }
            if (data.AllocationType && data.AllocationTypeSelected != null && !data.AllocationTypeSelected.Contains("Select"))
            {
                var allocationTypeString = string.Join(",", data.AllocationTypeSelected);
                var allocationTypes = allocationTypeString.Split(',');
                //allocationLogs = allocationLogs.Where(o => data.AllocationTypeSelected?.Contains(o.AllocationType.ToString()) ?? false).ToList();
                allocationLogs = allocationLogs.Where(o => allocationTypes.Any(allocationType => allocationType == o.AllocationType.ToString())).ToList();
            }
            if (data.IssueDate && data.IssueDateRangeStart != DateTime.MinValue && data.IssueDateRangedEnd != DateTime.MinValue)
            {
                allocationLogs = allocationLogs.Where(o => o.IssueDate >= data.IssueDateRangeStart && o.IssueDate <= data.IssueDateRangedEnd).ToList();
            }
            if (data.IssueTill && data.IssueTillRangeStart != DateTime.MinValue && data.IssueTillRangeEnd != DateTime.MinValue)
            {
                allocationLogs = allocationLogs.Where(o => o.IssueTill >= data.IssueTillRangeStart && o.IssueDate <= data.IssueTillRangeEnd).ToList();
            }
            if (data.ReturnDate && data.ReturnDateRangeStart != DateTime.MinValue && data.ReturnDateRangeEnd != DateTime.MinValue)
            {
                allocationLogs = allocationLogs.Where(o => o.ReturnDate >= data.ReturnDateRangeStart && o.IssueDate <= data.ReturnDateRangeEnd).ToList();
            }

            using (MemoryStream stream = new MemoryStream())
            {
                using (SpreadsheetDocument document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
                {
                    WorkbookPart workbookPart = document.AddWorkbookPart();
                    workbookPart.Workbook = new Workbook();

                    WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
                    worksheetPart.Worksheet = new Worksheet(new SheetData());

                    Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());
                    Sheet sheet = new Sheet() { Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = 1, Name = "Allocation Log" };
                    sheets.Append(sheet);

                    SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>();

                    // Generate header row
                    Row headerRow = new Row();
                    if (data.CompanyCode == true) { headerRow.Append(ConstructCell("CompanyCode")); }
                    if (data.AssetType == true) { headerRow.Append(ConstructCell("Asset Type")); }
                    if (data.Brand == true) { headerRow.Append(ConstructCell("Asset Brand")); }
                    if (data.Model == true) { headerRow.Append(ConstructCell("Asset Model")); }
                    if (data.Description == true) { headerRow.Append(ConstructCell("Asset Description")); }
                    if (data.EmployeeCompanyCode == true) { headerRow.Append(ConstructCell("Employee CompanyCode")); }
                    if (data.EmployeeName == true) { headerRow.Append(ConstructCell("Employee Name")); }
                    if (data.EmployeeEmail == true) { headerRow.Append(ConstructCell("Employee Email")); }
                    if (data.EmployeeMobileNumber == true) { headerRow.Append(ConstructCell("Mobile Number")); }
                    if (data.EmployeeDesignation == true) { headerRow.Append(ConstructCell("Designation")); }
                    if (data.IssueDate == true) { headerRow.Append(ConstructCell("Issue Date")); }
                    if (data.AllocationType == true) { headerRow.Append(ConstructCell("Allocation Type")); }
                    if (data.IssueTill == true) { headerRow.Append(ConstructCell("Issue Till")); }
                    if (data.ReturnDate == true) { headerRow.Append(ConstructCell("Return Date")); }
                    
                    sheetData.AppendChild(headerRow);

                    // Generate data rows
                    foreach (var log in allocationLogs)
                    {
                        Row dataRow = new Row();
                        if (data.CompanyCode == true) { dataRow.Append(ConstructCell(log.CompanyCode?.ToString())); }
                        if (data.AssetType == true) { dataRow.Append(ConstructCell(log.AssetType?.ToString())); }
                        if (data.Brand == true) { dataRow.Append(ConstructCell(log.AssetBrand.ToString())); }
                        if (data.Model == true) { dataRow.Append(ConstructCell(log.AssetModel.ToString())); }
                        if (data.Description == true) { dataRow.Append(ConstructCell(log.AssetDescription.ToString())); }
                        if (data.EmployeeCompanyCode == true) { dataRow.Append(ConstructCell(log.EmployeeCompanyCode.ToString())); }
                        if (data.EmployeeName == true) { dataRow.Append(ConstructCell(log.EmployeeName.ToString())); }
                        if (data.EmployeeEmail == true) { dataRow.Append(ConstructCell(log.EmployeeEmail.ToString())); }
                        if (data.EmployeeMobileNumber == true) { dataRow.Append(ConstructCell(log.EmployeeMobileNumber.ToString())); }
                        if (data.EmployeeDesignation == true) { dataRow.Append(ConstructCell(log.EmployeeDesignation.ToString())); }
                        if (data.IssueDate == true) { dataRow.Append(ConstructCell(log.IssueDate.ToDisplayDate())); }
                        if (data.AllocationType == true) { dataRow.Append(ConstructCell(log.AllocationType.ToString())); }
                        if (data.IssueTill == true) { dataRow.Append(ConstructCell(log.IssueTill?.ToDisplayDate())); }
                        if (data.ReturnDate == true) { dataRow.Append(ConstructCell(log.ReturnDate?.ToDisplayDate())); }

                        sheetData.AppendChild(dataRow);
                    }


                    workbookPart.Workbook.Save();
                    //document.Close();
                }

                return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "allocation_log.xlsx");
            }
        }

        private Cell ConstructCell(string value)
        {
            return new Cell(new CellValue(value ?? string.Empty)) { DataType = CellValues.String };
        }

        private Cell ConstructCell(string value, uint styleIndex)
        {
            return new Cell(new CellValue(value ?? string.Empty)) { DataType = CellValues.String, StyleIndex = styleIndex };
        }

        // Professional Stylesheet:
        // Index 0: Default body cells (thin light gray border)
        // Index 1: Headers (bold white text, navy blue background, thin border)
        // Index 2: Title (bold 16pt navy blue text, no border)
        // Index 3: Zebra alternate rows (regular text, light gray background, thin border)
        private static Stylesheet CreateReportStylesheet()
        {
            return new Stylesheet(
                new Fonts(
                    new Font(                                                                           // 0: default regular black text
                        new FontSize() { Val = 11D },
                        new Color() { Rgb = "333333" }
                    ),
                    new Font(                                                                           // 1: bold white text for headers
                        new Bold(),
                        new FontSize() { Val = 11D },
                        new Color() { Rgb = "FFFFFF" }
                    ),
                    new Font(                                                                           // 2: bold 16pt navy for title
                        new Bold(),
                        new FontSize() { Val = 16D },
                        new Color() { Rgb = "1B365D" }
                    ),
                    new Font(                                                                           // 3: bold black text
                        new Bold(),
                        new FontSize() { Val = 11D },
                        new Color() { Rgb = "111111" }
                    )
                ) { Count = 4U },
                new Fills(
                    new Fill(new PatternFill() { PatternType = PatternValues.None }),                   // 0: none
                    new Fill(new PatternFill() { PatternType = PatternValues.Gray125 }),                // 1: default gray
                    new Fill(new PatternFill(                                                           // 2: solid navy for header
                        new ForegroundColor() { Rgb = "1B365D" }
                    ) { PatternType = PatternValues.Solid }),
                    new Fill(new PatternFill(                                                           // 3: solid light gray/blue zebra striping
                        new ForegroundColor() { Rgb = "F4F6F9" }
                    ) { PatternType = PatternValues.Solid })
                ) { Count = 4U },
                new Borders(
                    new Border(),                                                                       // 0: no border
                    new Border(                                                                         // 1: thin light gray
                        new LeftBorder(new Color() { Rgb = "D9D9D9" }) { Style = BorderStyleValues.Thin },
                        new RightBorder(new Color() { Rgb = "D9D9D9" }) { Style = BorderStyleValues.Thin },
                        new TopBorder(new Color() { Rgb = "D9D9D9" }) { Style = BorderStyleValues.Thin },
                        new BottomBorder(new Color() { Rgb = "D9D9D9" }) { Style = BorderStyleValues.Thin }
                    )
                ) { Count = 2U },
                new CellStyleFormats(new CellFormat()) { Count = 1U },
                new CellFormats(
                    new CellFormat() { BorderId = 1U, ApplyBorder = true },                             // 0: default body cells
                    new CellFormat() { FontId = 1U, FillId = 2U, BorderId = 1U, ApplyFont = true, ApplyFill = true, ApplyBorder = true }, // 1: headers
                    new CellFormat() { FontId = 2U, ApplyFont = true },                                 // 2: title
                    new CellFormat() { FontId = 0U, FillId = 3U, BorderId = 1U, ApplyFont = true, ApplyFill = true, ApplyBorder = true }  // 3: alternate row zebra
                ) { Count = 4U }
            );
        }

        // Floats the company logo over the top-left of the sheet. Best-effort: any failure
        // is swallowed so the report is still produced.
        private void InsertReportLogo(WorksheetPart worksheetPart, string companyLogo = "")
        {
            try
            {
                Microsoft.Extensions.FileProviders.IFileInfo logoFile;

                // The drawing is stretched to whatever extent is set below, and PictureLocks only
                // governs interactive resizing in Excel — it does not preserve the aspect ratio on
                // render. So the box has to match the artwork: company logos are wide banners, the
                // CredentHR mark is a square badge, and using one box for both squashes one of them.
                bool squareLogo = false;

                if (!string.IsNullOrEmpty(companyLogo))
                {
                    logoFile = _env.WebRootFileProvider.GetFileInfo(
                        System.IO.Path.Combine("CompaniesZone", companyLogo));
                }
                else
                {
                    // The same brand mark the portal and the mobile app use. A raster copy rather
                    // than credent-logo-mark.svg because OpenXML embeds PNG and JPEG only —
                    // ImagePartType has no SVG member, so an .svg here would be written as a PNG
                    // part and Excel would refuse to render it.
                    logoFile = _env.WebRootFileProvider.GetFileInfo(
                        System.IO.Path.Combine("_content", "AssetManagement.Client", "assets", "img", "credent-logo-mark.png"));
                    if (!logoFile.Exists)
                        logoFile = _env.WebRootFileProvider.GetFileInfo(System.IO.Path.Combine("assets", "img", "credent-logo-mark.png"));
                    squareLogo = true;
                }

                if (!logoFile.Exists)
                    return;

                var drawingsPart = worksheetPart.AddNewPart<DrawingsPart>();
                var imagePart = drawingsPart.AddImagePart(ImagePartType.Png);
                using (var imgStream = logoFile.CreateReadStream())
                    imagePart.FeedData(imgStream);
                var relId = drawingsPart.GetIdOfPart(imagePart);

                // Same height either way, so the header row is the same depth whichever logo runs.
                const long heightEmu = 400000L;                    // ~0.42 in
                long widthEmu = squareLogo ? heightEmu : 1200000L; // square badge, or ~1.25 in banner

                var anchor = new Xdr.OneCellAnchor(
                    new Xdr.FromMarker(
                        new Xdr.ColumnId("0"), new Xdr.ColumnOffset("0"),
                        new Xdr.RowId("0"), new Xdr.RowOffset("0")),
                    new Xdr.Extent() { Cx = widthEmu, Cy = heightEmu },
                    new Xdr.Picture(
                        new Xdr.NonVisualPictureProperties(
                            new Xdr.NonVisualDrawingProperties() { Id = 1024U, Name = "CompanyLogo" },
                            new Xdr.NonVisualPictureDrawingProperties(new A.PictureLocks() { NoChangeAspect = true })),
                        new Xdr.BlipFill(
                            new A.Blip() { Embed = relId },
                            new A.Stretch(new A.FillRectangle())),
                        new Xdr.ShapeProperties(
                            new A.Transform2D(
                                new A.Offset() { X = 0L, Y = 0L },
                                new A.Extents() { Cx = widthEmu, Cy = heightEmu }),
                            new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })),
                    new Xdr.ClientData());

                drawingsPart.WorksheetDrawing = new Xdr.WorksheetDrawing(anchor);
                worksheetPart.Worksheet.Append(new Drawing() { Id = worksheetPart.GetIdOfPart(drawingsPart) });
            }
            catch (System.Exception ex)
            {
                _logger.LogWarning(ex, "Could not embed company logo in the employee report.");
            }
        }

        [HttpPost("EmployeeExcelReport")]
        public async Task<IActionResult> ExportEmployeeReport(EmployeeFilterModel model)
        {
            var responce = await _reportRepository.GetFilteredEmployeeReport(model);

            var scope = await _scope.ForAsync(User, Permissions.Reports.View);
            if (!scope.IsUnrestricted)
                responce = responce.Where(e => scope.Reaches(e.Id)).ToList();

            // Fetch company-specific logo if a company filter is applied
            string companyLogo = "";
            if (model != null && !string.IsNullOrEmpty(model.Company))
            {
                var cmp = _db.Company.FirstOrDefault(c => c.CompanyCode == model.Company);
                if (cmp != null && !string.IsNullOrEmpty(cmp.CompanyLogo))
                {
                    companyLogo = cmp.CompanyLogo;
                }
            }

            using (MemoryStream stream = new MemoryStream())
            {
                using (SpreadsheetDocument document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
                {
                    WorkbookPart workbookPart = document.AddWorkbookPart();
                    workbookPart.Workbook = new Workbook();

                    var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
                    stylesPart.Stylesheet = CreateReportStylesheet();
                    stylesPart.Stylesheet.Save();

                    // Create worksheet with custom sheet views to force gridlines to be visible
                    Worksheet worksheet = new Worksheet();
                    
                    SheetViews sheetViews = new SheetViews();
                    SheetView sheetView = new SheetView() { ShowGridLines = true, TabSelected = true, WorkbookViewId = 0U };
                    sheetViews.Append(sheetView);
                    worksheet.Append(sheetViews);

                    SheetData sheetData = new SheetData();
                    worksheet.Append(sheetData);

                    WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
                    worksheetPart.Worksheet = worksheet;

                    Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());
                    Sheet sheet = new Sheet() { Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = 1, Name = "EmployeeReport" };
                    sheets.Append(sheet);

                    // Title band (logo floats over row 1; title sits to its right).
                    var titleText = string.IsNullOrWhiteSpace(model?.Company)
                        ? "Employee Report"
                        : $"Employee Report - {model.Company}";
                    Row titleRow = new Row() { Height = 30D, CustomHeight = true };
                    titleRow.Append(ConstructCell(""));
                    titleRow.Append(ConstructCell(""));
                    titleRow.Append(ConstructCell(titleText, 2U));
                    sheetData.AppendChild(titleRow);
                    // Generated date row
                    Row dateRow = new Row();
                    dateRow.Append(ConstructCell(""));
                    dateRow.Append(ConstructCell(""));
                    dateRow.Append(ConstructCell($"Generated: {DateTime.Now.ToDisplayDateTime()}"));
                    sheetData.AppendChild(dateRow);
                    sheetData.AppendChild(new Row()); // spacer under the logo area

                    // Header row (full, standardized names).
                    Row headerRow = new Row();
                    string[] headers =
                    {
                        "CompanyCode", "Emp. ID", "Name", "Father's Name", "Status",
                        "Email ID", "External Email ID", "Mobile Number",
                        "Permanent Address", "Current Address", "Country", "State", "Pin",
                        "Aadhaar Card Number", "PAN Card Number", "UAN Number", "Emergency Contact Number",
                        "Gender", "Marital Status", "Highest Qualification", "Skills", "Category", "Department",
                        "Reporting Manager", "DOB", "Date of Joining", "Date of Leaving",
                        "Years Worked with the Company", "Bank Name", "Account Number", "IFSC Code"
                    };
                    foreach (var h in headers)
                        headerRow.Append(ConstructCell(h, 1U));
                    sheetData.AppendChild(headerRow);

                    // Calculate column widths dynamically
                    int numCols = headers.Length;
                    double[] colWidths = new double[numCols];
                    for (int c = 0; c < numCols; c++)
                    {
                        colWidths[c] = Math.Max(headers[c].Length + 4, 12);
                    }

                    // Generate data rows with alternating zebra backgrounds
                    bool alternate = false;
                    foreach (var log in responce)
                    {
                        uint styleIndex = alternate ? 3U : 0U;
                        alternate = !alternate;

                        Row dataRow = new Row();
                        dataRow.Append(ConstructCell(log.CompanyCode, styleIndex));
                        dataRow.Append(ConstructCell(log.EmployeeId, styleIndex));
                        dataRow.Append(ConstructCell(log.EmployeeName, styleIndex));
                        dataRow.Append(ConstructCell(log.fatherName, styleIndex));
                        dataRow.Append(ConstructCell(log.Status.ToString(), styleIndex));
                        dataRow.Append(ConstructCell(log.EmailId, styleIndex));
                        dataRow.Append(ConstructCell(log.ExternalEmailId, styleIndex));
                        dataRow.Append(ConstructCell(log.MobileNumber, styleIndex));
                        dataRow.Append(ConstructCell(log.PermanentAddress, styleIndex));
                        dataRow.Append(ConstructCell(log.CurrentAddress, styleIndex));
                        dataRow.Append(ConstructCell(log.PCountry, styleIndex));
                        dataRow.Append(ConstructCell(log.PState, styleIndex));
                        dataRow.Append(ConstructCell(log.PPin, styleIndex));
                        dataRow.Append(ConstructCell(log.AadhaarNumber, styleIndex));
                        dataRow.Append(ConstructCell(log.PANNumber, styleIndex));
                        dataRow.Append(ConstructCell(log.UANNo, styleIndex));
                        dataRow.Append(ConstructCell(log.EmergencyContactNumber, styleIndex));
                        dataRow.Append(ConstructCell(log.Gender.ToString(), styleIndex));
                        dataRow.Append(ConstructCell(log.MaritalStatus.ToString(), styleIndex));
                        dataRow.Append(ConstructCell(log.EmployeeEducation, styleIndex));
                        dataRow.Append(ConstructCell(log.Skills, styleIndex));
                        dataRow.Append(ConstructCell(log.EmployeeCategory, styleIndex));
                        dataRow.Append(ConstructCell(log.Department, styleIndex));
                        dataRow.Append(ConstructCell(log.ReportingTo, styleIndex));
                        dataRow.Append(ConstructCell(log.DateOfBirth.ToDisplayDate(), styleIndex));
                        dataRow.Append(ConstructCell(log.DateOfJoin.ToDisplayDate(), styleIndex));
                        dataRow.Append(ConstructCell(log.DateOfLeaving == default ? "" : log.DateOfLeaving.ToDisplayDate(), styleIndex));
                        dataRow.Append(ConstructCell(log.YearsWorked ?? "", styleIndex));
                        dataRow.Append(ConstructCell(log.EmpBankName, styleIndex));
                        dataRow.Append(ConstructCell(log.EmpBankAccNumber, styleIndex));
                        dataRow.Append(ConstructCell(log.EmpBankIfsc, styleIndex));

                        sheetData.AppendChild(dataRow);

                        // Scan widths
                        colWidths[0] = Math.Max(colWidths[0], (log.CompanyCode ?? "").Length + 2);
                        colWidths[1] = Math.Max(colWidths[1], (log.EmployeeId ?? "").Length + 2);
                        colWidths[2] = Math.Max(colWidths[2], (log.EmployeeName ?? "").Length + 2);
                        colWidths[3] = Math.Max(colWidths[3], (log.fatherName ?? "").Length + 2);
                        colWidths[4] = Math.Max(colWidths[4], (log.Status.ToString() ?? "").Length + 2);
                        colWidths[5] = Math.Max(colWidths[5], (log.EmailId ?? "").Length + 2);
                        colWidths[6] = Math.Max(colWidths[6], (log.ExternalEmailId ?? "").Length + 2);
                        colWidths[7] = Math.Max(colWidths[7], (log.MobileNumber ?? "").Length + 2);
                        colWidths[8] = Math.Max(colWidths[8], (log.PermanentAddress ?? "").Length + 2);
                        colWidths[9] = Math.Max(colWidths[9], (log.CurrentAddress ?? "").Length + 2);
                        colWidths[10] = Math.Max(colWidths[10], (log.PCountry ?? "").Length + 2);
                        colWidths[11] = Math.Max(colWidths[11], (log.PState ?? "").Length + 2);
                        colWidths[12] = Math.Max(colWidths[12], (log.PPin ?? "").Length + 2);
                        colWidths[13] = Math.Max(colWidths[13], (log.AadhaarNumber ?? "").Length + 2);
                        colWidths[14] = Math.Max(colWidths[14], (log.PANNumber ?? "").Length + 2);
                        colWidths[15] = Math.Max(colWidths[15], (log.UANNo ?? "").Length + 2);
                        colWidths[16] = Math.Max(colWidths[16], (log.EmergencyContactNumber ?? "").Length + 2);
                        colWidths[17] = Math.Max(colWidths[17], (log.Gender.ToString() ?? "").Length + 2);
                        colWidths[18] = Math.Max(colWidths[18], (log.MaritalStatus.ToString() ?? "").Length + 2);
                        colWidths[19] = Math.Max(colWidths[19], (log.EmployeeEducation ?? "").Length + 2);
                        colWidths[20] = Math.Max(colWidths[20], (log.Skills ?? "").Length + 2);
                        colWidths[21] = Math.Max(colWidths[21], (log.EmployeeCategory ?? "").Length + 2);
                        colWidths[22] = Math.Max(colWidths[22], (log.Department ?? "").Length + 2);
                        colWidths[23] = Math.Max(colWidths[23], (log.ReportingTo ?? "").Length + 2);
                        colWidths[24] = Math.Max(colWidths[24], 15);
                        colWidths[25] = Math.Max(colWidths[25], 15);
                        colWidths[26] = Math.Max(colWidths[26], 15);
                        colWidths[27] = Math.Max(colWidths[27], (log.YearsWorked ?? "").Length + 2);
                        colWidths[28] = Math.Max(colWidths[28], (log.EmpBankName ?? "").Length + 2);
                        colWidths[29] = Math.Max(colWidths[29], (log.EmpBankAccNumber ?? "").Length + 2);
                        colWidths[30] = Math.Max(colWidths[30], (log.EmpBankIfsc ?? "").Length + 2);
                    }

                    Columns columns = new Columns();
                    for (int c = 0; c < numCols; c++)
                    {
                        double finalWidth = Math.Min(colWidths[c], 45.0);
                        columns.Append(new Column() { Min = (uint)(c + 1), Max = (uint)(c + 1), Width = finalWidth, CustomWidth = true });
                    }
                    worksheet.InsertBefore(columns, sheetData);

                    InsertReportLogo(worksheetPart, companyLogo);

                    workbookPart.Workbook.Save();
                }

                return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"EmployeeReport_{DateTime.Now:yyyyMMdd}.xlsx");
            }         
        }

        [HttpPost("AssetExcelReport")]
        public async Task<IActionResult> AssetEmployeeReport(AssetFilterModel model)
        {

            var responce = await _reportRepository.GetFilteredAssetReport(model);

            var scope = await _scope.ForAsync(User, Permissions.Reports.View);
            var reachableAssets = await _scope.AssetIdsAsync(scope);
            if (reachableAssets is not null)
            {
                var reachable = new HashSet<int>(reachableAssets);
                responce = responce.Where(a => reachable.Contains(a.Id)).ToList();
            }

            using (MemoryStream stream = new MemoryStream())
            {
                using (SpreadsheetDocument document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
                {
                    WorkbookPart workbookPart = document.AddWorkbookPart();
                    workbookPart.Workbook = new Workbook();

                    WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
                    worksheetPart.Worksheet = new Worksheet(new SheetData());

                    Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());
                    Sheet sheet = new Sheet() { Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = 1, Name = "AssetReport" };
                    sheets.Append(sheet);

                    SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>();

                    // Generate header row
                    Row headerRow = new Row();
                    headerRow.Append(ConstructCell("CompanyCode"));
                    headerRow.Append(ConstructCell("Asset Type"));
                    headerRow.Append(ConstructCell("Brand"));
                    headerRow.Append(ConstructCell("Model"));
                    headerRow.Append(ConstructCell("Status"));
                    headerRow.Append(ConstructCell("EmployeeName"));
                    headerRow.Append(ConstructCell("Employee Email"));
                    headerRow.Append(ConstructCell("Serial Number"));
                    headerRow.Append(ConstructCell("MAC Address"));
                    headerRow.Append(ConstructCell("Aquire Date"));
                    headerRow.Append(ConstructCell("Vendor Name"));
                    headerRow.Append(ConstructCell("Vendor Contact"));
                    headerRow.Append(ConstructCell("Has Warranty"));
                    headerRow.Append(ConstructCell("Warranty Start"));
                    headerRow.Append(ConstructCell("Warranty End"));
                    headerRow.Append(ConstructCell("Discard Date"));

                    sheetData.AppendChild(headerRow);

                    // Generate data rows
                    foreach (var log in responce)
                    {
                        Row dataRow = new Row();
                        dataRow.Append(ConstructCell(log.CompanyCode));
                        dataRow.Append(ConstructCell(log.AssetType));
                        dataRow.Append(ConstructCell(log.Brand));
                        dataRow.Append(ConstructCell(log.Model));
                        dataRow.Append(ConstructCell(log.Status.ToString()));
                        dataRow.Append(ConstructCell(log.EmployeeName));
                        dataRow.Append(ConstructCell(log.EmployeeEmail));
                        dataRow.Append(ConstructCell(log.SerialNumber));
                        dataRow.Append(ConstructCell(log.MacAddress));
                        dataRow.Append(ConstructCell(log.AcquireDate.ToDisplayDate()));
                        dataRow.Append(ConstructCell(log.VendorName));
                        dataRow.Append(ConstructCell(log.VendorContact));
                        dataRow.Append(ConstructCell(log.HasWarranty ? "Yes" : "No"));
                        dataRow.Append(ConstructCell(log.WarrantyStartDate?.ToDisplayDate()));
                        dataRow.Append(ConstructCell(log.WarrantyEndDate?.ToDisplayDate()));
                        dataRow.Append(ConstructCell(log.DiscardDate?.ToDisplayDate()));


                        sheetData.AppendChild(dataRow);
                    }


                    workbookPart.Workbook.Save();
                    //document.Close();
                }

                return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"EmployeeReport_{DateTime.Now}.xlsx");
            }
        }
        #endregion
    }
}
