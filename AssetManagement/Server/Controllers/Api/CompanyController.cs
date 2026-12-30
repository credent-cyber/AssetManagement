using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// A second door onto the same CompanyRepository methods that AppController's Company region
    /// serves. The split is deliberate on the read side and was an oversight on the write side:
    /// the reads are reference data and stay open to any signed-in user, while the three writes
    /// now carry the same company.manage gate their AppController twins have always carried.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class CompanyController : ControllerBase
    {
        private readonly ICompanyRepository _companyRepository;
        public CompanyController(ICompanyRepository companyRepository)
        {
            _companyRepository = companyRepository;
        }

        // Companies are reference data here — every employee, asset and allocation form has a
        // company selector — so reading the list needs a login and nothing more. Deliberately no
        // permission on the three reads: among the seeded roles only Asset Manager and Admin hold
        // company.view, so gating them would empty the company selector for HR, Managers and every
        // employee. This mirrors AppController's Company region, which states the same rule.
        [HttpGet("{id}")]
        public async Task<Company> GetCompanyById(int id) => await _companyRepository.GetCompanyByIdAsync(id);

        [HttpGet("all-Company")]
        public async Task<IEnumerable<Company>> GetAllCompany() => await _companyRepository.GetAllCompanyAsync();

        // The writes are a different question from the reads. UpsertCompanyAsync does a full row
        // Update on an existing Id — CompanyCode included, which is the key Employee, Asset and
        // Allocation are grouped by — and UpsertSubOfficeAsync deletes every sub-office of the
        // named company that is absent from the posted list. Nothing here is scoped: a Company
        // carries no employee column, so there is no ScopedQuery filter to apply; the permission
        // is the whole of the check.
        [HttpPost("UpsertCompany")]
        [RequiresPermission(Permissions.Companies.Manage)]
        public async Task<ApiResponse<Company>> UpsertCompany(Company data) => await _companyRepository.UpsertCompanyAsync(data);

        [HttpPost("DeleteCompany")]
        [RequiresPermission(Permissions.Companies.Manage)]
        public async Task<(bool, string)> DeleteCompanyById(Company data) => await _companyRepository.DeleteCompanyByIdAsync(data);

        [HttpPost("UpsertSubOffice")]
        [RequiresPermission(Permissions.Companies.Manage)]
        public async Task<List<SubOffice>> UpsertSubOffice(List<SubOffice> data) => await _companyRepository.UpsertSubOfficeAsync(data);

        // The third of those reads, sitting below the writes only because that is where it was
        // written. The same rule as the two above governs it: sub-offices are reference data for
        // the company selector, so a login is the whole gate and adding company.view here would
        // empty that selector for HR, Managers and every employee.
        [HttpGet("SubOffice-by-id/{id}")]
        public async Task<IEnumerable<SubOffice>> GetSubOfficeById(int id) => await _companyRepository.GetSubOfficeByIdAsync(id);
    }
}
