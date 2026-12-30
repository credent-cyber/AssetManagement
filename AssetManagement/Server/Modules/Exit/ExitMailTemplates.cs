using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Exit;

namespace AssetManagement.Server.Modules.Exit
{
    /// <summary>
    /// Professional, responsive, inline-styled HTML email templates for the
    /// Employee Exit & Clearance lifecycle (Outlook, Gmail, Apple Mail, Web compatible).
    /// </summary>
    public static class ExitMailTemplates
    {
        public const string Brand = "CredentHR";
        public const string CompanyName = "Credent Infotech Solutions";

        // ====================================================================
        // 1. Resignation Submitted (To Manager & HR)
        // ====================================================================
        public static string ResignationSubmittedToManager(
            Employee employee,
            ExitCase exitCase,
            Employee? manager,
            string portalBaseUrl)
        {
            var requestedLwdStr = exitCase.RequestedLwd?.ToString("dd MMMM yyyy") ?? "Not specified";
            var noticeDays = exitCase.NoticeDays;
            var ctaUrl = CombineUrl(portalBaseUrl, "/exit/team");

            var detailsHtml = $@"
                <table style=""width:100%; border-collapse:collapse; margin:16px 0; background:#f8fafc; border-radius:8px; border:1px solid #e2e8f0;"">
                    <tr><td style=""padding:10px 14px; color:#64748b; font-size:13px; border-bottom:1px solid #e2e8f0; width:40%;"">Employee Name</td><td style=""padding:10px 14px; font-weight:600; color:#0f172a; font-size:13px; border-bottom:1px solid #e2e8f0;"">{H(employee.EmployeeName)} ({H(employee.EmployeeId)})</td></tr>
                    <tr><td style=""padding:10px 14px; color:#64748b; font-size:13px; border-bottom:1px solid #e2e8f0;"">Department / Designation</td><td style=""padding:10px 14px; color:#0f172a; font-size:13px; border-bottom:1px solid #e2e8f0;"">{H(employee.Department)} &bull; {H(employee.Designation)}</td></tr>
                    <tr><td style=""padding:10px 14px; color:#64748b; font-size:13px; border-bottom:1px solid #e2e8f0;"">Reason Category</td><td style=""padding:10px 14px; font-weight:600; color:#d97706; font-size:13px; border-bottom:1px solid #e2e8f0;"">{H(exitCase.ReasonCategory ?? "Resignation")}</td></tr>
                    <tr><td style=""padding:10px 14px; color:#64748b; font-size:13px; border-bottom:1px solid #e2e8f0;"">Requested Last Working Day</td><td style=""padding:10px 14px; font-weight:700; color:#2563eb; font-size:13px; border-bottom:1px solid #e2e8f0;"">{requestedLwdStr} ({noticeDays} days notice)</td></tr>
                    <tr><td style=""padding:10px 14px; color:#64748b; font-size:13px;"">Submitted Reason</td><td style=""padding:10px 14px; color:#334155; font-size:13px; font-style:italic;"">""{H(exitCase.Reason ?? "None provided")}""</td></tr>
                </table>";

            var contentHtml = $@"
                <p style=""font-size:15px; color:#1e293b; line-height:1.6; margin:0 0 12px;"">
                    Hello <strong>{H(manager?.EmployeeName ?? "Manager")}</strong>,
                </p>
                <p style=""font-size:14px; color:#334155; line-height:1.6; margin:0 0 16px;"">
                    <strong>{H(employee.EmployeeName)}</strong> from your reporting line has submitted a formal resignation request.
                    Please review this submission, confirm or adjust the proposed Last Working Day, and take the required action in the portal.
                </p>
                {detailsHtml}
                <div style=""margin:24px 0 12px; text-align:center;"">
                    <a href=""{ctaUrl}"" style=""display:inline-block; padding:12px 28px; background-color:#2563eb; color:#ffffff; font-size:14px; font-weight:600; text-decoration:none; border-radius:6px; box-shadow:0 2px 4px rgba(37,99,235,0.25);"">
                        Review Resignation in Portal &rarr;
                    </a>
                </div>";

            return BuildEmailShell("Resignation Submitted", "#d97706", "#b45309", "Formal Resignation Notice", contentHtml);
        }

