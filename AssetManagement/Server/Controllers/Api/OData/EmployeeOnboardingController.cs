using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Routing.Controllers;
using System.Linq;
using System.Threading.Tasks;

namespace AssetManagement.Server.Controllers.Api.OData
{
    /// <summary>
    /// Onboarding candidates. Gated by onboarding.view and scoped by company:
    /// Organization-wide callers see all candidates; company-scoped callers see candidates
    /// in their assigned company.
    /// </summary>
    [Authorize]
    public class EmployeeOnboardingController : ODataController
    {
        public ILogger<EmployeeOnboardingController> Logger { get; }
        public AppDbContext DbContext { get; }
        private readonly PermissionResolver _permissions;
        private readonly CurrentEmployeeAccessor _currentEmployee;

        public EmployeeOnboardingController(
            ILogger<EmployeeOnboardingController> logger,
            AppDbContext dbContext,
            PermissionResolver permissions,
            CurrentEmployeeAccessor currentEmployee)
        {
            Logger = logger;
            DbContext = dbContext;
            _permissions = permissions;
            _currentEmployee = currentEmployee;
        }

        [EnableQuery(PageSize = ODataPaging.MaxPageSize)]
        [RequiresPermission(Permissions.Onboarding.View)]
        public async Task<IQueryable<EmployeeOnboardingDto>> Get()
        {
            var scope = await _permissions.ScopeForAsync(User, Permissions.Onboarding.View);
            var query = DbContext.EmployeeOnboarding.AsQueryable();

            if (scope <= PermissionScope.Company && scope != PermissionScope.All)
            {
                var me = await _currentEmployee.GetAsync(User);
                if (me != null && !string.IsNullOrWhiteSpace(me.CompanyCode))
                {
                    query = query.Where(e => e.CompanyCode == me.CompanyCode);
                }
            }

            return query.OrderByDescending(e => e.Id);
        }
    }
}
