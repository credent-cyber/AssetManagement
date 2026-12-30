using System;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Dto.Modules.Announcements
{
    public enum AnnouncementStatus
    {
        Draft = 0,
        Published = 1,
        Archived = 2
    }

    public enum AnnouncementType
    {
        General = 0,
        Poll = 1
    }

    public class Announcement
    {
        public int Id { get; set; }

        public AnnouncementType Type { get; set; } = AnnouncementType.General;

        [Required, MaxLength(200)]
        public string Title { get; set; } = string.Empty;

        [Required]
        public string Body { get; set; } = string.Empty;

        public AnnouncementStatus Status { get; set; } = AnnouncementStatus.Draft;

        /// <summary>
        /// Visible to every signed-in employee. Kept explicit rather than inferring it from an
        /// empty audience list, so "everyone" and "nobody was selected" cannot be confused.
        /// </summary>
        public bool TargetsEveryone { get; set; }

        public bool IsPinned { get; set; }

        /// <summary>
        /// When true, publishing also emails the targeted audience (everyone → all active employees;
        /// specific roles → the users holding them) on top of the in-app feed. This is what turns a
        /// normal post into a "message everyone in one go" broadcast. Delivery is best-effort and
        /// never blocks the publish itself.
        /// </summary>
        public bool SendEmail { get; set; }

        /// <summary>Optional. Once past, the announcement stops appearing for readers.</summary>
        public DateTime? ExpiresAt { get; set; }

        /// <summary>Optional for polls. Once past, voting is closed and results become final.</summary>
        public DateTime? PollClosingDate { get; set; }

        /// <summary>Optional company scoping. When set, only employees of this company are in scope.</summary>
        [MaxLength(50)]
        public string? CompanyCode { get; set; }

        [MaxLength(256)]
        public string CreatedBy { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = IndianStandardTime.Now;

        [MaxLength(256)]
        public string? PublishedBy { get; set; }

        public DateTime? PublishedAt { get; set; }

        public List<AnnouncementAudience> Audiences { get; set; } = new();

        public List<AnnouncementRead> Reads { get; set; } = new();

        public List<AnnouncementAttachment> Attachments { get; set; } = new();

        public List<AnnouncementPollOption> PollOptions { get; set; } = new();

        public List<AnnouncementPollVote> PollVotes { get; set; } = new();
    }

    /// <summary>One targeted role. An announcement with TargetsEveryone = false is visible only to
    /// employees holding at least one of these roles.</summary>
    public class AnnouncementAudience
    {
        public int Id { get; set; }

        public int AnnouncementId { get; set; }

        [Required, MaxLength(256)]
        public string RoleName { get; set; } = string.Empty;
    }

    /// <summary>
    /// One optional file hung off an announcement (a policy PDF, a form, a photo of the notice).
    ///
    /// The bytes live in a private App_Data folder, never in wwwroot, and are only readable through
    /// the authorized download endpoint. <see cref="StoredName"/> is a server-generated
    /// Guid + extension and is the *only* thing that ever touches the filesystem;
    /// <see cref="FileName"/> is the caller's name kept purely so the download can be handed back
    /// under something a human recognises. They are not interchangeable, which is why the stored
    /// name never leaves the server — a name on the wire invites a URL built out of it, and a URL
    /// built out of it invites the static-file serving this module is deliberately avoiding.
    /// </summary>
    public class AnnouncementAttachment
    {
        public int Id { get; set; }

        public int AnnouncementId { get; set; }

        // Two ignore attributes on purpose. MVC here is configured with AddNewtonsoftJson
        // (Program.cs), and Newtonsoft does not recognise System.Text.Json's [JsonIgnore] — so the
        // STJ attribute alone left the on-disk name serialized in every API response, exactly what
        // it was meant to withhold. [IgnoreDataMember] is the one both serializers honour, and it
        // lives in the BCL, so this shared DTO project needs no serializer dependency to say it.
        [Required, MaxLength(80)]
        [JsonIgnore]
        [System.Runtime.Serialization.IgnoreDataMember]
        public string StoredName { get; set; } = string.Empty;

        [Required, MaxLength(255)]
        public string FileName { get; set; } = string.Empty;

        [MaxLength(128)]
        public string ContentType { get; set; } = string.Empty;

        public long SizeBytes { get; set; }

        public DateTime UploadedAt { get; set; } = IndianStandardTime.Now;
    }

    /// <summary>A read receipt. Recorded per reader so "unread" is per-person rather than the
    /// global flag the Notification table uses.</summary>
    public class AnnouncementRead
    {
        public int Id { get; set; }

        public int AnnouncementId { get; set; }

        [Required, MaxLength(256)]
        public string UserEmail { get; set; } = string.Empty;

        public DateTime ReadAt { get; set; } = IndianStandardTime.Now;
    }

    /// <summary>One selectable choice in a poll announcement.</summary>
    public class AnnouncementPollOption
    {
        public int Id { get; set; }

        public int AnnouncementId { get; set; }

        [Required, MaxLength(200)]
        public string Text { get; set; } = string.Empty;

        public int DisplayOrder { get; set; }
    }

    /// <summary>One employee's vote on a poll announcement. Unique per employee and poll.</summary>
    public class AnnouncementPollVote
    {
        public int Id { get; set; }

        public int AnnouncementId { get; set; }

        public int PollOptionId { get; set; }

        [Required, MaxLength(256)]
        public string UserEmail { get; set; } = string.Empty;

        public int? EmployeeId { get; set; }

        public DateTime VotedAt { get; set; } = IndianStandardTime.Now;

        public DateTime? UpdatedAt { get; set; }
    }
}
