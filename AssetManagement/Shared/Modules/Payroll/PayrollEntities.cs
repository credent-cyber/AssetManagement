using System;
using System.ComponentModel.DataAnnotations;
using AssetManagement.Shared.Helpers;

namespace AssetManagement.Dto.Modules.Payroll
{
    /// <summary>
    /// One employee's agreed cost to company, from a date.
    ///
    /// Kept as a dated series rather than a single figure on Employee, because a payslip has to be
    /// reproducible: re-running March after someone's April raise must still pay March at March's
    /// rate. The run stores its own snapshot too — this is what a new run reads.
    ///
    /// The individual components are normally derived from the CTC by the configured rules, but each
    /// can be pinned. Real offers do not always follow the formula: in the bifurcation sheet this was
    /// built from, one employee on 88,600 has a Basic of 44,600 where the rule gives 44,300.
    /// </summary>
    public class SalaryStructure : IConcurrencyStamped
    {
        public int Id { get; set; }

        public int EmployeeId { get; set; }

        /// <summary>The first day this structure applies to. Payroll picks the latest one on or before the month it is paying.</summary>
        public DateOnly EffectiveFrom { get; set; }

        /// <summary>Monthly cost to company. Everything else is derived from this unless pinned below.</summary>
        public decimal MonthlyCtc { get; set; }

        // Pinned overrides. Null means "derive it from the configured rules".
        public decimal? BasicOverride { get; set; }
        public decimal? HraOverride { get; set; }
        public decimal? ConveyanceOverride { get; set; }
        public decimal? GratuityOverride { get; set; }
        public decimal? EmployeePfOverride { get; set; }
        public decimal? EmployerPfOverride { get; set; }

        [MaxLength(300)]
        public string? Note { get; set; }

        public DateTime CreatedAt { get; set; } = IndianStandardTime.Now;

        [MaxLength(160)]
        public string? CreatedBy { get; set; }

        public Guid ConcurrencyToken { get; set; }
    }

    /// <summary>
    /// One month's payroll. Draft can be regenerated freely; finalising freezes it so what Accounts
    /// paid and what the system says stay the same thing.
    /// </summary>
    public class PayrollRun : IConcurrencyStamped
    {
        public int Id { get; set; }

        public int Year { get; set; }
        public int Month { get; set; }

        [MaxLength(40)]
        public string? CompanyCode { get; set; }

        public PayrollRunStatus Status { get; set; } = PayrollRunStatus.Draft;

        /// <summary>Working days the month was paid against — the denominator for every line.</summary>
        public int WorkingDays { get; set; }

        public DateTime GeneratedAt { get; set; } = IndianStandardTime.Now;

        [MaxLength(160)]
        public string? GeneratedBy { get; set; }

        public DateTime? FinalisedAt { get; set; }

        [MaxLength(160)]
        public string? FinalisedBy { get; set; }

        [MaxLength(300)]
        public string? Note { get; set; }

        public Guid ConcurrencyToken { get; set; }
    }

    /// <summary>
    /// One employee's pay for one run.
    ///
    /// Every figure is stored rather than recomputed on read. A payslip is a statement of what was
    /// paid; if it were derived live it would quietly change whenever the rules, the salary or the
    /// attendance behind it were edited.
    /// </summary>
    public class PayrollLine
    {
        public int Id { get; set; }

        public int PayrollRunId { get; set; }
        public int EmployeeId { get; set; }

        // Who this was, at the time. Employees get renamed and move departments.
        [MaxLength(160)]
        public string EmployeeName { get; set; } = string.Empty;

        [MaxLength(40)]
        public string? EmployeeCode { get; set; }

        [MaxLength(120)]
        public string? Department { get; set; }

        [MaxLength(120)]
        public string? Designation { get; set; }

        // The agreed monthly figures this line was paid from.
        public decimal MonthlyCtc { get; set; }
        public decimal Basic { get; set; }
        public decimal Hra { get; set; }
        public decimal Conveyance { get; set; }
        public decimal Gratuity { get; set; }
        public decimal EmployeePf { get; set; }
        public decimal EmployerPf { get; set; }
        public decimal GrossMonthly { get; set; }

        // What attendance made of the month.
        public int WorkingDays { get; set; }
        public decimal PayableDays { get; set; }
        public decimal LopDays { get; set; }

        /// <summary>Days present, on paid leave, on holiday or weekly off — anything that pays.</summary>
        public int PresentDays { get; set; }
        public int PaidLeaveDays { get; set; }
        public int HalfDays { get; set; }
        public int AbsentDays { get; set; }

        // What is actually paid, after attendance.
        public decimal EarnedBasic { get; set; }
        public decimal EarnedHra { get; set; }
        public decimal EarnedConveyance { get; set; }
        public decimal EarnedGross { get; set; }
        public decimal LopAmount { get; set; }
        public decimal TotalDeductions { get; set; }
        public decimal NetPay { get; set; }

        [MaxLength(300)]
        public string? Note { get; set; }
    }
}
