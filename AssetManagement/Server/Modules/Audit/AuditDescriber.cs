using System.Globalization;
using System.Text.RegularExpressions;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Dto.Modules.Audit;
using AssetManagement.Dto.Modules.Policies;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.RBAC;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace AssetManagement.Server.Modules.Audit
{
    /// <summary>
    /// Turns a tracked change into words an administrator can read: which area, which record, and
    /// what each field went from and to — with the fields nobody should read in a log hidden.
    /// </summary>
    public static class AuditDescriber
    {
        public const string Hidden = "(hidden)";

        /// <summary>
        /// Rows that are bookkeeping rather than anything a person did: the log itself, delivery
        /// records, sign-in tokens, read receipts. Logging them would bury the real activity.
        /// </summary>
        private static readonly HashSet<Type> Excluded = new()
        {
            typeof(AuditEntry),
            typeof(Notification),
            typeof(ExternalRefreshToken),
            typeof(UserPushToken),
            typeof(AnnouncementRead),
            typeof(IdentityUserToken<Guid>),
        };

        public static bool IsAudited(Type clrType) => !Excluded.Contains(clrType);

        /// <summary>
        /// Columns that change as a side effect of saving and say nothing about what the person
        /// did — concurrency tokens, normalised copies, lockout counters, "last modified" stamps.
        /// </summary>
        private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
        {
            "ConcurrencyToken", "ConcurrencyStamp", "SecurityStamp",
            "NormalizedUserName", "NormalizedEmail", "NormalizedName",
            "AccessFailedCount", "LockoutEnd",
            "UpdatedAt", "UpdatedOn", "ModifiedAt", "ModifiedOn", "LastModified", "LastUpdated",
            "UpdatedBy", "ModifiedBy",
            // Usage stamps written on every request — ApiKeyService stamps ApiClient.LastUsedOn on
            // each mobile call, which filled the log with "Updated · Api client" rows.
            "LastUsedOn", "LastUsedAt", "LastSeenAt", "LastLoginAt", "LastActiveAt",
            // Internal server-generated disk filename for uploaded policy PDFs.
            "StoredFileName",
        };

        public static bool IsIgnored(string property) => Ignored.Contains(property);

        // Identity numbers, bank details, credentials and pay. Matched on the property name so a
        // new column called, say, "SpouseAadhaarNumber" is hidden without anyone remembering to.
        private static readonly string[] SensitiveFragments =
        {
            "password", "token", "secret", "aadh", "adhar", "ifsc", "bankacc", "accnumber",
            "passport", "ctc", "salary", "gross", "plaintextkey",
        };

        private static readonly HashSet<string> SensitiveNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "PANNumber", "PanNumber", "pan_no", "PanCard", "PanFile", "UANNo", "BankPassbookFile",
        };

        private static readonly Regex SecretSettingKey =
            new("secret|password|pwd|token|apikey|api_key|clientkey|connection", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsSensitive(EntityEntry entry, string property)
        {
            var lower = property.ToLowerInvariant();
            if (SensitiveNames.Contains(property) || lower.EndsWith("hash", StringComparison.Ordinal)) return true;
            if (SensitiveFragments.Any(f => lower.Contains(f, StringComparison.Ordinal))) return true;

            var type = entry.Metadata.ClrType;
            // Every amount on a payroll record is someone's pay.
            if (type.Namespace == "AssetManagement.Dto.Modules.Payroll")
            {
                var clr = Nullable.GetUnderlyingType(entry.Property(property).Metadata.ClrType) ?? entry.Property(property).Metadata.ClrType;
                if (clr == typeof(decimal) || clr == typeof(double)) return true;
            }
            // Settings hold mail passwords and integration secrets alongside harmless values.
            if (entry.Entity is AppSetting setting && property == nameof(AppSetting.Value))
                return SecretSettingKey.IsMatch(setting.Key ?? string.Empty);
            return false;
        }

        // --- names -------------------------------------------------------------------------------

        private static readonly Dictionary<Type, string> AreaNames = new()
        {
            [typeof(EmployeeOnboardingDto)] = "Onboarding",
            [typeof(DesignationDTO)] = "Designation",
            [typeof(EmployeeFilesMapping)] = "Employee documents",
            [typeof(UserProfilePicUpld)] = "Profile photo",
            [typeof(ApplicationUser)] = "User account",
            [typeof(ApplicationRole)] = "Role",
            [typeof(RolePermission)] = "Role permission",
            [typeof(IdentityUserRole<Guid>)] = "User role",
            [typeof(IdentityUserLogin<Guid>)] = "Linked sign-in",
            [typeof(IdentityUserClaim<Guid>)] = "User claim",
            [typeof(IdentityRoleClaim<Guid>)] = "Role claim",
            [typeof(AppSetting)] = "Setting",
            [typeof(Zoffice)] = "Zonal office",
            [typeof(CompanyPolicy)] = "Company policy",
        };

        public static string AreaOf(Type type)
        {
            if (AreaNames.TryGetValue(type, out var name)) return name;
            // "LeaveRequest" -> "Leave request"
            var words = Regex.Replace(type.Name, "(?<=[a-z0-9])(?=[A-Z])", " ").Split(' ');
            return string.Join(' ', words.Select((w, i) => i == 0 ? w : w.ToLowerInvariant()));
        }

        /// <summary>"DateOfJoin" -> "Date of join", for the change list.</summary>
        public static string FieldName(string property)
        {
            var spaced = Regex.Replace(property, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ").Replace('_', ' ');
            var words = spaced.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return string.Join(' ', words.Select((w, i) => i == 0 || w.All(char.IsUpper) ? w : w.ToLowerInvariant()));
        }

        /// <summary>
        /// A readable name for the record, plus the people or roles it points at, which are looked
        /// up once for the whole request when the entries are saved.
        /// </summary>
        public sealed record Label(string Text, int? EmployeeRef, Guid? UserRef, Guid? RoleRef);

        private static readonly string[] NameProperties =
        {
            "EmployeeName", "Name", "Title", "Subject", "UserName", "EmailId", "Email", "ExternalEmailId",
            "SerialNumber", "Key", "Code", "CompanyCode", "FileName",
        };

        /// <param name="value">Reads a property's value as the record stood — current for an add or
        /// edit, original for a delete.</param>
        public static Label LabelOf(EntityEntry entry, Func<string, object?> value)
        {
            string S(string p) => entry.Metadata.FindProperty(p) is null ? "" : Convert.ToString(value(p), CultureInfo.InvariantCulture)?.Trim() ?? "";
            string Join(params string[] parts) => string.Join(' ', parts.Where(p => p.Length > 0));

            switch (entry.Entity)
            {
                case Employee:
                    return new(Join(S("EmployeeName"), S("EmployeeId") is { Length: > 0 } code ? $"({code})" : ""), null, null, null);
                case EmployeeOnboardingDto:
                    return new(Join(S("Name"), S("ExternalEmailId") is { Length: > 0 } mail ? $"({mail})" : ""), null, null, null);
                case Asset:
                    return new(Join(S("AssetType"), S("Brand"), S("Model"), S("SerialNumber") is { Length: > 0 } sn ? $"· {sn}" : ""), null, null, null);
                case Allocation:
                    return new(Join(S("AssetType"), S("AssetModel"), S("EmployeeName") is { Length: > 0 } who ? $"→ {who}" : ""), null, null, null);
                case Company:
                    return new(Join(S("Name"), S("CompanyCode") is { Length: > 0 } cc ? $"({cc})" : ""), null, null, null);
                case RolePermission:
                    return new(Join(S("Permission"), S("Scope") is { Length: > 0 } sc ? $"({sc})" : ""), null, null, value("RoleId") as Guid?);
                case IdentityUserRole<Guid>:
                    return new("", null, value("UserId") as Guid?, value("RoleId") as Guid?);
                case IdentityUserLogin<Guid>:
                    return new(S("LoginProvider"), null, value("UserId") as Guid?, null);
            }

            var text = NameProperties.Select(S).FirstOrDefault(v => v.Length > 0) ?? "";
            // Leave requests, attendance days, salaries and the like name the employee by id.
            int? employee = entry.Metadata.FindProperty("EmployeeId") is { } p
                            && (p.ClrType == typeof(int) || p.ClrType == typeof(int?))
                            && value("EmployeeId") is int id && id > 0 ? id : null;
            return new(text, employee, null, null);
        }

        // --- rows that are one field of a bigger record ---------------------------------------------

        /// <summary>
        /// A row that is really one field of something bigger: one grant of a role, one role of a
        /// user. The role editor saves a whole role at once and the Users page swaps a role by
        /// removing one and adding another, so logged row by row a single edit read as a run of
        /// "Deleted" entries. The trail folds every part with the same owner into one "Updated"
        /// entry saying what the field went from and to.
        /// </summary>
        /// <param name="Owner">The role or user the row belongs to; the merged entry's record.</param>
        /// <param name="OwnerIsRole">Whether <paramref name="Owner"/> names a role (else a user).</param>
        /// <param name="From">The value the row held, or null when the row is new.</param>
        /// <param name="To">The value it holds now, or null when it was removed.</param>
        /// <param name="ValuesAreRoles">From and To are role ids, named when the entry is written.</param>
        /// <param name="Absent">How "no value" reads: a permission is "Not granted", roles "None".</param>
        public sealed record Part(string Area, Guid Owner, bool OwnerIsRole, string Field,
            string? From, string? To, bool ValuesAreRoles, string Absent);

        public static Part? PartOf(EntityEntry entry)
        {
            object? Was(string p) => entry.State == EntityState.Added ? null : entry.Property(p).OriginalValue;
            object? Now(string p) => entry.State == EntityState.Deleted ? null : entry.Property(p).CurrentValue;
            object? Either(string p) => Now(p) ?? Was(p);

            switch (entry.Entity)
            {
                case RolePermission when Either(nameof(RolePermission.RoleId)) is Guid role:
                    var name = Convert.ToString(Either(nameof(RolePermission.Permission)), CultureInfo.InvariantCulture) ?? "";
                    var field = Permissions.All.FirstOrDefault(d => d.Name == name)?.Description is { Length: > 0 } d ? d : name;
                    return new(AreaNames[typeof(ApplicationRole)], role, true, field,
                        Format(Was(nameof(RolePermission.Scope))), Format(Now(nameof(RolePermission.Scope))),
                        ValuesAreRoles: false, Absent: "Not granted");

                case IdentityUserRole<Guid> when Either("UserId") is Guid user:
                    return new(AreaNames[typeof(ApplicationUser)], user, false, "Role",
                        Was("RoleId")?.ToString(), Now("RoleId")?.ToString(),
                        ValuesAreRoles: true, Absent: "None");
            }
            return null;
        }

        // --- values ------------------------------------------------------------------------------

        public static string? Format(object? value) => value switch
        {
            null => null,
            string s => s.Length > 200 ? s[..200] + "…" : s,
            DateTime d when d == DateTime.MinValue => null,
            DateTime d => d.TimeOfDay == TimeSpan.Zero
                ? d.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)
                : d.ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture),
            DateTimeOffset d => d.ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("dd MMM yyyy", CultureInfo.InvariantCulture),
            TimeOnly t => t.ToString("HH:mm", CultureInfo.InvariantCulture),
            TimeSpan t => t.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
            bool b => b ? "Yes" : "No",
            byte[] => "(file)",
            decimal m => m.ToString("0.##", CultureInfo.InvariantCulture),
            double f => f.ToString("0.######", CultureInfo.InvariantCulture),
            float f => f.ToString("0.######", CultureInfo.InvariantCulture),
            Enum e => e.ToString(),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };

        public static bool SameValue(object? a, object? b) =>
            a is byte[] x && b is byte[] y ? x.AsSpan().SequenceEqual(y) : Equals(a, b);
    }
}
