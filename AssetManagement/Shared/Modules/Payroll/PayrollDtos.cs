using System;
using System.Collections.Generic;

namespace AssetManagement.Dto.Modules.Payroll
{
    /// <summary>An employee's current salary, with the derived split shown alongside.</summary>
    public class EmployeeSalaryView
    {
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string? EmployeeCode { get; set; }
        public string? Department { get; set; }
        public string? Designation { get; set; }
        public string? ProfilePhotoUrl { get; set; }

        /// <summary>Null when nobody has set a salary yet — the case the list has to make obvious.</summary>
        public int? StructureId { get; set; }
        public DateOnly? EffectiveFrom { get; set; }

        public decimal MonthlyCtc { get; set; }
        public decimal AnnualCtc { get; set; }

        public decimal Basic { get; set; }
        public decimal Hra { get; set; }
        public decimal Conveyance { get; set; }
        public decimal Gratuity { get; set; }
        public decimal EmployeePf { get; set; }
        public decimal EmployerPf { get; set; }
        public decimal GrossMonthly { get; set; }
        public decimal MonthlyInHand { get; set; }

        /// <summary>Which components were pinned by hand rather than derived, for the UI to mark.</summary>
        public bool HasOverrides { get; set; }

        /// <summary>False when the components no longer add back up to the CTC.</summary>
        public bool IsCoherent { get; set; } = true;

        public string? Note { get; set; }
    }

    public class PagedEmployeeSalaries
    {
        public List<EmployeeSalaryView> Items { get; set; } = new();
        public int Total { get; set; }
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int TotalPages => PageSize <= 0 ? 1 : (int)Math.Ceiling(Total / (double)PageSize);

        /// <summary>How many of the people in scope still have no salary set at all.</summary>
        public int WithoutSalary { get; set; }
    }

    /// <summary>What the salary editor posts. Any override left null goes back to being derived.</summary>
    public class SalaryStructureDto
    {
        public int EmployeeId { get; set; }
        public DateOnly EffectiveFrom { get; set; }
        public decimal MonthlyCtc { get; set; }

        public decimal? BasicOverride { get; set; }
        public decimal? HraOverride { get; set; }
        public decimal? ConveyanceOverride { get; set; }
        public decimal? GratuityOverride { get; set; }
        public decimal? EmployeePfOverride { get; set; }
        public decimal? EmployerPfOverride { get; set; }

        public string? Note { get; set; }
    }

    /// <summary>The breakdown rules, as the configuration page edits them.</summary>
    public class PayrollConfigDto
    {
        public decimal BasicPercentOfCtc { get; set; } = 50m;
        public decimal HraPercentOfBasic { get; set; } = 50m;
        public decimal GratuityPercentOfBasic { get; set; } = 4.8m;
        public decimal EmployeePfMonthly { get; set; } = 1800m;
        public decimal EmployerPfMonthly { get; set; } = 1800m;
        public bool GratuityInCtc { get; set; } = true;
        public int RoundTo { get; set; }

        /// <summary>Whether a half day costs half a day's pay. Off means half days are paid in full.</summary>
        public bool HalfDayCostsHalfPay { get; set; } = true;

        /// <summary>Live preview so the page shows what a change does before it is saved.</summary>
        public decimal PreviewCtc { get; set; } = 70000m;
    }

    public class PayrollRunView
    {
        public int Id { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public string MonthName => Month is >= 1 and <= 12
            ? System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(Month)
            : Month.ToString();

        public PayrollRunStatus Status { get; set; }
        public int WorkingDays { get; set; }
        public DateTime GeneratedAt { get; set; }
        public string? GeneratedBy { get; set; }
        public DateTime? FinalisedAt { get; set; }
        public string? FinalisedBy { get; set; }

        public int EmployeeCount { get; set; }
        public decimal TotalGross { get; set; }
        public decimal TotalDeductions { get; set; }
        public decimal TotalNetPay { get; set; }
        public string? Note { get; set; }
    }

    /// <summary>One row of the employee-wise payroll register.</summary>
    public class PayrollLineView
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string? EmployeeCode { get; set; }
        public string? Department { get; set; }
        public string? Designation { get; set; }

        public decimal MonthlyCtc { get; set; }
        public decimal Basic { get; set; }
        public decimal Hra { get; set; }
        public decimal Conveyance { get; set; }
        public decimal Gratuity { get; set; }
        public decimal EmployeePf { get; set; }
        public decimal EmployerPf { get; set; }
        public decimal GrossMonthly { get; set; }

        public int WorkingDays { get; set; }
        public decimal PayableDays { get; set; }
        public decimal LopDays { get; set; }
        public int PresentDays { get; set; }
        public int PaidLeaveDays { get; set; }
        public int HalfDays { get; set; }
        public int AbsentDays { get; set; }

        public decimal EarnedBasic { get; set; }
        public decimal EarnedHra { get; set; }
        public decimal EarnedConveyance { get; set; }
        public decimal EarnedGross { get; set; }
        public decimal LopAmount { get; set; }
        public decimal TotalDeductions { get; set; }
        public decimal NetPay { get; set; }
        public string? Note { get; set; }
    }

    public class PayrollRunDetail
    {
        public PayrollRunView Run { get; set; } = new();
        public List<PayrollLineView> Lines { get; set; } = new();
    }

    /// <summary>What generating a month reports back, including who it could not pay.</summary>
    public class PayrollGenerateResult
    {
        public bool IsSuccess { get; set; }
        public string? Message { get; set; }
        public PayrollRunView? Run { get; set; }

        /// <summary>Employees skipped because no salary is on record for them.</summary>
        public List<string> SkippedNoSalary { get; set; } = new();

        /// <summary>Employees whose components no longer reconcile to their CTC.</summary>
        public List<string> Incoherent { get; set; } = new();

        /// <summary>Employees the attendance register returned nothing for, so there was no basis to
        /// pay them. Left out and named rather than paid a full month unchecked.</summary>
        public List<string> NoAttendance { get; set; } = new();
    }
}
