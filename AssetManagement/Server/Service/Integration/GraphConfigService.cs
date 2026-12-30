using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using Azure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Graph;
using Microsoft.Identity.Client;

namespace AssetManagement.Server.Service.Integration
{
    /// <summary>
    /// Single source of truth for Microsoft Graph / SharePoint configuration.
    /// Values are resolved DB-first (admin-editable, stored in the AppSettings
    /// key/value table) and fall back to appsettings.json. Every Graph consumer
    /// (mail, SharePoint sync, leave management) builds its client from here, so
    /// credentials can be changed in one place — the Integrations settings UI.
    /// </summary>
    public class GraphConfigService
    {
        private readonly AppDbContext _db;
        private readonly IConfiguration _cfg;
        private Dictionary<string, string>? _dbSettings;

        public GraphConfigService(AppDbContext db, IConfiguration cfg)
        {
            _db = db;
            _cfg = cfg;
        }

        // ----- AppSettings keys (DB) -----
        public static class Keys
        {
            public const string TenantId = "Graph:TenantId";
            public const string ClientId = "Graph:ClientId";
            public const string ClientSecret = "Graph:ClientSecret";
            public const string SitePath = "Graph:SitePath";

            public const string LeaveListId = "Leave:ListId";
            public const string FieldEmployeeEmail = "Leave:Field:EmployeeEmail";
            public const string FieldEmployeeName = "Leave:Field:EmployeeName";
            public const string FieldLeaveType = "Leave:Field:LeaveType";
            public const string FieldFromDate = "Leave:Field:FromDate";
            public const string FieldToDate = "Leave:Field:ToDate";
            public const string FieldDays = "Leave:Field:Days";
            public const string FieldReason = "Leave:Field:Reason";
            public const string FieldStatus = "Leave:Field:Status";
            public const string FieldApproverEmail = "Leave:Field:ApproverEmail";
            public const string FieldApproverComment = "Leave:Field:ApproverComment";
            public const string FieldAppliedOn = "Leave:Field:AppliedOn";
            public const string StatusPending = "Leave:Status:Pending";
            public const string StatusApproved = "Leave:Status:Approved";
            public const string StatusRejected = "Leave:Status:Rejected";

            // Email (Graph send)
            public const string MailFromEmail = "Mail:FromEmail";
            public const string MailEnabled = "Mail:Enabled";

            // Microsoft Teams delivery (celebration wishes, notifications)
            public const string TeamsEnabled = "Teams:Enabled";
            public const string TeamsAppId = "Teams:AppId";
            public const string TeamsAutoInstall = "Teams:AutoInstallApp";
            public const string TeamsWebUrl = "Teams:WebUrl";

            // WhatsApp gateway
            public const string WaEnabled = "WhatsApp:Enabled";
            public const string WaProvider = "WhatsApp:Provider";
            public const string WaApiUrl = "WhatsApp:ApiUrl";
            public const string WaApiKey = "WhatsApp:ApiKey";
            public const string WaSender = "WhatsApp:SenderNumber";
            public const string WaSession = "WhatsApp:Session";
            public const string WaCountryCode = "WhatsApp:CountryCode";

            // Leave notifications
            public const string LeaveNotifyWhatsApp = "Leave:NotifyWhatsApp";
            // Attendance notifications
            public const string AttendanceNotifyWhatsApp = "Attendance:NotifyWhatsApp";
        }

        private Dictionary<string, string> DbSettings
        {
            get
            {
                if (_dbSettings == null)
                {
                    try
                    {
                        _dbSettings = _db.AppSettings.AsNoTracking()
                            .ToDictionary(s => s.Key, s => s.Value, StringComparer.OrdinalIgnoreCase);
                    }
                    catch
                    {
                        _dbSettings = new(StringComparer.OrdinalIgnoreCase);
                    }
                }
                return _dbSettings;
            }
        }

        private string? Db(string key) =>
            DbSettings.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

