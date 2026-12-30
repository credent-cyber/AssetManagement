using System.Collections.Generic;
using System.Threading.Tasks;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;

namespace AssetManagement.Repositories
{
    public interface IEmployeeRepository
    {
        Task<Employee> GetEmployeeByIdAsync(int id);

        /// <param name="restrictTo">
        /// The employee ids the caller's permission scope reaches, or null for no restriction.
        /// Applied before paging, so page 2 of a scoped list is the second page of what the caller
        /// may see rather than the second page of everyone with the others blanked out.
        /// </param>
        Task<PagedResult<Employee>> GetEmployeesAsync(
            int page, int pageSize, IReadOnlyCollection<int>? restrictTo = null);
        Task<ApiResponse<Employee>> UpsertEmployeeAsync(Employee data);
        Task<(bool, string)> DeleteEmployeeByIdAsync(int id);

        /// <summary>
        /// Auto-promotes employees from Probation to Permanent if their join date
        /// is older than the specified number of months. Returns the count of updated rows.
        /// </summary>
        Task<int> AutoPromoteProbationAsync(int probationMonths);
    }
}
