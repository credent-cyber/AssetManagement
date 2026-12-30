using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Routing.Controllers;

namespace AssetManagement.Server.Controllers.Api.OData
{
    [Authorize]
    public class AllocationController : ODataController
    {
        public ILogger<AllocationController> Logger { get; }
        public AppDbContext DbContext { get; }
        private readonly ScopedQuery _scope;

        public AllocationController(ILogger<AllocationController> logger, AppDbContext dbContext, ScopedQuery scope)
        {
            Logger = logger;
            DbContext = dbContext;
            _scope = scope;
        }

        [EnableQuery(PageSize = ODataPaging.MaxPageSize)]
        [RequiresPermission(Permissions.Allocations.View)]
        public async Task<IQueryable<Allocation>> Get()
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.View);
            return DbContext.Allocation.InScope(scope, a => a.EmployeeId).OrderByDescending(a => a.Id);
        }
    }
}