        /// <summary>DB value, else appsettings key, else default.</summary>
        private string Resolve(string dbKey, string? cfgKey = null, string def = "")
        {
            var db = Db(dbKey);
            if (!string.IsNullOrWhiteSpace(db)) return db!;
            if (cfgKey != null)
            {
                var c = _cfg[cfgKey];
                if (!string.IsNullOrWhiteSpace(c)) return c!;
            }
            return def;
        }

        // ----- Graph credentials -----
        public string TenantId => Resolve(Keys.TenantId, "AzureAD:TenantId");
        public string ClientId => Resolve(Keys.ClientId, "AzureAD:ClientId");
        public string ClientSecret => Resolve(Keys.ClientSecret, "AzureAD:ClientSecret");
        public string SitePath => Resolve(Keys.SitePath, "SharePoint:SitePath", "/sites/Intranet-Portal");

        public bool GraphConfigured =>
            !string.IsNullOrWhiteSpace(TenantId) &&
            !string.IsNullOrWhiteSpace(ClientId) &&
            !string.IsNullOrWhiteSpace(ClientSecret);

        // ----- Leave list mapping (defaults are best-guess; verify in the UI) -----
        public string LeaveListId => Resolve(Keys.LeaveListId, "SharePoint:LeaveListId");
        public string FieldEmployeeEmail => Resolve(Keys.FieldEmployeeEmail, null, "EmployeeEmail");
        public string FieldEmployeeName => Resolve(Keys.FieldEmployeeName, null, "EmployeeName");
        public string FieldLeaveType => Resolve(Keys.FieldLeaveType, null, "LeaveType");
        public string FieldFromDate => Resolve(Keys.FieldFromDate, null, "FromDate");
        public string FieldToDate => Resolve(Keys.FieldToDate, null, "ToDate");
        public string FieldDays => Resolve(Keys.FieldDays, null, "NumberOfDays");
        public string FieldReason => Resolve(Keys.FieldReason, null, "Reason");
        public string FieldStatus => Resolve(Keys.FieldStatus, null, "Status");
        public string FieldApproverEmail => Resolve(Keys.FieldApproverEmail, null, "ApproverEmail");
        public string FieldApproverComment => Resolve(Keys.FieldApproverComment, null, "ApproverComment");
        public string FieldAppliedOn => Resolve(Keys.FieldAppliedOn, null, "Created");
        public string StatusPending => Resolve(Keys.StatusPending, null, "Pending");
        public string StatusApproved => Resolve(Keys.StatusApproved, null, "Approved");
        public string StatusRejected => Resolve(Keys.StatusRejected, null, "Rejected");

        public bool LeaveConfigured => GraphConfigured && !string.IsNullOrWhiteSpace(LeaveListId);

        // ----- Email (Graph send) -----
        public string MailFromEmail => Resolve(Keys.MailFromEmail, "MailSettings:FromEmail");
        public bool MailEnabled => !string.Equals(Resolve(Keys.MailEnabled, null, "true"), "false", StringComparison.OrdinalIgnoreCase);

        // ----- Microsoft Teams delivery -----