        // ====================================================================
        // 2. Resignation Acknowledgement (To Employee)
        // ====================================================================
        public static string ResignationSubmittedToEmployee(
            Employee employee,
            ExitCase exitCase,
            string portalBaseUrl)
        {
            var requestedLwdStr = exitCase.RequestedLwd?.ToString("dd MMMM yyyy") ?? "Not specified";
            var ctaUrl = CombineUrl(portalBaseUrl, "/exit/my");

            var contentHtml = $@"
                <p style=""font-size:15px; color:#1e293b; line-height:1.6; margin:0 0 12px;"">
                    Dear <strong>{H(employee.EmployeeName)}</strong>,
                </p>
                <p style=""font-size:14px; color:#334155; line-height:1.6; margin:0 0 16px;"">
                    We acknowledge receipt of your resignation request submitted on <strong>{exitCase.SubmittedAt:dd MMMM yyyy}</strong>.
                    Your request has been forwarded to your reporting manager and the HR Operations desk for formal review.
                </p>
                <div style=""background:#f8fafc; padding:14px 18px; border-radius:8px; border:1px solid #e2e8f0; margin:16px 0;"">
                    <p style=""margin:4px 0; font-size:13px; color:#475569;""><strong>Requested Last Working Day:</strong> {requestedLwdStr}</p>
                    <p style=""margin:4px 0; font-size:13px; color:#475569;""><strong>Notice Period:</strong> {exitCase.NoticeDays} calendar days</p>
                    <p style=""margin:4px 0; font-size:13px; color:#475569;""><strong>Current Status:</strong> <span style=""color:#d97706; font-weight:600;"">Under Managerial Review</span></p>
                </div>
                <p style=""font-size:13px; color:#64748b; line-height:1.5; margin:16px 0;"">
                    Once your manager approves the exit and confirms your final release date, clearance tasks from IT, Finance, HR, and KT handover will be activated on your mobile app and web portal.
                </p>
                <div style=""margin:20px 0 10px; text-align:center;"">
                    <a href=""{ctaUrl}"" style=""display:inline-block; padding:10px 24px; background-color:#2563eb; color:#ffffff; font-size:13px; font-weight:600; text-decoration:none; border-radius:6px;"">
                        Track Exit Status &rarr;
                    </a>
                </div>";

            return BuildEmailShell("Resignation Received", "#2563eb", "#1d4ed8", "Exit Lifecycle Acknowledgement", contentHtml);
        }

        // ====================================================================
        // 3. Resignation Approved (To Employee & Clearance Desks)
        // ====================================================================
        public static string ResignationApprovedToEmployee(
            Employee employee,
            ExitCase exitCase,
            Employee decider,
            string portalBaseUrl)
        {
            var lwdStr = exitCase.ApprovedLwd?.ToString("dd MMMM yyyy") ?? exitCase.RequestedLwd?.ToString("dd MMMM yyyy") ?? "N/A";
            var ctaUrl = CombineUrl(portalBaseUrl, "/exit/my");

            var contentHtml = $@"
                <p style=""font-size:15px; color:#1e293b; line-height:1.6; margin:0 0 12px;"">
                    Dear <strong>{H(employee.EmployeeName)}</strong>,
                </p>
                <p style=""font-size:14px; color:#334155; line-height:1.6; margin:0 0 16px;"">
                    Your resignation request has been <strong>accepted</strong> by your reporting manager, <strong>{H(decider.EmployeeName)}</strong>.
                </p>
                <div style=""background:#ecfdf5; border:1px solid #a7f3d0; border-radius:8px; padding:16px; margin:16px 0;"">
                    <p style=""margin:0 0 6px; font-size:14px; font-weight:700; color:#065f46;"">Approved Last Working Day (LWD): {lwdStr}</p>
                    <p style=""margin:0; font-size:13px; color:#047857;"">Departmental clearances have been initiated. Please check your clearance checklist below.</p>
                </div>
                <h4 style=""font-size:14px; color:#0f172a; margin:18px 0 8px;"">Next Steps for Clearance:</h4>
                <ul style=""font-size:13px; color:#334155; line-height:1.6; padding-left:20px; margin:0 0 16px;"">
                    <li><strong>Manager KT:</strong> Complete knowledge transfer, handover documents, and project repository access.</li>
                    <li><strong>IT Clearance:</strong> Return company laptop, charger, access cards, and peripheral hardware.</li>
                    <li><strong>Finance Clearance:</strong> Verify loan clearances, travel claims, and final payroll settlements.</li>
                    <li><strong>HR Clearance:</strong> Complete exit survey and return employee identification card.</li>
                </ul>
                <div style=""margin:20px 0 10px; text-align:center;"">
                    <a href=""{ctaUrl}"" style=""display:inline-block; padding:11px 26px; background-color:#059669; color:#ffffff; font-size:13px; font-weight:600; text-decoration:none; border-radius:6px;"">
                        View Clearance Checklist &rarr;
                    </a>
                </div>";

            return BuildEmailShell("Resignation Accepted", "#059669", "#047857", "Official Exit Confirmation", contentHtml);
        }

