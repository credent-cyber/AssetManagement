using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;

namespace AssetManagement.Server.Service.Integration
{
    /// <summary>
    /// Reads and updates leave requests stored in a SharePoint list, using the
    /// app-only Graph client + column mapping resolved by <see cref="GraphConfigService"/>.
    /// All SharePoint specifics (list id, column internal names, status values) are
    /// configuration — this service contains no hard-coded schema.
    /// </summary>
    public class LeaveManagementService
    {
        private readonly GraphConfigService _graph;
        private readonly AppDbContext _db;
        private readonly ILogger<LeaveManagementService> _logger;

        public LeaveManagementService(GraphConfigService graph, AppDbContext db, ILogger<LeaveManagementService> logger)
        {
            _graph = graph;
            _db = db;
            _logger = logger;
        }

        public bool IsConfigured => _graph.LeaveConfigured;

        private GraphServiceClient Client() => _graph.CreateClient();

        private static string EscapeOData(string value) => (value ?? string.Empty).Replace("'", "''");

        // --------------------------- Reads ---------------------------

        /// <summary>All leave requests for a given applicant email.</summary>
        public async Task<List<LeaveRequestDto>> GetByEmployeeEmailAsync(string email)
        {
            return await QueryAsync($"fields/{_graph.FieldEmployeeEmail} eq '{EscapeOData(email)}'");
        }

