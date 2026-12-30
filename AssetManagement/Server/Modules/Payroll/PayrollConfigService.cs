using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Payroll;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Payroll
{
    /// <summary>
    /// The salary breakdown rules, kept in AppSettings beside the attendance ones rather than in a
    /// table of their own. There is exactly one set of them, and a table with a single row invites
    /// the question of what a second row would mean.
    /// </summary>
    public sealed class PayrollConfigService
    {
        private const string Prefix = "Payroll:";

        private const string BasicPctKey = Prefix + "BasicPercentOfCtc";
        private const string HraPctKey = Prefix + "HraPercentOfBasic";
        private const string GratuityPctKey = Prefix + "GratuityPercentOfBasic";
        private const string EmployeePfKey = Prefix + "EmployeePfMonthly";
        private const string EmployerPfKey = Prefix + "EmployerPfMonthly";
        private const string GratuityInCtcKey = Prefix + "GratuityInCtc";
        private const string RoundToKey = Prefix + "RoundTo";
        private const string HalfDayCostsHalfPayKey = Prefix + "HalfDayCostsHalfPay";

        private readonly AppDbContext _db;

        public PayrollConfigService(AppDbContext db) => _db = db;

        public async Task<PayrollConfigDto> GetAsync()
        {
            var rows = await _db.AppSettings.AsNoTracking()
                .Where(s => s.Key.StartsWith(Prefix))
                .ToDictionaryAsync(s => s.Key, s => s.Value);

            var defaults = new PayrollConfigDto();

            return new PayrollConfigDto
            {
                BasicPercentOfCtc = Dec(rows, BasicPctKey, defaults.BasicPercentOfCtc),
                HraPercentOfBasic = Dec(rows, HraPctKey, defaults.HraPercentOfBasic),
                GratuityPercentOfBasic = Dec(rows, GratuityPctKey, defaults.GratuityPercentOfBasic),
                EmployeePfMonthly = Dec(rows, EmployeePfKey, defaults.EmployeePfMonthly),
                EmployerPfMonthly = Dec(rows, EmployerPfKey, defaults.EmployerPfMonthly),
                GratuityInCtc = Bool(rows, GratuityInCtcKey, defaults.GratuityInCtc),
                RoundTo = (int)Dec(rows, RoundToKey, defaults.RoundTo),
                HalfDayCostsHalfPay = Bool(rows, HalfDayCostsHalfPayKey, defaults.HalfDayCostsHalfPay),
            };
        }

        /// <summary>The calculator's view of the same settings.</summary>
        public async Task<PayrollConfig> GetRulesAsync()
        {
            var dto = await GetAsync();
            return ToRules(dto);
        }

        public static PayrollConfig ToRules(PayrollConfigDto dto) => new()
        {
            BasicPercentOfCtc = dto.BasicPercentOfCtc,
            HraPercentOfBasic = dto.HraPercentOfBasic,
            GratuityPercentOfBasic = dto.GratuityPercentOfBasic,
            EmployeePfMonthly = dto.EmployeePfMonthly,
            EmployerPfMonthly = dto.EmployerPfMonthly,
            GratuityInCtc = dto.GratuityInCtc,
            RoundTo = dto.RoundTo,
        };

        /// <summary>Returns an error message, or null when saved.</summary>
        public async Task<string?> SaveAsync(PayrollConfigDto dto)
        {
            if (dto.BasicPercentOfCtc is <= 0 or > 100) return "Basic must be between 0 and 100 percent of CTC.";
            if (dto.HraPercentOfBasic is < 0 or > 100) return "HRA must be between 0 and 100 percent of Basic.";
            if (dto.GratuityPercentOfBasic is < 0 or > 100) return "Gratuity must be between 0 and 100 percent of Basic.";
            if (dto.EmployeePfMonthly < 0 || dto.EmployerPfMonthly < 0) return "PF cannot be negative.";
            if (dto.RoundTo is < 0 or > 4) return "Rounding must be between 0 and 4 decimal places.";

            // Basic plus HRA already exceeding the CTC leaves nothing for conveyance and every
            // payslip would be clamped. Refusing here is friendlier than a company of broken slips.
            var basicShare = dto.BasicPercentOfCtc / 100m;
            var hraShare = basicShare * (dto.HraPercentOfBasic / 100m);
            if (basicShare + hraShare > 1m)
                return $"Basic and HRA together come to {(basicShare + hraShare) * 100:0.#}% of CTC, leaving nothing for conveyance.";

            await SetAsync(BasicPctKey, dto.BasicPercentOfCtc.ToString(), "Basic as a percentage of monthly CTC");
            await SetAsync(HraPctKey, dto.HraPercentOfBasic.ToString(), "HRA as a percentage of Basic");
            await SetAsync(GratuityPctKey, dto.GratuityPercentOfBasic.ToString(), "Gratuity as a percentage of Basic");
            await SetAsync(EmployeePfKey, dto.EmployeePfMonthly.ToString(), "Employee PF deducted each month");
            await SetAsync(EmployerPfKey, dto.EmployerPfMonthly.ToString(), "Employer PF contributed each month");
            await SetAsync(GratuityInCtcKey, dto.GratuityInCtc ? "true" : "false", "Whether gratuity forms part of CTC");
            await SetAsync(RoundToKey, dto.RoundTo.ToString(), "Decimal places for derived salary components");
            await SetAsync(HalfDayCostsHalfPayKey, dto.HalfDayCostsHalfPay ? "true" : "false", "Whether a half day is paid at half a day");

            await _db.SaveChangesAsync();
            return null;
        }

        private async Task SetAsync(string key, string value, string description)
        {
            var row = await _db.AppSettings.FirstOrDefaultAsync(s => s.Key == key);
            if (row is null)
                _db.AppSettings.Add(new AppSetting { Key = key, Value = value, Description = description });
            else
                row.Value = value;
        }

        private static decimal Dec(IReadOnlyDictionary<string, string> rows, string key, decimal fallback) =>
            rows.TryGetValue(key, out var raw) && decimal.TryParse(raw, out var v) ? v : fallback;

        private static bool Bool(IReadOnlyDictionary<string, string> rows, string key, bool fallback) =>
            rows.TryGetValue(key, out var raw) && bool.TryParse(raw, out var v) ? v : fallback;
    }
}