        // ====================================================================
        // 4. Department Clearance Assignment (To IT, Finance, HR)
        // ====================================================================
        public static string ClearanceTasksAssignedToDesk(
            ClearanceTeam team,
            Employee employee,
            ExitCase exitCase,
            List<ExitClearanceItem> items,
            string portalBaseUrl)
        {
            var deskName = team switch
            {
                ClearanceTeam.IT => "IT Hardware & Access Desk",
                ClearanceTeam.Finance => "Finance & Accounts Desk",
                ClearanceTeam.HR => "Human Resources Desk",
                _ => "Reporting Manager Desk"
            };

            var lwdStr = exitCase.ApprovedLwd?.ToString("dd MMM yyyy") ?? exitCase.RequestedLwd?.ToString("dd MMM yyyy") ?? "N/A";
            var ctaUrl = CombineUrl(portalBaseUrl, $"/exit/cases/{exitCase.Id}");

            var itemsListBuilder = new StringBuilder();
            foreach (var item in items)
            {
                var mandatoryTag = item.Mandatory ? "<span style=\"color:#dc2626; font-size:11px; font-weight:700;\">[Mandatory]</span>" : "";
                var descInfo = !string.IsNullOrWhiteSpace(item.Description) ? $"<br/><span style=\"font-size:12px; color:#64748b;\">{H(item.Description)}</span>" : "";
                itemsListBuilder.Append($@"
                    <li style=""margin-bottom:8px; font-size:13px; color:#334155;"">
                        <strong>{H(item.Title)}</strong> {mandatoryTag}{descInfo}
                    </li>");
            }

            var contentHtml = $@"
                <p style=""font-size:15px; color:#1e293b; line-height:1.6; margin:0 0 12px;"">
                    Attention <strong>{H(deskName)}</strong>,
                </p>
                <p style=""font-size:14px; color:#334155; line-height:1.6; margin:0 0 16px;"">
                    An employee exit clearance workflow has been initiated for <strong>{H(employee.EmployeeName)}</strong> ({H(employee.EmployeeId)}, {H(employee.Department)}).
                    Last Working Day (LWD): <strong>{lwdStr}</strong>.
                </p>
                <div style=""background:#f8fafc; border:1px solid #e2e8f0; border-radius:8px; padding:16px; margin:16px 0;"">
                    <p style=""margin:0 0 10px; font-weight:700; font-size:13px; color:#0f172a;"">Tasks Assigned to Your Desk:</p>
                    <ul style=""padding-left:20px; margin:0;"">
                        {itemsListBuilder}
                    </ul>
                </div>
                <div style=""margin:20px 0 10px; text-align:center;"">
                    <a href=""{ctaUrl}"" style=""display:inline-block; padding:11px 26px; background-color:#2563eb; color:#ffffff; font-size:13px; font-weight:600; text-decoration:none; border-radius:6px;"">
                        Open Clearance Case &rarr;
                    </a>
                </div>";

            return BuildEmailShell("Clearance Assigned", "#4f46e5", "#3730a3", deskName, contentHtml);
        }

        // ====================================================================
        // 5. Clearance Item Blocked Alert (To Employee, Manager, HR)
        // ====================================================================
        public static string ClearanceItemBlockedAlert(
            ExitClearanceItem item,
            ExitCase exitCase,
            Employee employee,
            Employee decider,
            string portalBaseUrl)
        {
            var ctaUrl = CombineUrl(portalBaseUrl, $"/exit/cases/{exitCase.Id}");

            var recoveryStr = item.RecoveryAmount > 0
                ? $"<p style=\"margin:4px 0; font-size:13px; color:#991b1b;\"><strong>Recovery Dues / Deduction:</strong> &#8377; {item.RecoveryAmount:N2}</p>"
                : "";

            var contentHtml = $@"
                <p style=""font-size:15px; color:#1e293b; line-height:1.6; margin:0 0 12px;"">
                    Notice of <strong>Clearance Blockage</strong> for <strong>{H(employee.EmployeeName)}</strong> ({H(employee.EmployeeId)}).
                </p>
                <div style=""background:#fef2f2; border:1px solid #fecaca; border-radius:8px; padding:16px; margin:16px 0;"">
                    <p style=""margin:0 0 6px; font-size:14px; font-weight:700; color:#991b1b;"">
                        Desk: {item.Team} &bull; Item: {H(item.Title)}
                    </p>
                    <p style=""margin:4px 0; font-size:13px; color:#7f1d1d;"">
                        <strong>Blocked By:</strong> {H(decider.EmployeeName)} on {DateTime.Now:dd MMM yyyy, hh:mm tt}
                    </p>
                    <p style=""margin:4px 0; font-size:13px; color:#7f1d1d;"">
                        <strong>Reason / Remark:</strong> ""{H(item.Remark ?? "No remark provided")}""
                    </p>
                    {recoveryStr}
                </div>
                <p style=""font-size:13px; color:#475569; line-height:1.5; margin:14px 0;"">
                    Please resolve this blockage or settle outstanding dues to ensure final release and FnF processing are not delayed.
                </p>
                <div style=""margin:20px 0 10px; text-align:center;"">
                    <a href=""{ctaUrl}"" style=""display:inline-block; padding:10px 24px; background-color:#dc2626; color:#ffffff; font-size:13px; font-weight:600; text-decoration:none; border-radius:6px;"">
                        Review Blocked Clearance &rarr;
                    </a>
                </div>";

            return BuildEmailShell("Clearance Blocked", "#dc2626", "#991b1b", "Action Required: Clearance Blockage", contentHtml);
        }

        // ====================================================================
        // 6. Exit Complete & Full & Final (FnF) Clearance Certificate
        // ====================================================================
        public static string ExitCompleteAndFnFNotice(
            ExitCase exitCase,
            Employee employee,
            string portalBaseUrl)
        {
            var ctaUrl = CombineUrl(portalBaseUrl, $"/exit/cases/{exitCase.Id}");
            var completedDate = exitCase.CompletedAt?.ToString("dd MMMM yyyy") ?? DateTime.Now.ToString("dd MMMM yyyy");

            var contentHtml = $@"
                <p style=""font-size:15px; color:#1e293b; line-height:1.6; margin:0 0 12px;"">
                    Dear <strong>{H(employee.EmployeeName)}</strong>,
                </p>
                <p style=""font-size:14px; color:#334155; line-height:1.6; margin:0 0 16px;"">
                    Congratulations! All departmental clearance checkpoints (Manager KT, IT Hardware & Assets, Finance & Accounts, and HR Operations) have been <strong>successfully completed</strong>.
                </p>
                <div style=""background:#ecfdf5; border:1px solid #6ee7b7; border-radius:8px; padding:16px; margin:16px 0;"">
                    <p style=""margin:0 0 6px; font-size:14px; font-weight:700; color:#065f46;"">
                        &#10004; No-Dues Clearance Certified
                    </p>
                    <p style=""margin:0; font-size:13px; color:#047857;"">
                        Completed On: {completedDate} &bull; Certified by HR Operations.
                    </p>
                </div>
                <p style=""font-size:13px; color:#475569; line-height:1.5; margin:14px 0;"">
                    Your Full and Final (FnF) statement and Service Certificate / Relieving Letter are being generated. We thank you for your contributions to <strong>{CompanyName}</strong> and wish you all the very best in your future endeavors!
                </p>
                <div style=""margin:20px 0 10px; text-align:center;"">
                    <a href=""{ctaUrl}"" style=""display:inline-block; padding:11px 26px; background-color:#059669; color:#ffffff; font-size:13px; font-weight:600; text-decoration:none; border-radius:6px;"">
                        View Clearance Certificate &rarr;
                    </a>
                </div>";

            return BuildEmailShell("Clearance Completed", "#059669", "#047857", "Full & Final Clearance Certified", contentHtml);
        }

        // ====================================================================
        // Helper: Master Email Shell
        // ====================================================================
        private static string BuildEmailShell(
            string badgeText,
            string headerFromColor,
            string headerToColor,
            string headerTitle,
            string bodyContentHtml)
        {
            return $@"
<!DOCTYPE html>
<html>
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
<title>{H(headerTitle)}</title>
</head>
<body style=""margin:0; padding:20px 0; background-color:#f1f5f9; font-family:-apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif;"">
    <table align=""center"" border=""0"" cellpadding=""0"" cellspacing=""0"" style=""width:100%; max-width:600px; background:#ffffff; border-radius:12px; overflow:hidden; box-shadow:0 4px 6px -1px rgba(0,0,0,0.1), 0 2px 4px -2px rgba(0,0,0,0.1); border:1px solid #e2e8f0;"">
        <!-- Header Banner -->
        <tr>
            <td style=""background:linear-gradient(135deg, {headerFromColor} 0%, {headerToColor} 100%); padding:28px 32px; color:#ffffff;"">
                <table style=""width:100%; border-collapse:collapse;"">
                    <tr>
                        <td>
                            <div style=""display:inline-block; padding:4px 10px; background:rgba(255,255,255,0.22); border-radius:20px; font-size:11px; font-weight:700; text-transform:uppercase; letter-spacing:0.8px; margin-bottom:8px;"">
                                {H(badgeText)}
                            </div>
                            <h1 style=""margin:0; font-size:22px; font-weight:800; color:#ffffff; letter-spacing:-0.4px;"">{H(headerTitle)}</h1>
                        </td>
                        <td style=""text-align:right; vertical-align:top;"">
                            <span style=""font-size:13px; font-weight:700; color:rgba(255,255,255,0.85);"">{Brand}</span>
                        </td>
                    </tr>
                </table>
            </td>
        </tr>

        <!-- Main Body -->
        <tr>
            <td style=""padding:32px; background:#ffffff;"">
                {bodyContentHtml}
            </td>
        </tr>

        <!-- Footer -->
        <tr>
            <td style=""background:#f8fafc; padding:20px 32px; border-top:1px solid #e2e8f0; text-align:center; font-size:12px; color:#94a3b8; line-height:1.5;"">
                <p style=""margin:0 0 4px;""><strong>{CompanyName}</strong> &bull; Human Resources & Operations</p>
                <p style=""margin:0;"">This is an automated system notification from {Brand}. Please do not reply directly to this email.</p>
            </td>
        </tr>
    </table>
</body>
</html>";
        }

        private static string H(string? val) => WebUtility.HtmlEncode(val ?? "");

        private static string CombineUrl(string baseUrl, string path)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) return path;
            return baseUrl.TrimEnd('/') + "/" + path.TrimStart('/');
        }
    }
}
