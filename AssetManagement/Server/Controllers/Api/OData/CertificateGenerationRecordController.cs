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
    public class CertificateGenerationRecordController : ODataController
    {
        public CertificateGenerationRecordController(
            ILogger<CertificateGenerationRecordController> logger,
            AppDbContext dbContext,
            ScopedQuery scope)
        {
            Logger = logger;
            DbContext = dbContext;
            _scope = scope;
        }

        public ILogger<CertificateGenerationRecordController> Logger { get; }
        public AppDbContext DbContext { get; }
        private readonly ScopedQuery _scope;

        [EnableQuery(PageSize = ODataPaging.MaxPageSize)]
        [RequiresPermission(Permissions.Certificates.Generate)]
        public async Task<IQueryable<CertificateGenerationRecord>> Get()
        {
            // Scoped on the same column the join uses — the employee key, held as text on this table.
            var scope = await _scope.ForAsync(User, Permissions.Certificates.Generate);
            var records = DbContext.CertificateGenerationRecords
                .InValues(scope.EmployeeIdsAsText(), r => r.EmployeeId);

            // record.EmployeeId stores Employee.Id (int PK) as a string (e.g. "158").
            // We join on the numeric Id and project employee.EmployeeId (display ID like "CISLL0098").
            var data = from record in records
                       join employee in DbContext.Employee on record.EmployeeId equals employee.Id.ToString() into employeeGroup
                       from employee in employeeGroup.DefaultIfEmpty()
                       join company in DbContext.Company on record.CompanyId equals company.Id into companyGroup
                       from company in companyGroup.DefaultIfEmpty()
                       select new CertificateGenerationRecord
                       {
                           Id = record.Id,
                           CompanyId = record.CompanyId,
                           EmployeeId = record.EmployeeId,
                           EmployeeCode = employee != null ? (employee.EmployeeId ?? string.Empty) : string.Empty,
                           TemplateName = record.TemplateName ?? string.Empty,
                           CertificateType = (record.TemplateName ?? "").StartsWith("ReleivingLetter") ? "Relieving" : "Experience",
                           GeneratedFileName = record.GeneratedFileName ?? string.Empty,
                           GeneratedOn = record.GeneratedOn,
                           GeneratedBy = record.GeneratedBy ?? string.Empty,
                           EmployeeName = employee != null ? (employee.EmployeeName ?? string.Empty) : string.Empty,
                           CompanyCode = company != null ? (company.CompanyCode ?? string.Empty) : string.Empty
                       };

            return data.OrderByDescending(r => r.Id);
        }
    }
}
