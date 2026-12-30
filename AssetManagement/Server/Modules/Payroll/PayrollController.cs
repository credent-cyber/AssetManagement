using AssetManagement.Dto.Modules.Payroll;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Modules.Payroll
{
    /// <summary>
    /// Payroll is money, so the four jobs are separated: seeing pay, setting pay, running a month,
    /// and changing the rules. Accounts and HR do not necessarily hold all four, and the permission
    /// on each action is what says so.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(AuthenticationSchemes = $"{ExternalApiConstants.JwtScheme},Identity.Application")]
    public class PayrollController : ControllerBase
    {
        private readonly PayrollService _payroll;
        private readonly PayrollConfigService _config;
        private readonly CurrentEmployeeAccessor _employee;
        private readonly PermissionResolver _permissions;

        public PayrollController(
            PayrollService payroll,
            PayrollConfigService config,
            CurrentEmployeeAccessor employee,
            PermissionResolver permissions)
        {
            _payroll = payroll;
            _config = config;
            _employee = employee;
            _permissions = permissions;
        }

        private IActionResult NotLinked() =>
            BadRequest(new { isSuccess = false, message = "Your login is not linked to an employee record." });

        // --- the breakdown rules ---------------------------------------------------------------

        /// <summary>
        /// Readable by anyone who may see pay, not just by whoever may change the rules: a payslip
        /// cannot be explained without them, and they describe policy rather than anything secret.
        /// </summary>
        [HttpGet("config")]
        [RequiresPermission(Permissions.Payroll.View)]
        public async Task<IActionResult> GetConfig() => Ok(await _config.GetAsync());

        [HttpPut("config")]
        [RequiresPermission(Permissions.Payroll.Configure)]
        public async Task<IActionResult> SaveConfig([FromBody] PayrollConfigDto dto)
        {
            var error = await _config.SaveAsync(dto);
            return error is null
                ? Ok(new { isSuccess = true, message = "Salary breakdown rules saved." })
                : BadRequest(new { isSuccess = false, message = error });
        }

        // --- salaries ---------------------------------------------------------------------------

        [HttpGet("salaries")]
        [RequiresPermission(Permissions.Payroll.View)]
        public async Task<IActionResult> Salaries(
            [FromQuery] int page = 1, [FromQuery] int pageSize = 25, [FromQuery] string? search = null)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var scope = await _permissions.ScopeForAsync(User, Permissions.Payroll.View);
            return Ok(await _payroll.SalariesAsync(me, scope, page, pageSize, search));
        }

        [HttpGet("salaries/{employeeId:int}")]
        [RequiresPermission(Permissions.Payroll.View)]
        public async Task<IActionResult> Salary(int employeeId)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var scope = await _permissions.ScopeForAsync(User, Permissions.Payroll.View);
            var view = await _payroll.SalaryForAsync(me, scope, employeeId);
            return view is null ? Forbid() : Ok(view);
        }

        [HttpGet("salaries/{employeeId:int}/history")]
        [RequiresPermission(Permissions.Payroll.View)]
        public async Task<IActionResult> SalaryHistory(int employeeId)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var scope = await _permissions.ScopeForAsync(User, Permissions.Payroll.View);

            // Reuse the single-record scope test rather than trusting the id in the route.
            if (await _payroll.SalaryForAsync(me, scope, employeeId) is null) return Forbid();
            return Ok(await _payroll.HistoryAsync(employeeId));
        }

        [HttpPost("salaries")]
        [RequiresPermission(Permissions.Payroll.ManageSalary)]
        public async Task<IActionResult> SaveSalary([FromBody] SalaryStructureDto dto)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var scope = await _permissions.ScopeForAsync(User, Permissions.Payroll.ManageSalary);
            var error = await _payroll.SaveSalaryAsync(me, scope, dto);
            return error is null
                ? Ok(new { isSuccess = true, message = "Salary saved." })
                : BadRequest(new { isSuccess = false, message = error });
        }

        // --- runs ---------------------------------------------------------------------------------

        [HttpGet("runs")]
        [RequiresPermission(Permissions.Payroll.View)]
        public async Task<IActionResult> Runs()
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var scope = await _permissions.ScopeForAsync(User, Permissions.Payroll.View);
            return Ok(await _payroll.RunsAsync(me, scope));
        }

        [HttpGet("runs/{id:int}")]
        [RequiresPermission(Permissions.Payroll.View)]
        public async Task<IActionResult> Run(int id)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var scope = await _permissions.ScopeForAsync(User, Permissions.Payroll.View);
            var detail = await _payroll.RunDetailAsync(me, scope, id);
            return detail is null ? NotFound() : Ok(detail);
        }

        /// <summary>
        /// The register as a formatted .xlsx. Scoped exactly like the on-screen register, so an
        /// export can never contain a row the caller could not already see.
        /// </summary>
        [HttpGet("runs/{id:int}/export")]
        [RequiresPermission(Permissions.Payroll.View)]
        public async Task<IActionResult> Export(int id)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var scope = await _permissions.ScopeForAsync(User, Permissions.Payroll.View);
            var detail = await _payroll.RunDetailAsync(me, scope, id);
            if (detail is null) return NotFound();

            var bytes = PayrollExcel.Register(detail);
            var name = $"payroll-{detail.Run.Year}-{detail.Run.Month:00}.xlsx";
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
        }

        [HttpPost("runs/generate")]
        [RequiresPermission(Permissions.Payroll.Process)]
        public async Task<IActionResult> Generate([FromBody] GenerateBody body)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var result = await _payroll.GenerateAsync(me, body.Year, body.Month, body.CompanyCode);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }

        [HttpPost("runs/{id:int}/finalise")]
        [RequiresPermission(Permissions.Payroll.Process)]
        public async Task<IActionResult> Finalise(int id)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var error = await _payroll.FinaliseAsync(me, id);
            return error is null
                ? Ok(new { isSuccess = true, message = "Payroll finalised." })
                : BadRequest(new { isSuccess = false, message = error });
        }

        [HttpPost("runs/{id:int}/reopen")]
        [RequiresPermission(Permissions.Payroll.Process)]
        public async Task<IActionResult> Reopen(int id)
        {
            var me = await _employee.GetAsync(User);
            if (me is null) return NotLinked();
            var error = await _payroll.ReopenAsync(me, id);
            return error is null
                ? Ok(new { isSuccess = true, message = "Payroll reopened for editing." })
                : BadRequest(new { isSuccess = false, message = error });
        }

        public sealed record GenerateBody(int Year, int Month, string? CompanyCode);
    }
}