        /// <summary>Leave requests where the given user is the approver (their team).</summary>
        public async Task<List<LeaveRequestDto>> GetByApproverAsync(string approverEmail, bool pendingOnly)
        {
            var items = await QueryAsync($"fields/{_graph.FieldApproverEmail} eq '{EscapeOData(approverEmail)}'");
            if (pendingOnly)
            {
                items = items
                    .Where(i => string.Equals(i.Status, _graph.StatusPending, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            return items;
        }

        /// <summary>Fetches a single request by list item id.</summary>
        public async Task<LeaveRequestDto?> GetByIdAsync(string itemId)
        {
            try
            {
                var item = await Client()
                    .Sites["root"].SiteWithPath(_graph.SitePath).Lists[_graph.LeaveListId].Items[itemId]
                    .Request()
                    .Expand("fields")
                    .GetAsync();
                return Map(item);
            }
            catch (ServiceException ex)
            {
                _logger.LogWarning(ex, "Leave item {ItemId} not found.", itemId);
                return null;
            }
        }

        private async Task<List<LeaveRequestDto>> QueryAsync(string filter)
        {
            var result = new List<LeaveRequestDto>();
            var page = await Client()
                .Sites["root"].SiteWithPath(_graph.SitePath).Lists[_graph.LeaveListId].Items
                .Request()
                .Header("Prefer", "HonorNonIndexedQueriesWarningMayFailRandomly")
                .Expand("fields")
                .Filter(filter)
                .GetAsync();

            while (page != null)
            {
                foreach (var item in page)
                {
                    var dto = Map(item);
                    if (dto != null) result.Add(dto);
                }
                if (page.NextPageRequest == null) break;
                page = await page.NextPageRequest.GetAsync();
            }

            return result
                .OrderByDescending(r => r.AppliedOn ?? r.FromDate ?? DateTime.MinValue)
                .ToList();
        }

        // --------------------------- Writes ---------------------------

        /// <summary>Creates a new leave request (Status = Pending).</summary>
        public async Task<LeaveActionResult> ApplyAsync(string applicantEmail, string applicantName, ApplyLeaveRequest req)
        {
            if (!IsConfigured)
                return new LeaveActionResult { Success = false, Message = "Leave management is not configured." };

            var approver = string.IsNullOrWhiteSpace(req.ApproverEmail)
                ? await ResolveManagerEmailAsync(applicantEmail)
                : req.ApproverEmail.Trim();

            var fields = new Dictionary<string, object>
            {
                [_graph.FieldEmployeeEmail] = applicantEmail,
                [_graph.FieldEmployeeName] = applicantName ?? string.Empty,
                [_graph.FieldLeaveType] = req.LeaveType ?? string.Empty,
                [_graph.FieldFromDate] = req.FromDate.ToString("o", CultureInfo.InvariantCulture),
                [_graph.FieldToDate] = req.ToDate.ToString("o", CultureInfo.InvariantCulture),
                [_graph.FieldReason] = req.Reason ?? string.Empty,
                [_graph.FieldStatus] = _graph.StatusPending,
                [_graph.FieldApproverEmail] = approver ?? string.Empty
            };
            if (req.Days.HasValue)
                fields[_graph.FieldDays] = req.Days.Value;

            try
            {
                var created = await Client()
                    .Sites["root"].SiteWithPath(_graph.SitePath).Lists[_graph.LeaveListId].Items
                    .Request()
                    .AddAsync(new ListItem { Fields = new FieldValueSet { AdditionalData = fields } });

                return new LeaveActionResult { Success = true, Message = "Leave request submitted.", Request = Map(created) };
            }
            catch (ServiceException ex)
            {
                _logger.LogError(ex, "Failed to create leave request for {Email}.", applicantEmail);
                return new LeaveActionResult { Success = false, Message = "Could not submit the leave request." };
            }
        }

        /// <summary>Approves or rejects a request, after verifying the acting user is the approver.</summary>
        public async Task<LeaveActionResult> DecideAsync(string itemId, string actingUserEmail, bool approve, string? comment)
        {
            if (!IsConfigured)
                return new LeaveActionResult { Success = false, Message = "Leave management is not configured." };

            var existing = await GetByIdAsync(itemId);
            if (existing == null)
                return new LeaveActionResult { Success = false, Message = "Leave request not found." };

            // Authorization: only the assigned approver may decide.
            if (!string.Equals(existing.ApproverEmail, actingUserEmail, StringComparison.OrdinalIgnoreCase))
                return new LeaveActionResult { Success = false, Message = "You are not the approver for this request." };

            var newStatus = approve ? _graph.StatusApproved : _graph.StatusRejected;
            var fields = new Dictionary<string, object>
            {
                [_graph.FieldStatus] = newStatus,
                [_graph.FieldApproverComment] = comment ?? string.Empty
            };

            try
            {
                await Client()
                    .Sites["root"].SiteWithPath(_graph.SitePath).Lists[_graph.LeaveListId].Items[itemId]
                    .Request()
                    .UpdateAsync(new ListItem { Fields = new FieldValueSet { AdditionalData = fields } });

                existing.Status = newStatus;
                existing.ApproverComment = comment ?? string.Empty;
                return new LeaveActionResult { Success = true, Message = approve ? "Leave approved." : "Leave rejected.", Request = existing };
            }
            catch (ServiceException ex)
            {
                _logger.LogError(ex, "Failed to update leave item {ItemId}.", itemId);
                return new LeaveActionResult { Success = false, Message = "Could not update the leave request." };
            }
        }

        // --------------------------- Helpers ---------------------------

        private async Task<string> ResolveManagerEmailAsync(string applicantEmail)
        {
            var normalized = applicantEmail.Trim().ToLower();
            var reportingTo = await _db.Employee.AsNoTracking()
                .Where(e => e.EmailId != null && e.EmailId.ToLower() == normalized)
                .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                .ThenByDescending(e => e.DateOfJoin)
                .ThenByDescending(e => e.Id)
                .Select(e => e.ReportingTo)
                .FirstOrDefaultAsync();
            return reportingTo ?? string.Empty;
        }

        private LeaveRequestDto? Map(ListItem item)
        {
            if (item == null) return null;
            var f = item.Fields?.AdditionalData ?? new Dictionary<string, object>();

            string S(string key) => key != null && f.TryGetValue(key, out var v) && v != null ? v.ToString() ?? string.Empty : string.Empty;

            DateTime? D(string key)
            {
                var s = S(key);
                if (string.IsNullOrWhiteSpace(s)) return null;
                return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt) ? dt : (DateTime?)null;
            }

            double? N(string key)
            {
                var s = S(key);
                if (string.IsNullOrWhiteSpace(s)) return null;
                return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : (double?)null;
            }

            var appliedOn = D(_graph.FieldAppliedOn) ?? item.CreatedDateTime?.UtcDateTime;

            return new LeaveRequestDto
            {
                Id = item.Id ?? string.Empty,
                EmployeeEmail = S(_graph.FieldEmployeeEmail),
                EmployeeName = S(_graph.FieldEmployeeName),
                LeaveType = S(_graph.FieldLeaveType),
                FromDate = D(_graph.FieldFromDate),
                ToDate = D(_graph.FieldToDate),
                Days = N(_graph.FieldDays),
                Reason = S(_graph.FieldReason),
                Status = S(_graph.FieldStatus),
                ApproverEmail = S(_graph.FieldApproverEmail),
                ApproverComment = S(_graph.FieldApproverComment),
                AppliedOn = appliedOn
            };
        }

        /// <summary>
        /// Reads the leave list's columns from SharePoint so the admin can map fields
        /// without guessing internal names.
        /// </summary>
        public async Task<List<SharePointColumnDto>> GetColumnsAsync()
        {
            var result = new List<SharePointColumnDto>();
            if (!_graph.GraphConfigured || string.IsNullOrWhiteSpace(_graph.LeaveListId))
                return result;

            try
            {
                var page = await Client()
                    .Sites["root"].SiteWithPath(_graph.SitePath).Lists[_graph.LeaveListId].Columns
                    .Request().GetAsync();

                while (page != null)
                {
                    foreach (var col in page)
                    {
                        // Skip hidden / read-only system plumbing columns that aren't useful to map.
                        if (col.Hidden == true) continue;
                        var name = col.Name ?? string.Empty;
                        if (name.StartsWith("_") || name == "ContentType" || name == "Attachments" || name == "Edit"
                            || name == "LinkTitle" || name == "LinkTitleNoMenu" || name == "DocIcon" || name == "ItemChildCount"
                            || name == "FolderChildCount" || name == "AppAuthor" || name == "AppEditor")
                            continue;

                        result.Add(new SharePointColumnDto
                        {
                            DisplayName = col.DisplayName ?? name,
                            InternalName = name,
                            Type = ColumnType(col)
                        });
                    }
                    if (page.NextPageRequest == null) break;
                    page = await page.NextPageRequest.GetAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read leave-list columns.");
            }

            return result.OrderBy(c => c.DisplayName).ToList();
        }

        private static string ColumnType(ColumnDefinition c)
        {
            if (c.Text != null) return "text";
            if (c.DateTime != null) return "dateTime";
            if (c.Choice != null) return "choice";
            if (c.PersonOrGroup != null) return "person";
            if (c.Number != null) return "number";
            if (c.Boolean != null) return "boolean";
            if (c.Lookup != null) return "lookup";
            return "other";
        }

        // --------------------------- Test connection ---------------------------

        /// <summary>Probes Graph + the leave list for the Integrations "test" button.</summary>
        public async Task<IntegrationTestResult> TestAsync()
        {
            if (!_graph.GraphConfigured)
                return new IntegrationTestResult { Success = false, Message = "Graph credentials are not set." };

            try
            {
                var site = await Client().Sites["root"].SiteWithPath(_graph.SitePath).Request().GetAsync();

                if (string.IsNullOrWhiteSpace(_graph.LeaveListId))
                    return new IntegrationTestResult { Success = true, Message = "Graph connected. Site reachable.", Detail = $"Site: {site.DisplayName}. Leave list id not set yet." };

                var probe = await Client()
                    .Sites["root"].SiteWithPath(_graph.SitePath).Lists[_graph.LeaveListId].Items
                    .Request().Top(1).Expand("fields").GetAsync();

                return new IntegrationTestResult
                {
                    Success = true,
                    Message = "Graph connected and leave list reachable.",
                    Detail = $"Site: {site.DisplayName}. Leave list returned {(probe.Count > 0 ? "items" : "no rows")}."
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Integration test failed.");
                return new IntegrationTestResult { Success = false, Message = "Connection failed: " + ex.Message };
            }
        }
    }
}
