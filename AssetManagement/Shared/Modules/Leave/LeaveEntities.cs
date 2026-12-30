using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Dto.Modules.Leave
{
    // Note: LeaveRequest and Holiday implement IConcurrencyStamped. The token is re-stamped by
    // AppDbContext on save and checked on update — see IConcurrencyStamped for why it is not a
    // database rowversion.
    /// <summary>
    /// A kind of leave. Configurable so an administrator can add "Bereavement" without a deploy —
    /// the type list is data, the same way role grants are.
    /// </summary>
    public class LeaveType
    {
        public int Id { get; set; }

        private string _name = string.Empty;
        [Required, MaxLength(80)]
        public string Name
        {
            get => _name;
            set
            {
                _name = value ?? string.Empty;
                if (!_isAbsenceExplicitlySet && (_name.Contains("Work From Home", StringComparison.OrdinalIgnoreCase) || _name.Contains("WFH", StringComparison.OrdinalIgnoreCase)))
                {
                    _isAbsence = false;
                }
            }
        }

        private string _code = string.Empty;
        /// <summary>Short code shown in compact views, e.g. "CL", "SL", "EL".</summary>
        [MaxLength(12)]
        public string Code
        {
            get => _code;
            set
            {
                _code = value ?? string.Empty;
                if (!_isAbsenceExplicitlySet && string.Equals(_code, "WFH", StringComparison.OrdinalIgnoreCase))
                {
                    _isAbsence = false;
                }
            }
        }

        /// <summary>Colour for this type on the calendar. Defaults to the standard leave blue.</summary>
        [MaxLength(9)]
        public string ColorHex { get; set; } = CalendarColors.Leave;

        public bool IsPaid { get; set; } = true;

        /// <summary>Whether a request of this type may be a half day.</summary>
        public bool AllowsHalfDay { get; set; } = true;

        /// <summary>Days granted per year when an employee has no explicit balance override.</summary>
        public decimal DefaultAnnualDays { get; set; }

        /// <summary>How the annual entitlement is earned across the year — all upfront or 1/12 monthly.</summary>
        public AccrualMethod AccrualMethod { get; set; } = AccrualMethod.Upfront;

        /// <summary>Whether unused days of this type roll into next year when the year is closed out.</summary>
        public bool AllowCarryForward { get; set; }

        /// <summary>The most days that may carry into next year. 0 with carry-forward on means uncapped.</summary>
        public decimal MaxCarryForwardDays { get; set; }

        public bool IsActive { get; set; } = true;

        private bool _isAbsence = true;
        private bool _isAbsenceExplicitlySet = false;

        /// <summary>Whether this is an absence from work (e.g. Casual, Sick, Paid, Comp-Off, Unpaid) as opposed to a work type (e.g. WFH).</summary>
        public bool IsAbsence
        {
            get => _isAbsence;
            set
            {
                _isAbsence = value;
                _isAbsenceExplicitlySet = true;
            }
        }

        public int SortOrder { get; set; }
    }

    /// <summary>
    /// A specific non-working date — Diwali, a declared holiday. A weekly recurring off-day
    /// (Sunday) is <see cref="WeeklyOff"/> instead, not 52 Holiday rows.
    /// </summary>
    public class Holiday : IConcurrencyStamped
    {
        public int Id { get; set; }

        public DateOnly Date { get; set; }

        [Required, MaxLength(120)]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// The company this holiday applies to. Null means every company — a national holiday.
        /// A group of companies can keep different holiday lists this way.
        /// </summary>
        [MaxLength(40)]
        public string? CompanyCode { get; set; }

        /// <summary>Guards against two people editing the same holiday at once.</summary>
        public Guid ConcurrencyToken { get; set; }
    }

    /// <summary>
    /// A recurring weekly non-working day. Sunday for most; some companies also close Saturday.
    /// One row per off-day per company (or per group, when CompanyCode is null).
    /// </summary>
    public class WeeklyOff
    {
        public int Id { get; set; }

        public DayOfWeek Day { get; set; }

        /// <summary>Null means the whole group. Lets one company work Saturdays while others don't.</summary>
        [MaxLength(40)]
        public string? CompanyCode { get; set; }
    }

    /// <summary>
    /// An explicit working day that overrides a recurring weekly-off (e.g. Last Saturday of the month,
    /// compensatory working day).
    /// </summary>
    public class WorkingDayOverride : IConcurrencyStamped
    {
        public int Id { get; set; }

        public DateOnly Date { get; set; }

        [Required, MaxLength(120)]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// The company this working day applies to. Null means every company.
        /// </summary>
        [MaxLength(40)]
        public string? CompanyCode { get; set; }

        public Guid ConcurrencyToken { get; set; }
    }

    /// <summary>
    /// A request for time off. The unit of the whole module: a balance is entitlement minus the
    /// days on these rows, and the calendar colours a date from the request covering it.
    /// </summary>
    public class LeaveRequest : IConcurrencyStamped
    {
        public int Id { get; set; }

        /// <summary>Employee.Id of the person taking leave.</summary>
        public int EmployeeId { get; set; }

        public int LeaveTypeId { get; set; }

        public DateOnly StartDate { get; set; }
        public DateOnly EndDate { get; set; }

        /// <summary>Which part of the start date is covered. Full unless it is a half-day request.</summary>
        public DayPart StartPart { get; set; } = DayPart.Full;

        /// <summary>Which part of the end date is covered. Equal to StartPart on a single-day request.</summary>
        public DayPart EndPart { get; set; } = DayPart.Full;

        /// <summary>
        /// Chargeable days, computed at submission from the date span with half-days applied and
        /// holidays and weekly-offs removed. Stored rather than recomputed so a balance does not
        /// silently shift when the holiday list is edited after the fact.
        /// </summary>
        public decimal TotalDays { get; set; }

        [MaxLength(500)]
        public string Reason { get; set; } = string.Empty;

        public LeaveStatus Status { get; set; } = LeaveStatus.Pending;

        public DateTime RequestedAt { get; set; } = IndianStandardTime.Now;

        /// <summary>Employee.Id of whoever approved or rejected it. Null while pending.</summary>
        public int? DecidedByEmployeeId { get; set; }

        [MaxLength(160)]
        public string? DecidedByName { get; set; }

        public DateTime? DecidedAt { get; set; }

        [MaxLength(500)]
        public string? DecisionNote { get; set; }

        /// <summary>Original name of an attached supporting file (e.g. a medical certificate). Null if none.</summary>
        [MaxLength(260)]
        public string? AttachmentFileName { get; set; }

        /// <summary>Server-relative path the attachment was stored at. Null if none.</summary>
        [MaxLength(400)]
        public string? AttachmentPath { get; set; }

        /// <summary>
        /// Concurrency guard. Two managers opening the same pending request must not both decide
        /// it — the second save fails rather than silently overwriting the first.
        /// </summary>
        public Guid ConcurrencyToken { get; set; }
    }

    /// <summary>
    /// An employee's entitlement for one leave type in one year. Optional: when absent, the type's
    /// <see cref="LeaveType.DefaultAnnualDays"/> applies. Only entitlement is stored — days used
    /// are derived from the requests, so the two can never drift.
    /// </summary>
    public class LeaveBalance
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }

        public int LeaveTypeId { get; set; }

        public int Year { get; set; }

        public decimal EntitledDays { get; set; }

        /// <summary>
        /// Days rolled in from the previous year when it was closed out. Added on top of the year's
        /// entitlement. Stored (not derived) because it is a snapshot of a past year's unused balance.
        /// </summary>
        public decimal CarryForwardDays { get; set; }
    }
}
