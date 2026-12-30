using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Repositories
{
    public class EmployeeRepository : BaseRepository, IEmployeeRepository
    {
        private readonly AppDbContext _context;
        private readonly AuthDbContext? _authContext;

        public EmployeeRepository(ILogger<EmployeeRepository> logger, AppDbContext context, AuthDbContext? authContext = null) : base(logger)
        {
            _context = context;
            _authContext = authContext;
        }

        public async Task<Employee> GetEmployeeByIdAsync(int id)
        {
            return await _context.Employee
                .AsNoTracking()
                .Include(e => e.EmployeeEducationDetailsList)
                .FirstOrDefaultAsync(e => e.Id == id);
        }

        public async Task<PagedResult<Employee>> GetEmployeesAsync(
            int page, int pageSize, IReadOnlyCollection<int>? restrictTo = null)
        {
            var query = _context.Employee.AsNoTracking();

            if (restrictTo is not null)
            {
                // A List is what EF turns into IN (...); the caller's collection may be anything.
                var ids = restrictTo as List<int> ?? restrictTo.ToList();
                query = query.Where(e => ids.Contains(e.Id));
            }

            var total = await query.CountAsync();
            var items = await query
                .OrderBy(e => e.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            return new PagedResult<Employee>
            {
                Items = items,
                TotalCount = total,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task<ApiResponse<Employee>> UpsertEmployeeAsync(Employee data)
        {
            var result = new ApiResponse<Employee>();
            try
            {
                if (data is null)
                {
                    result.IsSuccess = false;
                    result.Message = "Invalid employee data.";
                    return result;
                }

                data.EmployeeId = data.EmployeeId?.Trim() ?? string.Empty;
                data.CompanyCode = data.CompanyCode?.Trim();

                if (string.IsNullOrWhiteSpace(data.EmployeeId))
                {
                    result.IsSuccess = false;
                    result.Message = "Employee ID is required.";
                    return result;
                }

                // (CompanyCode, EmployeeId) is unique in the database. Checking it here is what
                // makes editing an Employee ID usable: without it a clash comes back as
                // DbUpdateException's fixed "see the inner exception" sentence, which tells the
                // person at the screen neither which field was wrong nor who already has the value.
                var clash = await FindEmployeeIdClashAsync(data);
                if (clash != null)
                {
                    result.IsSuccess = false;
                    result.Message = clash;
                    return result;
                }

                if (data.Id > 0)
                {
                    // This request has very likely already read an Employee through this same
                    // scoped context — CurrentEmployeeAccessor resolves the caller's own record on
                    // every scoped endpoint. Update() refuses a second instance of a key that is
                    // already tracked, so drop the tracked copy first; the posted graph is the one
                    // being written. See TrackedEntityExtensions.
                    _context.DetachTrackedGraph(data);

                    // Structured education is a fixed child set. Update() on a disconnected
                    // graph does not delete removed rows, so sync it explicitly: detach the
                    // collection from the graph, then delete-then-add. A null list means the
                    // caller isn't touching education (e.g. a status-only update) — leave it.
                    var incomingEducation = data.EmployeeEducationDetailsList;
                    data.EmployeeEducationDetailsList = null;

                    _context.Employee.Update(data);

                    if (incomingEducation != null)
                    {
                        var existingEducation = await _context.EmployeeEducationDetail
                            .Where(e => e.EmployeeId == data.Id)
                            .ToListAsync();
                        _context.EmployeeEducationDetail.RemoveRange(existingEducation);

                        foreach (var edu in incomingEducation)
                        {
                            edu.Id = 0;
                            edu.EmployeeId = data.Id;
                            _context.EmployeeEducationDetail.Add(edu);
                        }
                    }

                    result.Message = "Data Successfully Updated";
                }
                else
                {
                    // New employee: education children ride along the graph and get their
                    // FK set automatically once the employee Id is generated.
                    _context.Employee.Add(data);
                    result.Message = "Data Successfully Added";
                }
                await _context.SaveChangesAsync();
                result.Result = data;
                result.IsSuccess = true;
            }
            catch (System.Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Explain();
            }
            return result;
        }

        /// <summary>
        /// The employee already holding <paramref name="data"/>'s Employee ID in the same company,
        /// described, or null when the ID is free. Excludes the row being saved, so re-saving an
        /// employee without touching their ID is never a clash.
        /// </summary>
        private async Task<string?> FindEmployeeIdClashAsync(Employee data)
        {
            if (string.IsNullOrWhiteSpace(data.EmployeeId) || string.IsNullOrWhiteSpace(data.CompanyCode))
                return null;

            // Lower-cased on both sides: MySQL's default collation ignores case and SQLite's does
            // not, and "cis0001" must clash with "CIS0001" under either.
            var employeeId = data.EmployeeId.ToLower();
            var companyCode = data.CompanyCode.ToLower();
            var id = data.Id;

            var hit = await _context.Employee.AsNoTracking()
                .Where(e => e.Id != id
                            && e.CompanyCode != null
                            && e.CompanyCode.ToLower() == companyCode
                            && e.EmployeeId.ToLower() == employeeId)
                .Select(e => new { e.EmployeeName, e.Status })
                .FirstOrDefaultAsync();

            return hit is null
                ? null
                : $"Employee ID '{data.EmployeeId}' is already used in {data.CompanyCode} by {hit.EmployeeName} ({hit.Status}). Please choose a different Employee ID.";
        }

        public async Task<(bool, string)> DeleteEmployeeByIdAsync(int id)
        {
            var existing = await _context.Employee.FindAsync(id);
            if (existing == null)
                return (false, "Employee not found.");

            // Allocation cascades on this delete. Without the check the row went quietly, taking
            // the allocations with it — and leaving each of those assets stuck at Allocated with
            // nobody holding them, which is a state nothing in the application can get out of:
            // the asset cannot be re-allocated, and DeleteAssetById refuses it as "allocated".
            var held = await _context.Allocation.AsNoTracking()
                .Where(a => a.EmployeeId == id)
                .Select(a => a.AssetId)
                .ToListAsync();

            if (held.Count > 0)
            {
                var assets = await _context.Asset.AsNoTracking()
                    .Where(a => held.Contains(a.Id))
                    .Select(a => a.SerialNumber)
                    .ToListAsync();

                var named = assets.Count == 0 ? string.Empty : $" ({string.Join(", ", assets)})";
                return (false, $"{existing.EmployeeName} still holds {held.Count} asset(s){named}. Return them before deleting the employee.");
            }

            // Deactivate corresponding login accounts (ApplicationUser) in AuthDbContext before removing the employee
            if (_authContext != null)
            {
                var emailsToMatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(existing.EmailId)) emailsToMatch.Add(existing.EmailId.Trim());
                if (!string.IsNullOrWhiteSpace(existing.ExternalEmailId)) emailsToMatch.Add(existing.ExternalEmailId.Trim());
                if (!string.IsNullOrWhiteSpace(existing.EmployeeId)) emailsToMatch.Add(existing.EmployeeId.Trim());

                if (emailsToMatch.Count > 0)
                {
                    var matchingUsers = await _authContext.Users
                        .Where(u => (u.Email != null && emailsToMatch.Contains(u.Email)) ||
                                    (u.UserName != null && emailsToMatch.Contains(u.UserName)))
                        .ToListAsync();

                    foreach (var user in matchingUsers)
                    {
                        user.IsActive = false;
                        user.AllowSsoLogin = false;
                    }

                    if (matchingUsers.Count > 0)
                    {
                        await _authContext.SaveChangesAsync();
                        Logger.LogInformation("Deactivated {Count} ApplicationUser account(s) matching deleted employee {EmployeeName} ({EmployeeId}).",
                            matchingUsers.Count, existing.EmployeeName, existing.EmployeeId);
                    }
                }
            }

            _context.Employee.Remove(existing);

            // The company's employee count is what stands between a company and deletion. Adding an
            // employee raises it; this is the other half, without which a company whose every
            // employee has been deleted can never itself be deleted.
            var company = await _context.Company.FirstOrDefaultAsync(c => c.CompanyCode == existing.CompanyCode);
            if (company != null)
                company.EmployeeEngazedCount = System.Math.Max(0, company.EmployeeEngazedCount - 1);

            try
            {
                await _context.SaveChangesAsync();
                return (true, "Employee deleted successfully");
            }
            catch (System.Exception ex)
            {
                return (false, ex.Explain());
            }
        }

        public async Task<int> AutoPromoteProbationAsync(int probationMonths)
        {
            if (probationMonths < 1) return 0;

            var cutoff = DateTime.Today.AddMonths(-probationMonths);
            var candidates = await _context.Employee
                .Where(e => e.Status == EmployeeStatus.Probation && e.DateOfJoin <= cutoff)
                .ToListAsync();

            if (candidates.Count == 0) return 0;

            foreach (var emp in candidates)
                emp.Status = EmployeeStatus.Permanent;

            await _context.SaveChangesAsync();
            return candidates.Count;
        }
    }
}
