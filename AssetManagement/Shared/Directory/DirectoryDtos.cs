using System.Collections.Generic;
using System.Linq;

namespace AssetManagement.Dto.Directory
{
    /// <summary>A user read from Microsoft Entra (Azure AD) via Graph.</summary>
    public class DirectoryUserDto
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string? Mail { get; set; }
        public string? UserPrincipalName { get; set; }
        public string? JobTitle { get; set; }
        public string? Department { get; set; }
        public bool AccountEnabled { get; set; }

        /// <summary>The address the app would use for this person — Mail if set, else UPN.</summary>
        public string? Email => string.IsNullOrWhiteSpace(Mail) ? UserPrincipalName : Mail;

        /// <summary>True when an app account already exists for this email, so importing is a no-op.</summary>
        public bool AlreadyInApp { get; set; }
    }

    /// <summary>The result of listing directory users, including why it might be empty.</summary>
    public class DirectoryListResult
    {
        /// <summary>False when Graph isn't configured — the UI shows a "configure it" message rather than "no users".</summary>
        public bool Configured { get; set; }

        /// <summary>Set when the call failed (not configured, permission not consented, transient) so the UI can explain.</summary>
        public string? Error { get; set; }

        public List<DirectoryUserDto> Users { get; set; } = new();
    }

    public class ImportUsersRequest
    {
        /// <summary>The emails (from the directory list) to create app accounts for.</summary>
        public List<string> Emails { get; set; } = new();

        /// <summary>The role every imported user is placed in.</summary>
        public string Role { get; set; } = "User";
    }

    public class ImportUserOutcome
    {
        public string Email { get; set; } = string.Empty;

        /// <summary>"created", "exists", or "failed".</summary>
        public string Result { get; set; } = string.Empty;

        public string? Detail { get; set; }
    }

    public class ImportUsersResult
    {
        public List<ImportUserOutcome> Outcomes { get; set; } = new();
        public int Created => Outcomes.Count(o => o.Result == "created");
        public int Skipped => Outcomes.Count(o => o.Result == "exists");
        public int Failed => Outcomes.Count(o => o.Result == "failed");
    }
}