        /// <summary>Whether wishes and notifications may be delivered into Teams at all.</summary>
        public bool TeamsEnabled => GraphConfigured &&
            !string.Equals(Resolve(Keys.TeamsEnabled, "Teams:Enabled", "true"), "false", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Catalog id of the Teams app used to reach a person's activity feed.
        ///
        /// Required for the app-only channel and for nothing else: Graph will only post an
        /// activity notification through an app the recipient has installed, so without this there
        /// is no server-initiated route into Teams. A 1:1 chat sent on a signed-in colleague's
        /// behalf does not need it.
        /// </summary>
        public string TeamsAppId => Resolve(Keys.TeamsAppId, "Teams:AppId");

        /// <summary>Whether to install that app for a recipient who does not have it yet.</summary>
        public bool TeamsAutoInstallApp =>
            !string.Equals(Resolve(Keys.TeamsAutoInstall, "Teams:AutoInstallApp", "true"), "false", StringComparison.OrdinalIgnoreCase);

        /// <summary>Where an activity-feed notification takes the recipient when they tap it.</summary>
        public string TeamsWebUrl => Resolve(Keys.TeamsWebUrl, "Teams:WebUrl", "https://teams.microsoft.com");

        /// <summary>Whether the app-only activity-feed channel has everything it needs.</summary>
        public bool TeamsActivityFeedConfigured => TeamsEnabled && !string.IsNullOrWhiteSpace(TeamsAppId);

        // ----- WhatsApp gateway -----
        public bool WhatsAppEnabled => string.Equals(Resolve(Keys.WaEnabled, null, "false"), "true", StringComparison.OrdinalIgnoreCase);
        public string WhatsAppProvider => Resolve(Keys.WaProvider);
        public string WhatsAppApiUrl => Resolve(Keys.WaApiUrl);
        public string WhatsAppApiKey => Resolve(Keys.WaApiKey);
        public string WhatsAppSender => Resolve(Keys.WaSender);
        public string WhatsAppSession => Resolve(Keys.WaSession, null, "default");
        public string WhatsAppCountryCode => Resolve(Keys.WaCountryCode, null, "91");

        // ----- Leave notifications -----
        /// <summary>Whether an employee is messaged on WhatsApp when their leave is decided.</summary>
        public bool LeaveNotifyWhatsApp => string.Equals(Resolve(Keys.LeaveNotifyWhatsApp, null, "false"), "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>Whether an employee is messaged on WhatsApp for attendance corrections / auto-close.</summary>
        public bool AttendanceNotifyWhatsApp => string.Equals(Resolve(Keys.AttendanceNotifyWhatsApp, null, "false"), "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Builds an app-only Graph v4 client from the resolved credentials. Does
        /// not throw when credentials are missing (callers guard with GraphConfigured
        /// / LeaveConfigured); the resulting client simply fails at call time with a
        /// Graph auth error, matching the previous behaviour.
        /// </summary>
        public GraphServiceClient CreateClient()
        {
            var credential = new ClientSecretCredential(
                string.IsNullOrWhiteSpace(TenantId) ? "missing" : TenantId,
                string.IsNullOrWhiteSpace(ClientId) ? "missing" : ClientId,
                string.IsNullOrWhiteSpace(ClientSecret) ? "missing" : ClientSecret,
                new ClientSecretCredentialOptions { AuthorityHost = AzureAuthorityHosts.AzurePublicCloud });

            return new GraphServiceClient(credential, new[] { "https://graph.microsoft.com/.default" });
        }

        /// <summary>
        /// Acquires an OAuth 2.0 access token for Microsoft Graph API calls using application credentials.
        /// </summary>
        public async Task<string?> GetAccessTokenAsync()
        {
            if (!GraphConfigured) return null;

            try
            {
                var confidentialClientApp = ConfidentialClientApplicationBuilder
                    .Create(ClientId)
                    .WithClientSecret(ClientSecret)
                    .WithAuthority(new Uri($"https://login.microsoftonline.com/{TenantId}"))
                    .Build();

                var authResult = await confidentialClientApp
                    .AcquireTokenForClient(new[] { "https://graph.microsoft.com/.default" })
                    .ExecuteAsync();

                return authResult?.AccessToken;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Upserts admin-supplied settings into the AppSettings table and clears the cache.</summary>
        public async Task SaveAsync(IEnumerable<KeyValuePair<string, string>> values)
        {
            var existing = await _db.AppSettings.ToListAsync();
            foreach (var kv in values)
            {
                if (kv.Value == null) continue; // null = leave unchanged
                var row = existing.FirstOrDefault(s => string.Equals(s.Key, kv.Key, StringComparison.OrdinalIgnoreCase));
                if (row == null)
                {
                    _db.AppSettings.Add(new AppSetting { Key = kv.Key, Value = kv.Value, Description = "Integration setting" });
                }
                else
                {
                    row.Value = kv.Value;
                }
            }
            await _db.SaveChangesAsync();
            _dbSettings = null; // invalidate cache
        }
    }
}
