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
    /// <summary>
    /// The companies management grid.
    ///
    /// A company is a reference record, not an employee record, so there is nothing to scope it by
    /// and it is not scoped. It is still gated: this feeds a management screen, not the company
    /// selectors on the employee and asset forms — those read api/App/all-Company, which stays
    /// open to any signed-in user precisely so the forms keep working.
    /// </summary>
    [Authorize]
    public class CompanyController : ODataController
    {
        public ILogger<CompanyController> Logger { get; }
        public AppDbContext DbContext { get; }
        public CompanyController(ILogger<CompanyController> logger, AppDbContext dbContext)
        {
            Logger = logger;
            DbContext = dbContext;
        }

        [EnableQuery(PageSize = ODataPaging.MaxPageSize)]
        [RequiresPermission(Permissions.Companies.View)]
        public IQueryable<Company> Get()
        {
            return DbContext.Company.OrderByDescending(c => c.Id);
        }
    }
}
