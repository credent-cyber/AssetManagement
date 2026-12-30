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
    /// <summary>
    /// The employee grid's data source.
    ///
    /// The scope predicate is composed into the query <b>before</b> it is returned, so it becomes
    /// part of the SQL that <c>$filter</c>, <c>$orderby</c> and <c>$top</c> are then applied to.
    /// Filtering after the fact would leave a caller able to page past their own scope.
    /// </summary>
    [Authorize]
    public class EmployeeController : ODataController
    {
        public ILogger<EmployeeController> Logger { get; }
        public AppDbContext DbContext { get; }
        private readonly ScopedQuery _scope;

        public EmployeeController(ILogger<EmployeeController> logger, AppDbContext dbContext, ScopedQuery scope)
        {
            Logger = logger;
            DbContext = dbContext;
            _scope = scope;
        }

        [EnableQuery(MaxNodeCount = 1000, PageSize = ODataPaging.MaxPageSize)]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<IQueryable<Employee>> Get()
        {
            var scope = await _scope.ForAsync(User, Permissions.Employees.View);
            return DbContext.Employee.InScope(scope, e => e.Id).OrderByDescending(e => e.Id);
        }
    }
}
