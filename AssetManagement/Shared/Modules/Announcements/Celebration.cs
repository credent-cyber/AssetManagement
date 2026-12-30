using System;
using System.ComponentModel.DataAnnotations;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Dto.Modules.Announcements
{
    public enum CelebrationType
    {
        Birthday = 0,
        WorkAnniversary = 1
    }

    /// <summary>
    /// A person's upcoming (or today's) celebration, derived from the employee record — never stored.
    /// Powers the portal's "celebrations / upcoming events" widget and the daily greeting job.
    /// </summary>
    public class CelebrationDto
    {
        /// <summary>The celebrant, so a peer can send them a wish.</summary>
        public int EmployeeId { get; set; }

        /// <summary>The employee has an uploaded profile photo, so the widget shows it instead of an icon.</summary>
        public bool HasPhoto { get; set; }
        public string ProfilePhotoUrl { get; set; } = string.Empty;

        public string EmployeeName { get; set; } = string.Empty;
        public string? Department { get; set; }
        public string? CompanyCode { get; set; }

        /// <summary>
        /// The celebrant's work email. Carried so the app can open a Teams chat with them — a
        /// chat is addressed by email, and without it a wish can only be recorded, not written.
        /// </summary>
        public string? Email { get; set; }

        public CelebrationType Type { get; set; }

        /// <summary>This year's occurrence of the date (birthday / joining anniversary).</summary>
        public DateOnly Date { get; set; }

        /// <summary>0 = today, 1 = tomorrow, …</summary>
        public int DaysAway { get; set; }

        /// <summary>Age being turned (birthday) or completed years of service (anniversary).</summary>
        public int Years { get; set; }

        /// <summary>The signed-in user has already sent this person a wish today (today's events only).</summary>
        public bool WishedByMe { get; set; }

        /// <summary>The system's automated wish has already gone out today (shown to admins as confirmation).</summary>
        public bool AutoWished { get; set; }
    }

    /// <summary>A peer's request to wish today's celebrant.</summary>
    public class WishRequest
    {
        public int EmployeeId { get; set; }
        public CelebrationType Type { get; set; }
    }

    /// <summary>
    /// One "X wished Y" record for a given day — persisted so the button can show a wished state,
    /// a person cannot be wished twice by the same colleague, and the celebrant's bell isn't spammed.
    /// </summary>
    public class CelebrationWish
    {
        public int Id { get; set; }

        public int CelebrantEmployeeId { get; set; }

        [Required, MaxLength(256)]
        public string WisherEmail { get; set; } = string.Empty;

        public CelebrationType Type { get; set; }

        /// <summary>The date of the celebration that was wished (its this-year occurrence).</summary>
        public DateOnly OccurredOn { get; set; }

        public DateTime CreatedAt { get; set; } = IndianStandardTime.Now;
    }
}
