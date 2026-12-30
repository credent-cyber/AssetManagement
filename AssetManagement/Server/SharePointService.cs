using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AssetManagement.Dto;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;

namespace AssetManagement.Server
{
    /// <summary>
    /// Syncs employee + portal-permission data to SharePoint via Microsoft Graph.
    /// All connection settings (Graph credentials, site path, list IDs, invite URL, scopes)
    /// come from configuration — "AzureAD" and "SharePoint" sections of appsettings.json.
    /// </summary>
    public class SharePointService
    {
        private readonly ILogger<SharePointService> _logger;
        private readonly GraphServiceClient _graphClient;

        // ---- SharePoint settings (appsettings.json: "SharePoint" section) ----
        private readonly string _sitePath;               // e.g. "/sites/Intranet-Portal"
        private readonly string _siteUrl;
        private readonly string _employeeMasterListId;   // Employee Master list
        private readonly string _grantPermissionListId;  // Grant Application Permission list
        private readonly string _inviteRedirectUrl;

        // Fallback defaults used ONLY when a config value is missing. The authoritative
        // source is the "SharePoint" section of appsettings.json; these keep the deployed
        // app working if that section hasn't been added to the server's config yet.
        private const string DefaultSitePath = "/sites/Intranet-Portal";
        private const string DefaultSiteUrl = "https://credentinfotec.sharepoint.com/sites/Intranet-Portal";
        private const string DefaultEmployeeMasterListId = "b7e743ea-4610-4c0a-98df-8c998437c0f3";
        private const string DefaultGrantPermissionListId = "dafa5446-7cc0-48e6-8547-f084d45492ba";

        /// <summary>
        /// Whether Graph credentials are present. Callers that can degrade (the reporting-line
        /// sync) check this instead of firing a request that is certain to fail authentication.
        /// </summary>
        public bool IsConfigured { get; }

        public SharePointService(
            IConfiguration configuration,
            AssetManagement.Server.Service.Integration.GraphConfigService graphConfig,
            ILogger<SharePointService> logger = null)
        {
            _logger = logger;
            IsConfigured = graphConfig.GraphConfigured;

            // SharePoint settings — "SharePoint" section (site path now resolved centrally).
            _sitePath = Or(graphConfig.SitePath, DefaultSitePath);
            _siteUrl = Or(configuration["SharePoint:SiteUrl"], DefaultSiteUrl);
            _employeeMasterListId = Or(configuration["SharePoint:EmployeeMasterListId"], DefaultEmployeeMasterListId);
            _grantPermissionListId = Or(configuration["SharePoint:GrantPermissionListId"], DefaultGrantPermissionListId);
            _inviteRedirectUrl = Or(configuration["SharePoint:InviteRedirectUrl"], _siteUrl);

            if (!graphConfig.GraphConfigured)
                _logger?.LogWarning("Microsoft Graph credentials are missing. SharePoint sync will not work until they are set (Integrations settings or AzureAD:* in appsettings).");

            // Graph credentials are resolved centrally (DB-first, appsettings fallback).
            _graphClient = graphConfig.CreateClient();
        }

