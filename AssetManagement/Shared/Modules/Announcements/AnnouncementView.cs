using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace AssetManagement.Dto.Modules.Announcements
{
    /// <summary>
    /// What a reader sees. Deliberately not the entity: <see cref="IsRead"/> is per-reader, and
    /// the audience list and authoring trail are none of a reader's business.
    /// </summary>
    public class AnnouncementView
    {
        public int Id { get; set; }
        public AnnouncementType Type { get; set; } = AnnouncementType.General;
        public string Title { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public bool IsPinned { get; set; }
        public bool IsRead { get; set; }
        public DateTime? PublishedAt { get; set; }
        public string PublishedBy { get; set; } = string.Empty;
        public DateTime? PollClosingDate { get; set; }
        public PollDetailsView? Poll { get; set; }

        public List<AnnouncementAttachmentView> Attachments { get; set; } = new();
    }

    /// <summary>
    /// Enough to draw a download row, and nothing more. No stored name and no path: the only way
    /// to the bytes is <c>GET api/Announcements/{announcementId}/attachments/{id}</c>, which
    /// re-runs the feed's own visibility rule before it opens anything. Handing out a name that
    /// looked like a URL is how the previous document leak started.
    /// </summary>
    public class AnnouncementAttachmentView
    {
        public int Id { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
    }

    public class PollOptionView
    {
        public int Id { get; set; }
        public string Text { get; set; } = string.Empty;
        public int DisplayOrder { get; set; }
        public int? VoteCount { get; set; }
        public double? Percentage { get; set; }
    }

    public class PollDetailsView
    {
        public int AnnouncementId { get; set; }
        public string Question { get; set; } = string.Empty;
        public DateTime? ClosingDate { get; set; }
        public bool IsClosed { get; set; }
        public bool HasVoted { get; set; }
        public int? SelectedOptionId { get; set; }
        public int? TotalVotes { get; set; }
        public bool CanVote { get; set; }
        public bool CanChangeVote { get; set; }
        public List<PollOptionView> Options { get; set; } = new();
    }

    public class CreatePollRequest
    {
        [Required, MaxLength(200)]
        public string Question { get; set; } = string.Empty;

        [Required]
        public List<string> Options { get; set; } = new();

        public DateTime? ClosingDate { get; set; }

        public bool TargetsEveryone { get; set; } = true;

        public List<string> TargetRoles { get; set; } = new();

        public string? CompanyCode { get; set; }
    }

    public class VotePollRequest
    {
        [Required]
        public int PollOptionId { get; set; }
    }
}
