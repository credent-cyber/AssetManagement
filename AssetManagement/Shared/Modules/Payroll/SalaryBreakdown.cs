namespace AssetManagement.Dto.Modules.Payroll
{
    /// <summary>
    /// The rules that turn a cost to company into its components.
    ///
    /// Percentages rather than amounts, because that is how the bifurcation sheet states them:
    /// "Basic will be 50% of CTC", "HRA will be 50% of Basic", "Gratuity will be 4.8% of Basic",
    /// "PF deduction will be 3600 - 1800 for employee and 1800 for employer".
    /// </summary>
    public sealed class PayrollConfig
    {
        public decimal BasicPercentOfCtc { get; set; } = 50m;
        public decimal HraPercentOfBasic { get; set; } = 50m;
        public decimal GratuityPercentOfBasic { get; set; } = 4.8m;

        public decimal EmployeePfMonthly { get; set; } = 1800m;
        public decimal EmployerPfMonthly { get; set; } = 1800m;

        /// <summary>
        /// Whether gratuity is part of the cost to company, and so comes out of conveyance.
        ///
        /// The source sheet says both. Its written rule — "Conveyance will be
        /// +CTC-Basic-HRA-Gratuity-PF" — puts gratuity inside CTC, and one worked example follows
        /// that. Its own formula for the same block does not subtract gratuity, and a second
        /// employee's figures only reconcile if it is outside. On 70,000 the difference is 1,680 a
        /// month of conveyance, so it is a real choice rather than a rounding argument, and it is
        /// configuration rather than something to guess at.
        /// </summary>
        public bool GratuityInCtc { get; set; } = true;

        /// <summary>Decimal places for every derived component. The sheet works in whole rupees.</summary>
        public int RoundTo { get; set; }
    }

    /// <summary>One employee's monthly figures, before attendance is applied.</summary>
    public sealed record SalaryComponents(
        decimal MonthlyCtc,
        decimal Basic,
        decimal Hra,
        decimal Conveyance,
        decimal Gratuity,
        decimal EmployeePf,
        decimal EmployerPf,
        decimal GrossMonthly,
        decimal MonthlyInHand)
    {
        public decimal AnnualCtc => MonthlyCtc * 12;
        public decimal AnnualGross => GrossMonthly * 12;
    }

    /// <summary>
    /// Turns a CTC into its components. Pure arithmetic, no database and no clock, so it can be
    /// checked directly against the bifurcation sheet it came from.
    /// </summary>
    public static class SalaryBreakdown
    {
        /// <param name="pinned">
        /// Components an offer fixed by hand. A real offer does not always follow the formula, and
        /// where it does not, the agreed figure wins over the derived one.
        /// </param>
        public static SalaryComponents For(decimal monthlyCtc, PayrollConfig config, SalaryStructure? pinned = null)
        {
            if (monthlyCtc < 0) monthlyCtc = 0;

            var basic = pinned?.BasicOverride
                        ?? Round(monthlyCtc * Pct(config.BasicPercentOfCtc), config.RoundTo);

            var hra = pinned?.HraOverride
                      ?? Round(basic * Pct(config.HraPercentOfBasic), config.RoundTo);

            var gratuity = pinned?.GratuityOverride
                           ?? Round(basic * Pct(config.GratuityPercentOfBasic), config.RoundTo);

            var employeePf = pinned?.EmployeePfOverride ?? config.EmployeePfMonthly;
            var employerPf = pinned?.EmployerPfOverride ?? config.EmployerPfMonthly;

            // Conveyance is the balancing figure: whatever the CTC has left after the parts that are
            // fixed by rule. That is what makes the components add back up to the agreed CTC exactly,
            // which is the property the sheet is really asserting.
            var conveyance = pinned?.ConveyanceOverride
                             ?? monthlyCtc - basic - hra - employerPf - (config.GratuityInCtc ? gratuity : 0m);

            // A CTC too small to cover its own fixed parts would otherwise show a negative allowance
            // and a gross above the CTC. Clamping keeps the payslip coherent; the caller is warned
            // separately by IsCoherent.
            if (conveyance < 0) conveyance = 0;

            var gross = basic + hra + conveyance;

            return new SalaryComponents(
                MonthlyCtc: monthlyCtc,
                Basic: basic,
                Hra: hra,
                Conveyance: conveyance,
                Gratuity: gratuity,
                EmployeePf: employeePf,
                EmployerPf: employerPf,
                GrossMonthly: gross,
                MonthlyInHand: gross - employeePf);
        }

        /// <summary>
        /// Whether the components still add back up to the CTC they came from.
        ///
        /// False means the CTC cannot cover its own fixed parts — conveyance was clamped at zero —
        /// and the figures on screen no longer describe the agreed cost. Worth saying out loud
        /// rather than showing a payslip that quietly does not reconcile.
        /// </summary>
        public static bool IsCoherent(SalaryComponents c, PayrollConfig config)
        {
            var rebuilt = c.GrossMonthly + c.EmployerPf + (config.GratuityInCtc ? c.Gratuity : 0m);
            return Math.Abs(rebuilt - c.MonthlyCtc) <= 1m;
        }

        private static decimal Pct(decimal percent) => percent / 100m;

        private static decimal Round(decimal value, int places) =>
            Math.Round(value, Math.Clamp(places, 0, 4), MidpointRounding.AwayFromZero);
    }
}
