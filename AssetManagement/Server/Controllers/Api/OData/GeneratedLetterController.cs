using System.Linq;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Routing.Controllers;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Controllers.Api.OData
{
    [Authorize]
    public class GeneratedLetterController : ODataController
    {
        public GeneratedLetterController(
            ILogger<GeneratedLetterController> logger,
            AppDbContext dbContext,
            ScopedQuery scope)
        {
            Logger = logger;
            DbContext = dbContext;
            _scope = scope;
        }

        public ILogger<GeneratedLetterController> Logger { get; }
        public AppDbContext DbContext { get; }
        private readonly ScopedQuery _scope;

        [EnableQuery(PageSize = ODataPaging.MaxPageSize)]
        [RequiresPermission(Permissions.Letters.View)]
        public async Task<IQueryable<GeneratedLetter>> Get()
        {
            var scope = await _scope.ForAsync(User, Permissions.Letters.View);
            var letters = DbContext.GeneratedLetter.InScope(scope, l => l.EmployeeId);

            var data = from letter in letters
                       join employee in DbContext.Employee on letter.EmployeeId equals employee.Id into empGroup
                       from employee in empGroup.DefaultIfEmpty()
                       join company in DbContext.Company on letter.CompanyId equals company.Id into companyGroup
                       from company in companyGroup.DefaultIfEmpty()
                       select new GeneratedLetter
                       {
                           Id = letter.Id,
                           EmployeeId = letter.EmployeeId,
                           CompanyId = letter.CompanyId,
                           LetterType = letter.LetterType,
                           Status = letter.Status,
                           LetterDate = letter.LetterDate,
                           CurrentVersionNo = letter.CurrentVersionNo,
                           CreatedBy = letter.CreatedBy ?? string.Empty,
                           CreatedAt = letter.CreatedAt,
                           ReleasedFileName = letter.ReleasedFileName ?? string.Empty,
                           EmployeeName = employee != null ? (employee.EmployeeName ?? string.Empty) : string.Empty,
                           EmployeeCode = employee != null ? (employee.EmployeeId ?? string.Empty) : string.Empty,
                           CompanyCode = company != null ? (company.CompanyCode ?? string.Empty) : string.Empty,
                           LetterTypeText = letter.LetterType == LetterType.Offer ? "Offer" : "Appointment",
                           StatusText = letter.Status.ToString(),
                       };

            return data.OrderByDescending(l => l.Id);
        }
    }
}
