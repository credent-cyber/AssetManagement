using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Routing.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Controllers.Api.OData
{
    [Authorize]
    public class ReportController : ODataController
    {
        public ILogger<ReportController> Logger { get; }
        public AppDbContext DbContext { get; }
        private readonly ScopedQuery _scope;

        public ReportController(ILogger<ReportController> logger, AppDbContext dbContext, ScopedQuery scope)
        {
            Logger = logger;
            DbContext = dbContext;
            _scope = scope;
        }

        [EnableQuery(PageSize = ODataPaging.MaxPageSize)]
        [RequiresPermission(Permissions.Reports.View)]
        public async Task<IQueryable<AllocationLog>> Get()
        {
            var scope = await _scope.ForAsync(User, Permissions.Reports.View);
            return DbContext.AllocationLog.InScope(scope, l => l.EmployeeId).OrderByDescending(l => l.Id);
        }
    }
}
