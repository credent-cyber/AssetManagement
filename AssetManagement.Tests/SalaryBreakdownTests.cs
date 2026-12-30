using AssetManagement.Dto.Modules.Payroll;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Checked against "July Joiner_Salary Bifurcation2.xlsx", which is the agreement about how a
    /// CTC is split. Its stated rules are:
    ///
    ///   Basic will be 50% of CTC
    ///   HRA will be 50% of Basic
    ///   Conveyance will be +CTC-Basic-HRA-Gratuity-PF
    ///   PF deduction will be 3600 - 1800 for employee and 1800 for employer
    ///   Gratuity will be 4.8% of basic
    ///
    /// These tests hold the arithmetic to those sentences, and to the two employees worked out by
    /// hand in the same file.
    /// </summary>
    public class SalaryBreakdownTests
    {
        private static PayrollConfig Sheet() => new();   // the defaults are the sheet's rules

        [Fact]
        public void The_worked_example_in_the_sheet_comes_out_as_written()
        {
            // The sheet's own template block, on a CTC of 70,000.
            var c = SalaryBreakdown.For(70000m, Sheet());

            Assert.Equal(35000m, c.Basic);        // 50% of CTC
            Assert.Equal(17500m, c.Hra);          // 50% of Basic
            Assert.Equal(1680m, c.Gratuity);      // 4.8% of Basic
            Assert.Equal(1800m, c.EmployeePf);
            Assert.Equal(1800m, c.EmployerPf);

            // CTC - Basic - HRA - Gratuity - PF, exactly as the rule is written.
            Assert.Equal(14020m, c.Conveyance);
            Assert.Equal(66520m, c.GrossMonthly);
            Assert.Equal(64720m, c.MonthlyInHand);
        }

        [Fact]
        public void The_components_add_back_up_to_the_agreed_ctc()
        {
            // The property the sheet is really asserting: a split that does not reconcile is wrong,
            // whatever the individual figures look like.
            foreach (var ctc in new[] { 26800m, 29769m, 70000m, 88600m, 125000m })
            {
                var config = Sheet();
                var c = SalaryBreakdown.For(ctc, config);

                Assert.Equal(ctc, c.GrossMonthly + c.EmployerPf + c.Gratuity);
                Assert.True(SalaryBreakdown.IsCoherent(c, config));
            }
        }

        [Fact]
        public void Leaving_gratuity_outside_ctc_moves_it_into_conveyance()
        {
            // The same sheet contains a second reading: its formula for the template block does not
            // subtract gratuity, and one employee's figures only reconcile that way. On 70,000 the
            // choice is worth 1,680 a month, which is why it is configuration and not a guess.
            var config = Sheet();
            config.GratuityInCtc = false;

            var c = SalaryBreakdown.For(70000m, config);

            Assert.Equal(15700m, c.Conveyance);          // 1,680 more than the other reading
            Assert.Equal(68200m, c.GrossMonthly);
            Assert.Equal(66400m, c.MonthlyInHand);
            Assert.Equal(70000m, c.GrossMonthly + c.EmployerPf);
            Assert.True(SalaryBreakdown.IsCoherent(c, config));
        }

        [Fact]
        public void An_offer_that_does_not_follow_the_formula_keeps_its_agreed_figures()
        {
            // Sandeep in the sheet: 88,600 CTC with a Basic of 44,600 where the rule gives 44,300,
            // gratuity outside the CTC, and an in-hand of 85,000. The agreed number wins.
            var config = Sheet();
            config.GratuityInCtc = false;

            var pinned = new SalaryStructure
            {
                MonthlyCtc = 88600m,
                BasicOverride = 44600m,
                HraOverride = 22300m,
                ConveyanceOverride = 19900m,
            };

            var c = SalaryBreakdown.For(88600m, config, pinned);

            Assert.Equal(44600m, c.Basic);
            Assert.Equal(22300m, c.Hra);
            Assert.Equal(19900m, c.Conveyance);
            Assert.Equal(86800m, c.GrossMonthly);
            Assert.Equal(85000m, c.MonthlyInHand);
            Assert.Equal(88600m, c.GrossMonthly + c.EmployerPf);
        }

        [Fact]
        public void Percentages_are_configuration_not_constants()
        {
            var config = new PayrollConfig
            {
                BasicPercentOfCtc = 40m,
                HraPercentOfBasic = 40m,
                GratuityPercentOfBasic = 4.8m,
                EmployeePfMonthly = 1800m,
                EmployerPfMonthly = 1800m,
            };

            var c = SalaryBreakdown.For(100000m, config);

            Assert.Equal(40000m, c.Basic);
            Assert.Equal(16000m, c.Hra);
            Assert.Equal(1920m, c.Gratuity);
            Assert.Equal(100000m - 40000m - 16000m - 1800m - 1920m, c.Conveyance);
        }

        [Fact]
        public void A_ctc_too_small_to_cover_its_fixed_parts_is_flagged_rather_than_shown_negative()
        {
            // Below roughly 4,000 a month the employer PF and gratuity alone exceed what is left
            // after Basic and HRA. Conveyance would go negative and gross would exceed the CTC.
            var config = Sheet();
            var c = SalaryBreakdown.For(3000m, config);

            Assert.True(c.Conveyance >= 0);
            Assert.False(SalaryBreakdown.IsCoherent(c, config));
        }

        [Fact]
        public void Annual_figures_are_twelve_times_the_month()
        {
            var c = SalaryBreakdown.For(70000m, Sheet());

            Assert.Equal(840000m, c.AnnualCtc);
            Assert.Equal(66520m * 12, c.AnnualGross);
        }
    }
}
