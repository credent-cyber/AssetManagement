namespace AssetManagement.Dto.Modules.Payroll
{
    public enum PayrollRunStatus
    {
        /// <summary>Generated and re-generatable. Nothing has been paid against it.</summary>
        Draft = 0,

        /// <summary>Frozen. What Accounts paid and what the system says are now the same thing.</summary>
        Finalised = 1,
    }
}