        private static string Or(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;

        public async Task<SharepointSyncResult> InsertOrUpdateListItemAsync(SharepointListUpdate request)
        {
            var result = new SharepointSyncResult();
            try
            {
                // Guest-user check/invite is BEST-EFFORT. It needs directory permissions
                // (User.Read.All / User.Invite.All); if those aren't granted it must NOT abort
                // the list sync.
                try
                {
                    if (!string.IsNullOrWhiteSpace(request.Email) && !await UserExistsAsync(request.Email))
                    {
                        await CreateGuestUserAsync(request.Email, request.EmployeeName);
                        _logger?.LogInformation("Guest user invited for '{Email}'.", request.Email);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Guest user check/invite failed for '{Email}'; continuing with list sync.", request.Email);
                }

                // ---- Employee Master list -----------------------------------------
                // Match an existing record by Email first, then fall back to EmployeeID and
                // AadharNumber. This way a changed/mismatched email (SharePoint list vs. app DB)
                // still updates the correct master record by Employee ID instead of inserting a
                // duplicate. When matched, the field set below also writes the corrected Email.
                var (masterItem, masterMatchedBy) = await FindExistingItemAsync(_employeeMasterListId,
                    ("Email", request.Email),
                    ("EmployeeID", request.EmployeeID),
                    ("AadharNumber", request.AadharNumber));

                var masterFields = BuildMasterFields(request);

                if (masterItem != null)
                {
                    await _graphClient.Sites["root"].SiteWithPath(_sitePath).Lists[_employeeMasterListId].Items[masterItem.Id]
                        .Request()
                        .UpdateAsync(new ListItem { Fields = new FieldValueSet { AdditionalData = masterFields } });
                    result.MasterUpdated = true;
                    result.MasterMatchedBy = NormalizeMatchKey(masterMatchedBy);
                    _logger?.LogInformation("Employee master updated for EmployeeID '{EmployeeID}' / '{Email}' (matched by {MatchedBy}).", request.EmployeeID, request.Email, masterMatchedBy);
                }
                else
                {
                    await _graphClient.Sites["root"].SiteWithPath(_sitePath).Lists[_employeeMasterListId].Items
                        .Request()
                        .AddAsync(new ListItem { Fields = new FieldValueSet { AdditionalData = masterFields } });
                    result.MasterUpdated = false;
                    result.MasterMatchedBy = "None";
                    _logger?.LogInformation("Employee master inserted for EmployeeID '{EmployeeID}' / '{Email}'.", request.EmployeeID, request.Email);
                }

                // ---- Grant Application Permission list -----------------------------
                // Same fallback chain (UserEmail -> EmployeeID -> AadharNumber) so portal /
                // LM / EMS / CMS flags update the right record even when the email differs.
                var (grantItem, grantMatchedBy) = await FindExistingItemAsync(_grantPermissionListId,
                    ("UserEmail", request.Email),
                    ("EmployeeID", request.EmployeeID),
                    ("AadharNumber", request.AadharNumber));

                await UpsertGrantItemAsync(grantItem, BuildGrantFields(request));
                result.Updated = grantItem != null;
                result.MatchedBy = grantItem != null ? NormalizeMatchKey(grantMatchedBy) : "None";

                result.Success = true;
                result.Message = BuildSyncMessage(result);
                _logger?.LogInformation("SharePoint portal sync done for '{Email}': {Message}", request.Email, result.Message);
                return result;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error inserting or updating SharePoint list item for '{Email}'.", request?.Email);
                return new SharepointSyncResult { Success = false, Message = $"SharePoint sync failed: {ex.Message}" };
            }
        }

        /// <summary>
        /// Writes one employee's reporting line to the Employee Master list, so SharePoint and the
        /// application agree on who reports to whom.
        ///
        /// Deliberately narrow: it patches only the manager columns rather than reusing
        /// <see cref="InsertOrUpdateListItemAsync"/>, which rewrites the whole master record and
        /// would need Aadhaar, DOB and the rest — data a "set my manager" action has no business
        /// touching, and would blank if the caller left it empty.
        ///
        /// Never throws. A reporting line that saved in the application but could not reach
        /// SharePoint is a partial success worth reporting, not a failed request: the application
        /// is the system of record for <c>ManagerId</c> and the sync can be repeated.
        /// </summary>
        /// <param name="reportingTo">Value for the master list's ReportingTo column — the manager's
        /// employee code, matching what the employee screen stores. Empty clears the line.</param>
        public async Task<SharepointSyncResult> UpdateReportingLineAsync(
            string employeeEmail,
            string employeeCode,
            string aadharNumber,
            string reportingTo,
            string managerName,
            string managerEmail)
        {
            if (!IsConfigured)
                return new SharepointSyncResult
                {
                    Success = false,
                    Message = "SharePoint sync skipped: Microsoft Graph credentials are not configured."
                };

            try
            {
                var (item, matchedBy) = await FindExistingItemAsync(_employeeMasterListId,
                    ("Email", employeeEmail),
                    ("EmployeeID", employeeCode),
                    ("AadharNumber", aadharNumber));

                if (item == null)
                    return new SharepointSyncResult
                    {
                        Success = false,
                        Message = "No matching record in the SharePoint Employee Master list, so the reporting line was saved in the application only."
                    };

                // ReportingTo* may not exist on every tenant's list, but ManagerID/Manager/ManagerEmail
                // are written by the existing employee sync so they are known to be there. Graph rejects
                // the whole PATCH if any one column is unknown, hence the two-step: try the full set,
                // fall back to the columns we know exist.
                var full = new Dictionary<string, object>
                {
                    { "ReportingTo", reportingTo ?? string.Empty },
                    { "ReportingToName", managerName ?? string.Empty },
                    { "ReportingToEmail", managerEmail ?? string.Empty },
                    { "ManagerID", reportingTo ?? string.Empty },
                    { "Manager", managerName ?? string.Empty },
                    { "ManagerEmail", managerEmail ?? string.Empty }
                };

                var result = new SharepointSyncResult
                {
                    MasterUpdated = true,
                    MasterMatchedBy = NormalizeMatchKey(matchedBy)
                };

                try
                {
                    await PatchMasterItemAsync(item.Id, full);
                    result.Success = true;
                    result.Message = $"Reporting line synced to SharePoint (matched by {NormalizeMatchKey(matchedBy)}).";
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Employee Master reporting-line write failed for '{Email}'; retrying with the Manager columns only.", employeeEmail);

                    var fallback = new Dictionary<string, object>
                    {
                        { "ManagerID", reportingTo ?? string.Empty },
                        { "Manager", managerName ?? string.Empty },
                        { "ManagerEmail", managerEmail ?? string.Empty }
                    };

                    await PatchMasterItemAsync(item.Id, fallback);
                    result.Success = true;
                    result.Message = "Reporting line synced to SharePoint (Manager columns only — the list has no ReportingTo column).";
                }

                _logger?.LogInformation("SharePoint reporting line updated for '{Email}': {Message}", employeeEmail, result.Message);
                return result;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error syncing reporting line to SharePoint for '{Email}'.", employeeEmail);
                return new SharepointSyncResult
                {
                    Success = false,
                    Message = $"Saved in the application, but the SharePoint sync failed: {ex.Message}"
                };
            }
        }

        private Task PatchMasterItemAsync(string itemId, Dictionary<string, object> fields) =>
            _graphClient.Sites["root"].SiteWithPath(_sitePath).Lists[_employeeMasterListId].Items[itemId]
                .Request()
                .UpdateAsync(new ListItem { Fields = new FieldValueSet { AdditionalData = fields } });

        public async Task<SharepointListUpdate> GetListItemByEmail(string aadharNumber)
        {
            try
            {
                var escaped = (aadharNumber ?? string.Empty).Replace("'", "''");

                var items = await _graphClient.Sites["root"].SiteWithPath(_sitePath).Lists[_employeeMasterListId].Items
                    .Request()
                    .Header("Prefer", "HonorNonIndexedQueriesWarningMayFailRandomly")
                    .Expand("fields")
                    .Filter($"fields/AadharNumber eq '{escaped}'")
                    .GetAsync();

                var grantItems = await _graphClient.Sites["root"].SiteWithPath(_sitePath).Lists[_grantPermissionListId].Items
                    .Request()
                    .Header("Prefer", "HonorNonIndexedQueriesWarningMayFailRandomly")
                    .Expand("fields")
                    .Filter($"fields/AadharNumber eq '{escaped}'")
                    .GetAsync();

                var dto = new SharepointListUpdate();

                if (items.Count >= 1)
                {
                    var item = items[0];
                    item.Fields.AdditionalData.TryGetValue("EMSManagerEmail", out var managerEmail);
                    dto.EMSManagerEmail = managerEmail?.ToString();
                    item.Fields.AdditionalData.TryGetValue("LMManagerEmail", out var lmManagerEmail);
                    dto.LMManagerEmail = lmManagerEmail?.ToString();
                }

                if (grantItems.Count >= 1)
                {
                    var grant = grantItems[0];
                    dto.Portal = bool.TryParse(grant.Fields.AdditionalData["SitePermission"]?.ToString(), out var sp) && sp;
                    dto.LM = bool.TryParse(grant.Fields.AdditionalData["LM"]?.ToString(), out var lm) && lm;
                    dto.EMS = bool.TryParse(grant.Fields.AdditionalData["EMS"]?.ToString(), out var ems) && ems;
                    dto.CMS = bool.TryParse(grant.Fields.AdditionalData["CMS"]?.ToString(), out var cms) && cms;
                }

                return dto;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error retrieving SharePoint item for '{Aadhar}'.", aadharNumber);
                return null;
            }
        }

        // ---- helpers ----------------------------------------------------------

        // Maps a SharePoint column name to a normalized match key for the UI.
        private static string NormalizeMatchKey(string field) => field switch
        {
            "UserEmail" or "Email" => "Email",
            "EmployeeID" => "EmployeeID",
            "AadharNumber" => "AadharNumber",
            _ => "None"
        };

        // Builds a human-friendly confirmation message from the sync outcome.
        private static string BuildSyncMessage(SharepointSyncResult r)
        {
            if (!r.Updated)
                return "Portal access created in SharePoint.";

            var by = r.MatchedBy switch
            {
                "EmployeeID" => "Employee ID",
                "AadharNumber" => "Aadhaar",
                "Email" => "Email",
                _ => r.MatchedBy
            };
            return $"Portal access synced (matched by {by}).";
        }

        private static Dictionary<string, object> BuildMasterFields(SharepointListUpdate request) => new()
        {
            { "Gender", request.Gender },
            { "AadharNumber", request.AadharNumber },
            { "Designation", request.Designation },
            { "DOB", new DateTime(request.DOB.Year == 1 ? 1 : request.DOB.Year, request.DOB.Month, request.DOB.Day) },
            { "Location", request.Location },
            { "Date_x0020_of_x0020_joining", new DateTime(request.DateOfJoining.Year == 1 ? 1 : request.DateOfJoining.Year, request.DateOfJoining.Month, request.DateOfJoining.Day) },
            { "Department", request.Department },
            { "Status", request.Status },
            { "EmployeeName", request.EmployeeName },
            { "EmployeeID", request.EmployeeID },
            { "Email", request.Email },
            { "EMSManagerID", request.EMSManagerID },
            { "EMSManagerName", request.EMSManagerName },
            { "EMSManagerEmail", request.EMSManagerEmail },
            { "LMManagerID", request.LMManagerID },
            { "LMManagerName", request.LMManagerName },
            { "LMManagerEmail", request.LMManagerEmail },
            { "ManagerID", request.EMSManagerID },
            { "Manager", request.EMSManagerName },
            { "ManagerEmail", request.EMSManagerEmail }
        };

        private static Dictionary<string, object> BuildGrantFields(SharepointListUpdate request) => new()
        {
            { "UserEmail", request.Email },
            { "LM", request.LM },
            { "EMS", request.EMS },
            { "CMS", request.CMS },
            { "AadharNumber", request.AadharNumber },
            { "EmployeeID", request.EmployeeID }, // enables EmployeeID-based matching next time
            { "SitePermission", request.Portal },
            { "RunWF", "Yes" }
        };

        // Finds the first existing list item by trying each (field, value) filter in priority
        // order. Empty values are skipped; a filter that errors (e.g. the column doesn't exist
        // on that list) is logged and the next key is tried.
        private async Task<(ListItem Item, string MatchedBy)> FindExistingItemAsync(string targetListId, params (string Field, string Value)[] filters)
        {
            foreach (var (field, value) in filters)
            {
                if (string.IsNullOrWhiteSpace(value))
                    continue;

                try
                {
                    var escaped = value.Replace("'", "''");
                    var page = await _graphClient.Sites["root"].SiteWithPath(_sitePath).Lists[targetListId].Items
                        .Request()
                        .Header("Prefer", "HonorNonIndexedQueriesWarningMayFailRandomly")
                        .Expand("Fields")
                        .Filter($"fields/{field} eq '{escaped}'")
                        .GetAsync();

                    if (page != null && page.Count > 0)
                        return (page[0], field);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "SharePoint lookup on list '{List}' by '{Field}' failed; trying next key.", targetListId, field);
                }
            }

            return (null, "None");
        }

        // Writes the grant-permission item, retrying without EmployeeID if that column
        // doesn't exist on the list (so the feature degrades gracefully).
        private async Task UpsertGrantItemAsync(ListItem existing, Dictionary<string, object> fields)
        {
            try
            {
                await WriteGrantItemAsync(existing, fields);
            }
            catch (Exception ex) when (fields.ContainsKey("EmployeeID"))
            {
                _logger?.LogWarning(ex, "Grant-list write failed; retrying without the EmployeeID column.");
                var fallback = new Dictionary<string, object>(fields);
                fallback.Remove("EmployeeID");
                await WriteGrantItemAsync(existing, fallback);
            }
        }

        private async Task WriteGrantItemAsync(ListItem existing, Dictionary<string, object> fields)
        {
            if (existing != null)
            {
                await _graphClient.Sites["root"].SiteWithPath(_sitePath).Lists[_grantPermissionListId].Items[existing.Id]
                    .Request()
                    .UpdateAsync(new ListItem { Fields = new FieldValueSet { AdditionalData = fields } });
            }
            else
            {
                await _graphClient.Sites["root"].SiteWithPath(_sitePath).Lists[_grantPermissionListId].Items
                    .Request()
                    .AddAsync(new ListItem { Fields = new FieldValueSet { AdditionalData = fields } });
            }
        }

        private async Task<bool> UserExistsAsync(string email)
        {
            try
            {
                var user = await _graphClient.Users[email].Request().GetAsync();
                return user != null;
            }
            catch (ServiceException ex)
            {
                if (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                    return false;
                throw;
            }
        }

        private async Task CreateGuestUserAsync(string email, string displayName)
        {
            var invitation = new Invitation
            {
                InvitedUserEmailAddress = email,
                InviteRedirectUrl = _inviteRedirectUrl,
                InvitedUserDisplayName = displayName,
                SendInvitationMessage = true
            };

            await _graphClient.Invitations.Request().AddAsync(invitation);
        }
    }
}
