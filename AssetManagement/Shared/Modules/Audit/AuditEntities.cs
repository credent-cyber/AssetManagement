using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Modules.Audit
{
    public enum AuditAction
    {
        Created = 1,
        Updated = 2,
        Deleted = 3,
        SignedIn = 10,
        SignInFailed = 11,
        SignedOut = 12,
    }

    /// <summary>
    /// One thing a person did: a record they added, changed or removed, or a sign-in.
    ///
    /// Written by the server only — AuditTrail collects the entries while a request runs and saves
    /// them when it finishes. Nothing edits or deletes them afterwards; admin.audit reads them.
    /// </summary>
    public class AuditEntry
    {
        public long Id { get; set; }

        /// <summary>Indian Standard Time, like every other timestamp here.</summary>
        public DateTime OccurredAt { get; set; }

        public AuditAction Action { get; set; }

        /// <summary>What kind of record, in words: "Employee", "Leave request", "Sign-in".</summary>
        [Required, MaxLength(64)]
        public string Area { get; set; } = string.Empty;

        /// <summary>The record's key, as text; composite keys are joined with "/".</summary>
        [MaxLength(64)]
        public string? RecordId { get; set; }

        /// <summary>A readable name for the record at the time: "Ravi Kumar (CIS0012)".</summary>
        [MaxLength(300)]
        public string? RecordLabel { get; set; }

        /// <summary>
        /// For an update, the fields that changed as JSON — a list of <see cref="AuditChange"/>.
        /// Sensitive fields carry "(hidden)" instead of their values.
        /// </summary>
        public string? Changes { get; set; }

        /// <summary>The account's id, or null when nobody was signed in.</summary>
        [MaxLength(64)]
        public string? ActorId { get; set; }

        /// <summary>The person's name when their account belongs to an employee, else the login.</summary>
        [Required, MaxLength(200)]
        public string ActorName { get; set; } = string.Empty;

        /// <summary>The login (user name or email) — for a failed sign-in, the one that was tried.</summary>
        [MaxLength(256)]
        public string? ActorLogin { get; set; }

        /// <summary>"Web", "Mobile app", "API" or "Public link".</summary>
        [Required, MaxLength(32)]
        public string Channel { get; set; } = string.Empty;

        [MaxLength(64)]
        public string? IpAddress { get; set; }

        /// <summary>Anything else worth keeping, such as why a sign-in was refused.</summary>
        [MaxLength(500)]
        public string? Detail { get; set; }
    }

    /// <summary>One changed field, as the values read before and after.</summary>
    public sealed record AuditChange(string Field, string? From, string? To);

    /// <summary>An entry as the audit page shows it, with its changes already unpacked.</summary>
    public class AuditEntryView
    {
        public long Id { get; set; }
        public DateTime OccurredAt { get; set; }
        public AuditAction Action { get; set; }
        public string Area { get; set; } = string.Empty;
        public string? RecordId { get; set; }
        public string? RecordLabel { get; set; }
        public List<AuditChange> Changes { get; set; } = new();
        public string ActorName { get; set; } = string.Empty;
        public string? ActorLogin { get; set; }
        public string Channel { get; set; } = string.Empty;
        public string? IpAddress { get; set; }
        public string? Detail { get; set; }
    }

    /// <summary>The headline figures on the audit page.</summary>
    public class AuditSummary
    {
        public int ChangesToday { get; set; }
        public int SignInsToday { get; set; }
        public int FailedSignIns24h { get; set; }
        public int ActivePeopleToday { get; set; }
    }

    public class AuditPage
    {
        public List<AuditEntryView> Items { get; set; } = new();
        public int Total { get; set; }
    }
}
