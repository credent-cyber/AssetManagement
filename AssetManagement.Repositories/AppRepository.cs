using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Dashboard;
using AssetManagement.Dto.Models;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Internal;
using Microsoft.Extensions.Logging;
using System.Collections.Immutable;
using System.ComponentModel.Design;
using System.Linq.Expressions;
using System.Threading.Tasks.Dataflow;
using static System.Formats.Asn1.AsnWriter;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace AssetManagement.Repositories
{
    public class AppRepository : BaseRepository, IAppRepository
    {
        public AppDbContext AppDbCxt { get; set; }

        public AppRepository(ILogger<AppRepository> logger, AppDbContext appContext) : base(logger)
        {
            AppDbCxt = appContext;
        }

        #region Update User Profile Images
        public async Task<ApiResponse<UserProfilePicUpld>> UpsertProfilePic(UserProfilePicUpld data)
        {
            var result = new ApiResponse<UserProfilePicUpld>();



            try
            {
                var profilepicList = await AppDbCxt.UserProfilePicUpld.Where(o => o.Email == data.Email).FirstOrDefaultAsync();

                if (data == null)
                {
                    result.IsSuccess = true;
                    result.Message = "Invalid ProfilePic data!";
                    return result;
                }

                if (profilepicList != null)
                {
                    if (data.ProfileImage != null && data.ProfileImage.Length > 0)
                    {
                        profilepicList.ProfileImage = data.ProfileImage;

                    }

                    if (data.BackgroundImage != null && data.BackgroundImage.Length > 0)
                    {
                        profilepicList.BackgroundImage = data.BackgroundImage;

                    }

                    AppDbCxt.Update(profilepicList);
                    result.Message = "ProfilePic Successfully Updated.";
                }
                else
                {

                    AppDbCxt.UserProfilePicUpld.Add(data);
                    result.Message = "ProfilePic Successfully Inserted.";
                }

                AppDbCxt.SaveChanges();
                result.IsSuccess = true;
                result.Result = data;
                return result;
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
                return result;
            }
        }

        public async Task<UserProfilePicUpld> GetProfilePicByEmail(string userEmail)
        {
            UserProfilePicUpld result = null;

#pragma warning disable CS8600
            result = AppDbCxt.UserProfilePicUpld.FirstOrDefault(o => o.Email == userEmail);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            if (result == null)
            {
                result = new UserProfilePicUpld
                {
                    Email = userEmail,
                    ProfileImage = Array.Empty<byte>(),
                    BackgroundImage = Array.Empty<byte>()
                };
            }

            return await Task.FromResult(result);
        }

        public async Task<ApiResponse<UserProfilePicUpld>> DeleteProfBgPic(UserProfilePicUpld userProfilePicUpld)
        {
            var result = new ApiResponse<UserProfilePicUpld>();
            try
            {
                var existing = AppDbCxt.UserProfilePicUpld.First(x => x.Email == userProfilePicUpld.Email);
                result.Result = existing;

                if (existing == null)
                {
                    result.IsSuccess = true;
                    result.Message = "Product Category not found!";
                    return result;
                }
                if (userProfilePicUpld.removePp == true)
                {
                    existing.ProfileImage = null;
                    AppDbCxt.Update(existing);
                }
                else
                {
                    existing.BackgroundImage = null;
                    AppDbCxt.Update(existing);
                }

                await AppDbCxt.SaveChangesAsync();
                result.IsSuccess = true;
                result.Message = "Successfully Deleted!";
                return result;
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
                return result;
            }
        }

        #endregion

        #region Company
        public async Task<Company> GetCompanyById(int id)
        {
            Company result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = AppDbCxt.Company.FirstOrDefault(o => o.Id == id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            return result;
        }

        public async Task<IEnumerable<Company>> GetAllCompany()
        {
            IEnumerable<Company> result;

            result = await AppDbCxt.Company.ToListAsync();

            return result;
        }
        public async Task<ApiResponse<Company>> UpsertCompanyAsync(Company data)
        {
            var result = new ApiResponse<Company>();

            try
            {

                // The checks below used to run only when adding a company, so an edit could put a
                // second company on the same code, PAN, GST, TAN or incorporation number in
                // silence. The company code especially: employees, assets and allocations are all
                // keyed by it, so two companies sharing one silently merges their records.
                var companies = await AppDbCxt.Company.AsNoTracking()
                    .Where(o => o.Id != data.Id)
                    .ToListAsync();

                bool Taken(string? mine, Func<Company, string?> theirs) =>
                    !string.IsNullOrWhiteSpace(mine)
                    && companies.Any(o => !string.IsNullOrWhiteSpace(theirs(o))
                                          && string.Equals(theirs(o)!.Trim(), mine.Trim(), StringComparison.OrdinalIgnoreCase));

                if (Taken(data.CompanyCode, o => o.CompanyCode))
                {
                    result.IsSuccess = false;
                    result.Message = $"Duplicate company code: {data.CompanyCode}";
                    return result;
                }
                if (Taken(data.PanNumber, o => o.PanNumber))
                {
                    result.IsSuccess = false;
                    result.Message = "Duplicate PAN Number found!";
                    return result;
                }
                if (Taken(data.GSTNNumber, o => o.GSTNNumber))
                {
                    result.IsSuccess = false;
                    result.Message = "Duplicate GST Number found!";
                    return result;
                }
                if (Taken(data.TANNumber, o => o.TANNumber))
                {
                    result.IsSuccess = false;
                    result.Message = "Duplicate TAN Number found!";
                    return result;
                }
                if (Taken(data.IncorporationNumber, o => o.IncorporationNumber))
                {
                    result.IsSuccess = false;
                    result.Message = "Duplicate Incorporation Number found!";
                    return result;
                }

                if (data.Id > 0)
                {
                    // Anything already read through this scoped context is still tracked, and
                    // Update() rejects a second instance of a tracked key.
                    AppDbCxt.DetachTrackedGraph(data);
                    AppDbCxt.Company.Update(data);
                }
                else
                {
                    AppDbCxt.Company.Add(data);
                }

                await AppDbCxt.SaveChangesAsync();

                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Explain();
            }

            return result;
        }


        public async Task<(bool, string)> DeleteCompanyById(Company data)
        {
            Company result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = await AppDbCxt.Company.FindAsync(data.Id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            if (result == null)
                return (false, "Company not found.");

            // Counted from the rows themselves rather than read off Company's stored counters.
            // Those counters are maintained by hand at every add and delete, they have been wrong
            // in both directions (employee deletion decremented the asset counter for a long
            // while), and being wrong here does not mean a wrong number on a screen — it means a
            // company that cannot be deleted however empty it is, or one that can be deleted with
            // records still pointing at it.
            var employees = await AppDbCxt.Employee.AsNoTracking()
                .CountAsync(e => e.CompanyCode == result.CompanyCode);
            var assets = await AppDbCxt.Asset.AsNoTracking()
                .CountAsync(a => a.CompanyCode == result.CompanyCode);

            if (employees > 0 && assets > 0)
                return (false, $"{result.Name} can't be deleted: it still has {employees} employee(s) and {assets} asset(s).");
            if (assets > 0)
                return (false, $"{result.Name} can't be deleted: it still has {assets} asset(s).");
            if (employees > 0)
                return (false, $"{result.Name} can't be deleted: it still has {employees} employee(s).");

            AppDbCxt.Company.Remove(result);
            try
            {
                await AppDbCxt.SaveChangesAsync();
                return (true, "Company deleted successfully.");
            }
            catch (Exception ex)
            {
                return (false, ex.Explain());
            }
        }

        public async Task<List<SubOffice>> UpsertSubOffice(List<SubOffice> dtos)
        {
            if (dtos == null || !dtos.Any())
            {
                throw new ArgumentNullException(nameof(dtos), "Invalid SubOffice data");
            }
            var results = dtos;

            var existingQuestions = AppDbCxt.SubOffice.Include(tq => tq.Zoffice)
              .Where(tq => tq.CompanyId == dtos.First().CompanyId).ToList();
            foreach (var existingQuestion in existingQuestions)
            {
                if (!dtos.Any(dto => dto.Id == existingQuestion.Id))
                {
                    AppDbCxt.SubOffice.Remove(existingQuestion);
                }
            }
            foreach (var dto in dtos)
            {
                if (dto.Id > 0)
                {
                    var existingSubOffice = await AppDbCxt.SubOffice.Include(tq => tq.Zoffice)
                                            .FirstOrDefaultAsync(tq => tq.Id == dto.Id);
                    if (existingSubOffice == null)
                    {
                        throw new ArgumentException($"No SubOffice found with ID {dto.Id}", nameof(dtos));
                    }

                    existingSubOffice.CompanyId = dto.CompanyId;
                    existingSubOffice.Number = dto.Number;
                    existingSubOffice.subName = dto.subName;
                    existingSubOffice.subAddress = dto.subAddress;
                    existingSubOffice.subCont = dto.subCont;
                    existingSubOffice.subContPerson = dto.subContPerson;
                    existingSubOffice.SubOficeZone = dto.SubOficeZone;

                    foreach (var answer in existingSubOffice.Zoffice.ToList())
                    {
                        if (!dto.Zoffice.Any(a => a.Id == answer.Id))
                        {
                            AppDbCxt.Zoffice.Remove(answer);
                        }
                    }

                    foreach (var ZofficeDto in dto.Zoffice)
                    {
                        var existingZonalOffice = existingSubOffice.Zoffice
                                                .FirstOrDefault(a => a.Id == ZofficeDto.Id);
                        if (existingZonalOffice == null)
                        {
                            var newAnswer = new Zoffice
                            {
                                SubOfficeId = existingSubOffice.Id,
                                Number = ZofficeDto.Number,
                                zoName = ZofficeDto.zoName,
                                zoAddress = ZofficeDto.zoAddress,
                                zoCont = ZofficeDto.zoCont,
                                zoContPerson = ZofficeDto.zoContPerson
                            };
                            AppDbCxt.Zoffice.Add(newAnswer);
                        }
                        else
                        {
                            existingZonalOffice.Number = ZofficeDto.Number;
                            existingZonalOffice.zoName = ZofficeDto.zoName;
                            existingZonalOffice.zoAddress = ZofficeDto.zoAddress;
                            existingZonalOffice.zoCont = ZofficeDto.zoCont;
                            existingZonalOffice.zoContPerson = ZofficeDto.zoContPerson;
                        }
                    }
                }
                else
                {
                    var newSubOffice = new SubOffice
                    {
                        CompanyId = dto.CompanyId,
                        Number = dto.Number,
                        subName = dto.subName,
                        subAddress = dto.subAddress,
                        subCont = dto.subCont,
                        subContPerson = dto.subContPerson,
                        SubOficeZone = dto.SubOficeZone
                    };
                    AppDbCxt.SubOffice.Add(newSubOffice);
                    await AppDbCxt.SaveChangesAsync();

                    foreach (var ZofficeDto in dto.Zoffice)
                    {
                        var newZoffice = new Zoffice
                        {


                            SubOfficeId = newSubOffice.Id,
                            Number = ZofficeDto.Number,
                            zoName = ZofficeDto.zoName,
                            zoAddress = ZofficeDto.zoAddress,
                            zoCont = ZofficeDto.zoCont,
                            zoContPerson = ZofficeDto.zoContPerson
                        };
                        AppDbCxt.Zoffice.Add(newZoffice);
                    }
                }
                try
                {
                    await AppDbCxt.SaveChangesAsync();
                }
                catch (Exception ex)
                {
                    throw ex;
                }
            }

            return results;
        }

        public async Task<IEnumerable<SubOffice>> GetSubOfficeById(int id)
        {
            IEnumerable<SubOffice> result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = AppDbCxt.SubOffice.Where(o => o.CompanyId == id).Include(o => o.Zoffice).OrderBy(o => o.Number);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            return result;
        }
        #endregion

        #region ZoneArea
        public async Task<ZoneArea> GetZoneAreaById(int id)
        {
            ZoneArea result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = AppDbCxt.ZoneArea.FirstOrDefault(o => o.Id == id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            return result;
        }

        public async Task<IEnumerable<ZoneArea>> GetAllZoneArea()
        {
            IEnumerable<ZoneArea> result = null;

            result = AppDbCxt.ZoneArea.ToList();
            return result;
        }
        public async Task<List<ZoneArea>> UpsertZoneArea(List<ZoneArea> data)
        {
            List<ZoneArea> result = null;

            if (data.Count() == 0)
                return result;

            foreach (ZoneArea area in data)
            {
                var existing = await AppDbCxt.ZoneArea.FirstOrDefaultAsync(c => c.ZoneName.ToUpper() == area.ZoneName.ToUpper());
                if (existing != null)
                {
                    continue;
                }
                AppDbCxt.ZoneArea.Add(area);
            }

            AppDbCxt.SaveChanges();

            return data;
        }
        #endregion

        #region Employee
        public async Task<Employee> GetEmployeeById(int id)
        {
            try
            {
                Employee result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
                result = await AppDbCxt.Employee
                        .FirstOrDefaultAsync(o => o.Id == id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

                return result;
            }
            catch (Exception ex)
            {
                return null;
            }
        } 
        public async Task<EmployeeOnboardingDto> UpsertConfirmOnboardingAsync(OnBoardingConfirmationDto data)
        {
            try
            {
                if (data == null || data.Id <= 0)
                    return null;

                var result = await AppDbCxt.EmployeeOnboarding
                    .FirstOrDefaultAsync(o => o.Id == data.Id);

                if (result != null)
                {
                    // Update fields only if provided
                    result.Joinstatus = string.IsNullOrWhiteSpace(data.JoinStatus) ? result.Joinstatus : data.JoinStatus;
                    result.TempDateOfJoin = data.TempDateOfJoin == DateTime.MinValue ? result.TempDateOfJoin : data.TempDateOfJoin;
                    result.Reason = string.IsNullOrWhiteSpace(data.Reason) ? result.Reason : data.Reason;

                    AppDbCxt.EmployeeOnboarding.Update(result); // Explicit update
                    await AppDbCxt.SaveChangesAsync(); // Persist changes
                }

                return result;
            }
            catch (Exception ex)
            {
                // Optionally log the error
                // _logger.LogError(ex, "Failed to update onboarding for Id: {Id}", data?.Id);
                return null;
            }
        }


        public async Task<IEnumerable<EmployeeInsurance>> GetEmployeeInsuranceById(int id)
        {
            try
            {
                IEnumerable<EmployeeInsurance> result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
                result = await AppDbCxt.EmployeeInsurance
                        .Where(o => o.EmployeeId == id).ToListAsync();
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

                return result;
            }
            catch (Exception ex)
            {
                return null;
            }
        }
        public async Task<IEnumerable<Employee>> GetAllEmployee()
        {
            try
            {
                var employees = await AppDbCxt.Employee.ToListAsync();
                return employees;
            }
            catch (Exception ex)
            {
                Logger.LogCritical(ex, "Error occurred while retrieving employees.");
                return null;
            }
        }

        /// <summary>
        /// Returns a user-facing error message if an existing NON-resigned employee
        /// conflicts with the incoming <paramref name="data"/> on a unique field
        /// (Email, External Email, Mobile, Aadhaar, or Employee ID within company).
        /// Returns null if no conflict — i.e. either no match exists or every matching
        /// record is Resigned (which means this is a rejoin and we allow the insert).
        /// </summary>
        private async Task<string?> FindDuplicateActiveEmployeeAsync(Employee data)
        {
            // Normalize — empty strings shouldn't match empty strings in the DB
            string? email = string.IsNullOrWhiteSpace(data.EmailId) ? null : data.EmailId.Trim();
            string? extEmail = string.IsNullOrWhiteSpace(data.ExternalEmailId) ? null : data.ExternalEmailId.Trim();
            string? mobile = string.IsNullOrWhiteSpace(data.MobileNumber) ? null : data.MobileNumber.Trim();
            string? aadhaar = string.IsNullOrWhiteSpace(data.AadhaarNumber) ? null : data.AadhaarNumber.Trim();
            string? empId = string.IsNullOrWhiteSpace(data.EmployeeId) ? null : data.EmployeeId.Trim();
            string? company = string.IsNullOrWhiteSpace(data.CompanyCode) ? null : data.CompanyCode.Trim();

            // Pull just the rows that could possibly collide — keep it small.
            var candidates = await AppDbCxt.Employee
                .AsNoTracking()
                .Where(e =>
                    (email != null && e.EmailId == email) ||
                    (extEmail != null && e.ExternalEmailId == extEmail) ||
                    (mobile != null && e.MobileNumber == mobile) ||
                    (aadhaar != null && e.AadhaarNumber == aadhaar) ||
                    (empId != null && company != null && e.EmployeeId == empId && e.CompanyCode == company))
                .ToListAsync();

            // Walk each field and report the first active-employee conflict.
            Employee? Conflict(Func<Employee, bool> match)
                => candidates.FirstOrDefault(e => match(e) && e.Status != EmployeeStatus.Resigned);

            if (email != null)
            {
                var hit = Conflict(e => e.EmailId == email);
                if (hit != null)
                    return $"An active employee with email '{email}' already exists ({hit.EmployeeName}, {hit.Status}). If this person is rejoining, please first mark the existing record as Resigned.";
            }

            if (extEmail != null)
            {
                var hit = Conflict(e => e.ExternalEmailId == extEmail);
                if (hit != null)
                    return $"An active employee with external email '{extEmail}' already exists ({hit.EmployeeName}, {hit.Status}). If this person is rejoining, please first mark the existing record as Resigned.";
            }

            if (mobile != null)
            {
                var hit = Conflict(e => e.MobileNumber == mobile);
                if (hit != null)
                    return $"An active employee with mobile number '{mobile}' already exists ({hit.EmployeeName}, {hit.Status}). If this person is rejoining, please first mark the existing record as Resigned.";
            }

            if (aadhaar != null)
            {
                var hit = Conflict(e => e.AadhaarNumber == aadhaar);
                if (hit != null)
                    return $"An active employee with Aadhaar '{aadhaar}' already exists ({hit.EmployeeName}, {hit.Status}). If this person is rejoining, please first mark the existing record as Resigned.";
            }

            if (empId != null && company != null)
            {
                var hit = Conflict(e => e.EmployeeId == empId && e.CompanyCode == company);
                if (hit != null)
                    return $"Employee ID '{empId}' is already used by an active employee in {company} ({hit.EmployeeName}, {hit.Status}). Please choose a different Employee ID.";
            }

            return null;
        }

        /// <summary>
        /// Server-authoritative, collision-free Employee ID generation. The client computes a
        /// suggested ID from a list captured when the page opened, which can be stale and
        /// produce duplicates under concurrent/parallel creation (or if another user added
        /// employees meanwhile). This recomputes from LIVE data and guarantees the returned ID
        /// is not already used by ANY employee in the same company. A non-empty
        /// <paramref name="desired"/> ID is honored only when it is still free.
        /// </summary>
        private async Task<string> GenerateUniqueEmployeeIdAsync(string companyCode, EmployeeStatus status, string desired)
        {
            companyCode = (companyCode ?? string.Empty).Trim();

            var company = await AppDbCxt.Company.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CompanyCode == companyCode);
            var ecode = string.IsNullOrWhiteSpace(company?.EmployeeIdPrefix) ? companyCode : company.EmployeeIdPrefix;
            var prefix = status == EmployeeStatus.Consultant ? $"{ecode}-CONS" : ecode;

            // Every ID already used in this company — compared against ALL employees (including
            // Resigned) so a number is never reused.
            var existingIds = await AppDbCxt.Employee.AsNoTracking()
                .Where(e => e.CompanyCode == companyCode)
                .Select(e => e.EmployeeId)
                .ToListAsync();

            var taken = new HashSet<string>(
                existingIds.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()),
                StringComparer.OrdinalIgnoreCase);

            // Keep an explicitly supplied ID only when it is still free.
            desired = desired?.Trim();
            if (!string.IsNullOrWhiteSpace(desired) && !taken.Contains(desired))
                return desired;

            // Highest trailing number currently used for this prefix/status.
            int maxNo = existingIds
                .Where(id => !string.IsNullOrWhiteSpace(id) &&
                             (status == EmployeeStatus.Consultant
                                 ? id.StartsWith($"{ecode}-CONS", StringComparison.OrdinalIgnoreCase)
                                 : id.StartsWith(ecode, StringComparison.OrdinalIgnoreCase) && !id.Contains("CONS", StringComparison.OrdinalIgnoreCase)))
                .Select(id =>
                {
                    var m = System.Text.RegularExpressions.Regex.Match(id, @"(\d+)$");
                    return m.Success && int.TryParse(m.Value, out var n) ? n : 0;
                })
                .DefaultIfEmpty(0)
                .Max();

            // Increment until we land on a value that isn't already taken.
            string candidate;
            do
            {
                maxNo++;
                candidate = $"{prefix}{maxNo:D4}";
            }
            while (taken.Contains(candidate));

            return candidate;
        }

        /// <summary>
        /// The employee already holding <paramref name="data"/>'s Employee ID in the same company,
        /// described, or null when the ID is free. Excludes the row being saved.
        ///
        /// Unlike <see cref="FindDuplicateActiveEmployeeAsync"/> this counts Resigned employees:
        /// the unique index does, so a rejoining employee cannot be handed the ID of the record
        /// they left behind however sensible that would read.
        /// </summary>
        private async Task<string?> FindEmployeeIdClashAsync(Employee data)
        {
            if (string.IsNullOrWhiteSpace(data.EmployeeId) || string.IsNullOrWhiteSpace(data.CompanyCode))
                return null;

            // Lower-cased on both sides: MySQL's default collation ignores case and SQLite's does not.
            var employeeId = data.EmployeeId.ToLower();
            var companyCode = data.CompanyCode.ToLower();
            var id = data.Id;

            var hit = await AppDbCxt.Employee.AsNoTracking()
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

        public async Task<ApiResponse<Employee>> UpsertEmployeeAsync(Employee data)
        {
            var result = new ApiResponse<Employee>();
            try
            {
                if (data == null)
                {
                    result.IsSuccess = false;
                    result.Message = "Invalid employee data.";
                    return result;
                }

                data.EmployeeId = data.EmployeeId?.Trim() ?? string.Empty;
                data.CompanyCode = data.CompanyCode?.Trim();

                if (data.Id > 0)
                {
                    // The update branch writes an Employee ID straight through, and
                    // (CompanyCode, EmployeeId) is unique in the database. Only the insert branch
                    // below used to check for a clash, so editing an ID onto a taken value failed
                    // with DbUpdateException's contentless message instead of saying who has it.
                    var clash = await FindEmployeeIdClashAsync(data);
                    if (clash != null)
                    {
                        result.IsSuccess = false;
                        result.Message = clash;
                        return result;
                    }

                    // Whatever this request already read through the same scoped context — the
                    // caller's own employee record above all — is still tracked, and Update()
                    // rejects a second instance of a tracked key.
                    AppDbCxt.DetachTrackedGraph(data);

                    // Remove existing EmployeeInsurance records for the employee
                    var existingInsurances = AppDbCxt.EmployeeInsurance
                        .Where(ei => ei.EmployeeId == data.Id)
                        .ToList();

                    if (existingInsurances.Any())
                    {
                        AppDbCxt.EmployeeInsurance.RemoveRange(existingInsurances);
                        await AppDbCxt.SaveChangesAsync(); // Save changes to remove existing records
                    }

                    // Clear primary key values for new EmployeeInsurance entries
                    if (data.EmployeeInsurance != null)
                    {
                        foreach (var insurance in data.EmployeeInsurance)
                        {
                            insurance.Id = 0; // Resetting the Id to ensure it gets a new value
                            insurance.EmployeeId = data.Id;
                        }

                        // Add the updated EmployeeInsurance records
                        AppDbCxt.EmployeeInsurance.AddRange(data.EmployeeInsurance);
                    }

                    // Update the Employee record
                    AppDbCxt.Employee.Update(data);
                    result.Message = "Data Successfully Updated";
                }
                else
                {
                    // Guarantee a unique, server-authoritative Employee ID. The client value is
                    // computed from a list captured when the page opened, so it can be stale and
                    // collide under concurrent creation. Regenerate from LIVE data whenever it is
                    // blank or already taken — this prevents duplicate Employee IDs in any case.
                    data.EmployeeId = await GenerateUniqueEmployeeIdAsync(data.CompanyCode, data.Status, data.EmployeeId);

                    // Duplicate check — skip anyone whose status is Resigned (they are
                    // allowed to rejoin). Any active/probation/permanent/temporary/consultant
                    // match blocks the insert with a clear message identifying the field.
                    var dup = await FindDuplicateActiveEmployeeAsync(data);
                    if (dup != null)
                    {
                        result.IsSuccess = false;
                        result.Message = dup;
                        return result;
                    }

                    var key = SecureToken.Generate();
                    var returnUrl = $"/emp/{key}";

                    data.ReturnUrl = returnUrl;
                    data.SecurityStamp = key;
                    AppDbCxt.Employee.Add(data);

                    Company company = await AppDbCxt.Company.Where(o => o.CompanyCode == data.CompanyCode).FirstAsync();
                    company.EmployeeEngazedCount += 1;
                    AppDbCxt.Company.Update(company);

                    var OnboardEmployee = await AppDbCxt.EmployeeOnboarding.FirstOrDefaultAsync(c => c.ExternalEmailId == data.ExternalEmailId);
                    if (OnboardEmployee != null)
                    {
                        AppDbCxt.EmployeeOnboarding.Remove(OnboardEmployee);
                    }

                    // Save the employee to generate the Id
                    await AppDbCxt.SaveChangesAsync();

                    // Now that the Id is available, set it for EmployeeInsurance
                    if (data.EmployeeInsurance != null)
                    {
                        foreach (var insurance in data.EmployeeInsurance)
                        {
                            insurance.Id = 0; // Resetting the Id to ensure it gets a new value
                            insurance.EmployeeId = data.Id; // Set the Id for new employee
                        }

                        // Add the EmployeeInsurance records
                        AppDbCxt.EmployeeInsurance.AddRange(data.EmployeeInsurance);
                    }
                    result.Message = "Data Successfully Added";
                }

                await AppDbCxt.SaveChangesAsync(); // Save all changes including new EmployeeInsurance records

                result.Result = data;
                result.IsSuccess = true;

            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Explain();
            }

            return result;
        }

        public async Task<ApiResponse<EmployeeOnboardingDto>> UpsertEmployeeOnboarding(EmployeeOnboardingDto data)
        {
            var result = new ApiResponse<EmployeeOnboardingDto>();

            try
            {
                if (data == null)
                {
                    result.IsSuccess = false;
                    result.Message = "Invalid data!";
                    return result;
                }

                if (data.Id > 0)
                {
                    // ✅ IMPORTANT: existing record fetch karo
                    var existing = await AppDbCxt.EmployeeOnboarding
                        .FirstOrDefaultAsync(x => x.Id == data.Id);

                    if (existing == null)
                    {
                        result.IsSuccess = false;
                        result.Message = "Onboarding record not found!";
                        return result;
                    }

                    // ✅ old behavior
                    existing.IsReplied = true;
                    existing.ResponceDate = IndianStandardTime.Now;

                    // ✅ (tum yaha apne normal UI fields update karo - jo bhi use hote hain)
                    existing.Name = data.Name;
                    existing.MobileNumber = data.MobileNumber;
                    existing.ReportingTo = data.ReportingTo;
                    existing.CompanyCode = data.CompanyCode;
                   // existing.Department = data.Department;
                    existing.Designation = data.Designation;
                    // ... jitne bhi fields tum UI se update karte ho, same pattern

                    // ✅ NEW 3 fields (requirement)
                    existing.ReferenceEmail = data.ReferenceEmail;   // Reference (email ya name)
                    existing.JoinedOrNot = data.JoinedOrNot;         // Yes/No
                    existing.TentativeDate = data.TentativeDate;     // Date

                    // ✅ Joined logic
                    if (data.JoinedOrNot == true && existing.JoinedDate == null)
                    {
                        existing.JoinedDate = IndianStandardTime.Now;

                        // reference confirmation workflow reset (so mail can go after 3 days)
                        existing.ReferenceConfirmed = null;
                        existing.ReferenceMailSentAt = null;

                        // employee joined => tentative blank
                        existing.TentativeDate = null;
                    }

                    AppDbCxt.EmployeeOnboarding.Update(existing);
                    await AppDbCxt.SaveChangesAsync();

                    result.Result = existing;
                    result.IsSuccess = true;
                    result.Message = "Successfully Updated!";
                    return result;
                }
                else
                {
                    // ✅ your duplicate check
                    var check = await AppDbCxt.EmployeeOnboarding
                        .FirstOrDefaultAsync(o => o.ExternalEmailId.ToLower() == data.ExternalEmailId.ToLower());

                    if (check != null)
                    {
                        result.IsSuccess = false;
                        result.Message = "Email already exist!";
                        return result;
                    }

                    var key = SecureToken.Generate();
                    var returnUrl = $"/EmployeeOnBoarding/{key}";

                    data.ReturnUrl = returnUrl;
                    data.SecurityStamp = key;
                    data.Date = IndianStandardTime.Now;

                    // ✅ NEW 3 fields already in data will be saved automatically on Add
                    // ✅ Joined logic for new record too
                    if (data.JoinedOrNot == true && data.JoinedDate == null)
                    {
                        data.JoinedDate = IndianStandardTime.Now;
                        data.ReferenceConfirmed = null;
                        data.ReferenceMailSentAt = null;
                        data.TentativeDate = null;
                    }

                    AppDbCxt.EmployeeOnboarding.Add(data);
                    await AppDbCxt.SaveChangesAsync();

                    data.ManagerMobile = AppDbCxt.Employee
                        .Where(o => o.EmailId == data.ReportingTo)
                        .Select(o => o.MobileNumber)
                        .FirstOrDefault();

                    data.CompanyName = AppDbCxt.Company
                        .Where(o => o.CompanyCode == data.CompanyCode)
                        .Select(o => o.Name)
                        .FirstOrDefault();

                    result.Result = data;
                    result.IsSuccess = true;
                    result.Message = "Successfully Added!";
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
                return result;
            }
        }
        //public async Task<ApiResponse<EmployeeOnboardingDto>> UpsertEmployeeOnboarding(EmployeeOnboardingDto data)
        // {
        //  var result = new ApiResponse<EmployeeOnboardingDto>();
        //  try
        //  {
        //     if (data.Id > 0)
        //    {
        //    data.IsReplied = true;
        //    data.ResponceDate = DateTime.Now;
        //    AppDbCxt.EmployeeOnboarding.Update(data);
        //    await AppDbCxt.SaveChangesAsync();
        //  }
        //  else
        //  {
        //     var check = await AppDbCxt.EmployeeOnboarding
        //        .FirstOrDefaultAsync(o => o.ExternalEmailId.ToLower() == data.ExternalEmailId.ToLower());
        //    if (check != null)
        //    {
        //     result.IsSuccess = false;
        //      result.Message = "Email already exist!";
        //       return result;
        //  }

        //   var timestamp = DateTime.Now;
        //  var key = $"{data.Id}-{data.ExternalEmailId}-{timestamp}".ComputeMd5Hash().ToLower();
        //   var returnUrl = $"/EmployeeOnBoarding/{key}";
        //   data.ReturnUrl = returnUrl;
        //  data.SecurityStamp = key;
        //  data.Date = DateTime.Now;
        //  AppDbCxt.EmployeeOnboarding.Add(data);
        //   await AppDbCxt.SaveChangesAsync();
        //   data.ManagerMobile = AppDbCxt.Employee.Where(o => o.EmailId == data.ReportingTo).Select(o => o.MobileNumber).FirstOrDefault();
        //  data.CompanyName = AppDbCxt.Company.Where(o => o.CompanyCode == data.CompanyCode).Select(o => o.Name).FirstOrDefault();
        //   result.Result = data;
        // }

        // }
        // catch (Exception ex)
        // {
        //    result.IsSuccess = false;
        //   result.Message = ex.Message;
        //   return result;
        // }
        //  result.Result = data;
        //   result.IsSuccess = true;
        //   result.Message = "Successfully Added!";
        //    return result;
        // }

        public async Task<ApiResponse<EmployeeOnboardingDto>> GetOnboardingDataByKey(string key)
        {
            var result = new ApiResponse<EmployeeOnboardingDto>();
            try
            {
                var data = await AppDbCxt.EmployeeOnboarding.FirstOrDefaultAsync(o => o.SecurityStamp == key);
                //var data = AppDbCxt.EmployeeOnboarding.FirstOrDefault(o => o.SecurityStamp == key && o.IsReplied == false);
                if (data == null)
                {
                    result.Message = "You have already Updated your details";
                    return result;
                }
                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }
            return result;
        }

        public class ReferenceConfirmRequest
        {
            public string Token { get; set; } = "";
            public bool Confirmed { get; set; }          // Yes = true, No = false
            public DateTime? TentativeDate { get; set; } // No pe date optional
        }

        public async Task<ApiResponse<bool>> ConfirmReference(ReferenceConfirmRequest req)
        {
            var result = new ApiResponse<bool>();

            try
            {
                var row = await AppDbCxt.EmployeeOnboarding
                    .FirstOrDefaultAsync(x => x.SecurityStamp == req.Token);

                if (row == null)
                {
                    result.IsSuccess = false;
                    result.Message = "Invalid / expired link";
                    return result;
                }

                if (req.Confirmed)
                {
                    row.ReferenceConfirmed = true;
                    row.JoinedOrNot = true;
                    row.TentativeDate = null;   // blank
                }
                else
                {
                    row.ReferenceConfirmed = false;
                    row.JoinedOrNot = false;    // No / Pending
                    if (req.TentativeDate != null)
                        row.TentativeDate = req.TentativeDate;
                }

                await AppDbCxt.SaveChangesAsync();
                result.IsSuccess = true;
                result.Result = true;
                result.Message = "Saved";
                return result;
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
                return result;
            }
        }
        public async Task<ApiResponse<EmployeeOnboardingDto>> GetOnboardingDataByID(string key)
        {
            var result = new ApiResponse<EmployeeOnboardingDto>();
            try
            {
                var data = await AppDbCxt.EmployeeOnboarding.FirstOrDefaultAsync(o => o.SecurityStamp == key);
                if (data == null)
                {
                    result.Message = "No Data Found in Database!";
                    return result;
                }
                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }
            return result;
        }
        public async Task<ApiResponse<EmployeeFilesMapping>> UpsertEmployeeFilesAsync(EmployeeFilesMapping data)
        {
            var result = new ApiResponse<EmployeeFilesMapping>();

            var existingData = await AppDbCxt.EmployeeFilesMapping.FirstOrDefaultAsync(e => e.EmployeeId == data.EmployeeId);

            if (existingData != null)
            {
                if (!string.IsNullOrEmpty(data.AadhaarFile))
                {
                    existingData.AadhaarFile = data.AadhaarFile;
                }
                if (!string.IsNullOrEmpty(data.PanFile))
                {
                    existingData.PanFile = data.PanFile;
                }
                if (!string.IsNullOrEmpty(data.BankPassbookFile))
                {
                    existingData.BankPassbookFile = data.BankPassbookFile;
                }
                if (!string.IsNullOrEmpty(data.CertificateFile))
                {
                    existingData.CertificateFile = data.CertificateFile;
                }
                if (!string.IsNullOrEmpty(data.ProfilePhotoFile))
                {
                    existingData.ProfilePhotoFile = data.ProfilePhotoFile;
                }
                if (!string.IsNullOrEmpty(data.ResumeFile))
                {
                    existingData.ResumeFile = data.ResumeFile;
                }

                // Update the database
                AppDbCxt.EmployeeFilesMapping.Update(existingData);
            }
            else
            {
                // Add new data to the database
                AppDbCxt.EmployeeFilesMapping.Add(data);
            }

            await AppDbCxt.SaveChangesAsync();
            return result;
        }


        public async Task<EmployeeFilesMapping> GetEmployeeFilesById(int id)
        {
            EmployeeFilesMapping result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = AppDbCxt.EmployeeFilesMapping.FirstOrDefault(o => o.EmployeeId == id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            return result;
        }

        public async Task<IEnumerable<EmployeeFilesMapping>> GetAllEmployeeFileMap()
        {
            try
            {
                IEnumerable<EmployeeFilesMapping> result = null;

                result = AppDbCxt.EmployeeFilesMapping.ToList();
                return result;

            }
            catch (Exception ex)
            {
                return null;
            }
        }

        public async Task<ApiResponse<List<EmployeeImport>>> UpsertImportEmployeeAsync(List<EmployeeImport> data)
        {
            var result = new ApiResponse<List<EmployeeImport>>();
            if (data.Count == 0)
            {
                result.IsSuccess = false;
                result.Message = "No data found to import!";
                return result;
            }
            var companyCodes = data.Select(o => o.CompanyCode.Trim()).Distinct().ToList();
            var missingCodes = companyCodes.Except(await AppDbCxt.Company.Select(o => o.CompanyCode).ToListAsync(), StringComparer.OrdinalIgnoreCase);
            if (missingCodes.Any())
            {
                result.IsSuccess = false;
                result.Message = $"The following company codes were not found: {string.Join(", ", missingCodes)}";
                return result;
            }
            try
            {
                foreach (var e in data)
                {
                    var existingEmployee = await AppDbCxt.Employee.FirstOrDefaultAsync(x => x.EmailId == e.EmailId && x.EmployeeId == e.EmployeeId);
                    var Companies = await AppDbCxt.Company.ToListAsync();
                    if (existingEmployee == null)
                    {
                        var companyId = Companies.Where(o => o.CompanyCode == e.CompanyCode).Select(o => o.Id).First();
                        var _company = Companies.Where(o => o.CompanyCode == e.CompanyCode).First();


                        var employee = new Employee()
                        {
                            CompanyId = companyId,
                            CompanyCode = e.CompanyCode.ToUpper(),
                            EmployeeId = e.EmployeeId,
                            EmployeeName = e.EmployeeName,
                            fatherName = e.fatherName,
                            Status = e.Status,
                            EmailId = e.EmailId,
                            MobileNumber = e.MobileNumber,
                            PermanentAddress = e.PermanentAddress,
                            PState = e.PState,
                            PCountry = e.PCountry,
                            PPin = e.PPin,
                            CurrentAddress = e.CurrentAddress,
                            CState = e.CState,
                            CCountry = e.CCountry,
                            CPin = e.CPin,
                            DateOfBirth = e.DateOfBirth,
                            AadhaarNumber = e.AadhaarNumber,
                            PANNumber = e.PANNumber,
                            UANNo = e.UANNo,
                            EmpBankName = e.EmpBankName,
                            EmpAccountName = e.EmpAccountName,
                            EmpBankAccNumber = e.EmpBankAccNumber,
                            EmpBankIfsc = e.EmpBankIfsc,
                            EmergencyContactNumber = e.EmergencyContactNumber,
                            DateOfJoin = e.DateOfJoin,
                            DateOfLeaving = e.DateOfLeaving,
                            Designation = e.Designation,
                            ReportingTo = e.ReportingTo


                        };
                        var key = SecureToken.Generate();
                        var returnUrl = $"{e.BaseUrl}/emp/{key}";
                        employee.SecurityStamp = key;
                        employee.ReturnUrl = returnUrl;
                        AppDbCxt.Employee.Add(employee);

                        _company.EmployeeEngazedCount += 1;
                        AppDbCxt.Company.Update(_company);
                    }
                    else
                    {
                        //existingEmployee.CompanyCode = e.CompanyCode;
                        //existingEmployee.NewEmployeeId = e.NewEmployeeId;
                        //existingEmployee.EmployeeName = e.EmployeeName;
                        //existingEmployee.fatherName = e.fatherName;
                        //existingEmployee.Status = e.Status;
                        //existingEmployee.MobileNumber = e.MobileNumber;
                        //existingEmployee.PermanentAddress = e.PermanentAddress;
                        //existingEmployee.PState = e.PState;
                        //existingEmployee.PCountry = e.PCountry;
                        //existingEmployee.PPin = e.PPin;
                        //existingEmployee.CurrentAddress = e.CurrentAddress;
                        //existingEmployee.CState = e.CState;
                        //existingEmployee.CCountry = e.CCountry;
                        //existingEmployee.CPin = e.CPin;
                        //existingEmployee.DateOfBirth = e.DateOfBirth;
                        //existingEmployee.AadhaarNumber = e.AadhaarNumber;
                        //existingEmployee.PANNumber = e.PANNumber;
                        //existingEmployee.UANNo = e.UANNo;
                        //existingEmployee.EmpBankName = e.EmpBankName;
                        //existingEmployee.EmpAccountName = e.EmpAccountName;
                        //existingEmployee.EmpBankAccNumber = e.EmpBankAccNumber;
                        //existingEmployee.EmpBankIfsc = e.EmpBankIfsc;
                        //existingEmployee.EmergencyContactNumber = e.EmergencyContactNumber;
                        //existingEmployee.DateOfJoin = e.DateOfJoin;
                        //existingEmployee.DateOfLeaving = e.DateOfLeaving;
                        //existingEmployee.Designation = e.Designation;
                        //existingEmployee.ReportingTo = e.ReportingTo;
                        //AppDbCxt.Employee.Update(existingEmployee);
                    }
                }
                await AppDbCxt.SaveChangesAsync();

                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }

            return result;
        }
        public async Task<(bool, string)> DeleteEmployeeById(int id)
        {
            Employee result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = await AppDbCxt.Employee.FindAsync(id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
            if (result != null)
            {
                if (result.EngazeCount == 0)
                {

                    AppDbCxt.Employee.Remove(result);

                    // This decremented AssetEngazedCount — the asset counter — for an employee
                    // deletion. So every deleted employee left the employee count too high (the
                    // company could then never be deleted) and drove the asset count towards
                    // negative (letting a company with assets be deleted).
                    Company company = await AppDbCxt.Company.FirstOrDefaultAsync(o => o.CompanyCode == result.CompanyCode);
                    if (company != null)
                    {
                        company.EmployeeEngazedCount = Math.Max(0, company.EmployeeEngazedCount - 1);
                        AppDbCxt.Company.Update(company);
                    }
                    try
                    {
                        await AppDbCxt.SaveChangesAsync();
                    }
                    catch (Exception ex)
                    {
                        return (false, ex.Message);
                    }
                    return (true, "Employee deleted successfully");
                }
                else
                {
                    return (false, "Employee Can't be delete because has some allocations!");
                }
            }

            return (false, "Employee not found.");
        }

        public async Task<(bool, string)> DeleteOnboardeeById(int id)
        {
            EmployeeOnboardingDto result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = await AppDbCxt.EmployeeOnboarding.FindAsync(id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
            if (result != null)
            {
                AppDbCxt.EmployeeOnboarding.Remove(result);
                try
                {
                    await AppDbCxt.SaveChangesAsync();
                }
                catch (Exception ex)
                {
                    return (false, ex.Message);
                }
                return (true, "Data deleted successfully");

            }

            return (false, "Employee not found.");
        }


        public async Task<Employee> ShareFormWithEmployeeViaEmail(int id)
        {
            Employee result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = await AppDbCxt.Employee.FindAsync(id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            if (result != null)
            {
                return result;
            }

            return result;
        }

        public async Task<EmployeeOnboardingDto> ShareFormWithOnboardeeViaEmail(int id)
        {
            EmployeeOnboardingDto result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = await AppDbCxt.EmployeeOnboarding.FindAsync(id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            if (result != null)
            {
                result.IsReplied = false;
                AppDbCxt.EmployeeOnboarding.Update(result);
                AppDbCxt.SaveChanges();
                result.CompanyName = await AppDbCxt.Company.Where(o => o.CompanyCode == result.CompanyCode).Select(o => o.Name).FirstOrDefaultAsync();
                return result;
            }

            return result;
        }

        public async Task<ApiResponse<Employee>> EmployeeSelfGetDetails(string key)
        {
            var result = new ApiResponse<Employee>();
            try
            {
                var data = AppDbCxt.Employee.FirstOrDefault(o => o.SecurityStamp == key && o.IsReplied == false);
                if (data == null)
                {
                    result.Message = "You have already Updated your details";
                    return result;
                }
                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }
            return result;
        }

        /// <summary>
        /// The employee's own edit of their record, posted from the /emp/{key} pages they reach
        /// from an email without ever logging in.
        ///
        /// Those pages are anonymous, so the SecurityStamp out of the emailed link is the entire
        /// proof of who is writing. This used to find the row by the Id in the request body and
        /// never look at the stamp at all — so an unauthenticated caller could post any Id and
        /// rewrite that person's name, address, Aadhaar, PAN and bank account, and walk the Ids to
        /// do it to everyone. The row is found by the stamp now, and the Id in the body decides
        /// nothing.
        /// </summary>
        public async Task<ApiResponse<Employee>> EmployeeSeftUpdate(Employee data)
        {
            var result = new ApiResponse<Employee>();
            try
            {
                if (data == null || string.IsNullOrWhiteSpace(data.SecurityStamp))
                {
                    result.IsSuccess = false;
                    result.Message = "This link is not valid. Please open the form from your email again.";
                    return result;
                }

                {
                    var stamp = data.SecurityStamp;
                    var store = await AppDbCxt.Employee
                        .Include(e => e.EmployeeInsurance) // Include related EmployeeInsurance
                        .FirstOrDefaultAsync(e => e.SecurityStamp == stamp);

                    if (store != null)
                    {
                        // Detach existing EmployeeInsurance entries to avoid conflicts
                        AppDbCxt.Entry(store).State = EntityState.Detached;

                        // The stamp, not the body, says which record this is.
                        data.Id = store.Id;

                        // Update basic fields that are not related to EmployeeInsurance
                        data.CompanyCode = store.CompanyCode;
                        data.EmployeeId = store.EmployeeId;
                        data.Status = store.Status;
                        data.ReportingTo = store.ReportingTo;

                        // Nothing on the self-service form edits these, and an anonymous body must
                        // not be able to reach them: the stamp is the credential, the manager link
                        // is what leave and attendance approvals key off, and the counters are the
                        // application's own bookkeeping.
                        data.SecurityStamp = store.SecurityStamp;
                        data.ReturnUrl = store.ReturnUrl;
                        data.CompanyId = store.CompanyId;
                        data.ManagerId = store.ManagerId;
                        data.IsReplied = store.IsReplied;
                        data.EngazeCount = store.EngazeCount;
                        data.IsEngazed = store.IsEngazed;
                        data.DateOfJoin = store.DateOfJoin;
                        data.DateOfLeaving = store.DateOfLeaving;
                        data.ResignedDate = store.ResignedDate;

                        // Update or add EmployeeInsurance entries
                        if (data.EmployeeInsurance != null)
                        {
                            // Remove existing EmployeeInsurance entries
                            store.EmployeeInsurance.Clear();

                            // Add updated EmployeeInsurance entries
                            foreach (var insurance in data.EmployeeInsurance)
                            {
                                // Ensure EmployeeId is set correctly for each insurance entry
                                insurance.EmployeeId = data.Id;
                                store.EmployeeInsurance.Add(insurance);
                            }
                        }

                        // Structured education: explicit delete-then-add sync (Update() won't
                        // remove rows that were dropped). A null list means education untouched.
                        var incomingEducation = data.EmployeeEducationDetailsList;
                        data.EmployeeEducationDetailsList = null;
                        if (incomingEducation != null)
                        {
                            var existingEducation = await AppDbCxt.EmployeeEducationDetail
                                .Where(e => e.EmployeeId == data.Id)
                                .ToListAsync();
                            AppDbCxt.EmployeeEducationDetail.RemoveRange(existingEducation);
                            foreach (var edu in incomingEducation)
                            {
                                edu.Id = 0;
                                edu.EmployeeId = data.Id;
                                AppDbCxt.EmployeeEducationDetail.Add(edu);
                            }
                        }

                        // Update the Employee record
                        AppDbCxt.DetachTrackedGraph(data);
                        AppDbCxt.Employee.Update(data);
                        await AppDbCxt.SaveChangesAsync(); // Use async SaveChanges to persist changes

                        result.Result = data;
                        result.IsSuccess = true;
                    }
                    else
                    {
                        result.IsSuccess = false;
                        result.Message = "This link is not valid. Please open the form from your email again.";
                    }
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Explain();
            }

            return result;
        }


        #endregion

        #region Shrepoint portal access
        public async Task<ApiResponse<EmployeePortalSPFX>> GetEmployeeByEmail(string email)
        {
            var result = new ApiResponse<EmployeePortalSPFX>();
            var ed = AppDbCxt.Employee.FirstOrDefault(o => o.EmailId == email);
            if (ed != null)
            {
                var efm = AppDbCxt.EmployeeFilesMapping.FirstOrDefault(o => o.EmployeeId == ed.Id);
                EmployeePortalSPFX employeePortalSPFX = new EmployeePortalSPFX()
                {
                    Name = ed.EmployeeName,
                    ExternalEmailId = ed.ExternalEmailId,
                    Email = ed.EmailId,
                    CompanyCode = ed.CompanyCode,
                    fatherName = ed.fatherName,
                    MobileNumber = ed.MobileNumber,
                    AadhaarNumber = ed.AadhaarNumber,
                    CurrentAddress = ed.CurrentAddress,
                    PermanentAddress = ed.PermanentAddress,
                    PCountry = ed.PCountry,
                    PState = ed.PState,
                    EmpAccountName = ed.EmpAccountName,
                    EmpBankAccNumber = ed.EmpBankAccNumber,
                    EmpBankIfsc = ed.EmpBankIfsc,
                    EmpBankName = ed.EmpBankName,
                    ProfilePhotoFile = efm == null ? "" : $"https://credenthr.credentinfotech.com/EmployeesZone/{efm.ProfilePhotoFile}"

                };
                result.Result = employeePortalSPFX;
                result.IsSuccess = true;
                result.Message = "User found";
            }
            else
            {
                result.IsSuccess = true;
                result.Message = "User not found!";
            }

            return result;
        }

        public async Task<ApiResponse<EmployeePortalSPFX>> UpdateEmployeeByEmail(EmployeePortalSPFX employeePortalSPFX)
        {
            var result = new ApiResponse<EmployeePortalSPFX>();
            try
            {
                var ed = AppDbCxt.Employee.FirstOrDefault(o => o.EmailId == employeePortalSPFX.Email);
                if (ed != null)
                {
                    ed.EmpAccountName = employeePortalSPFX.EmpAccountName;
                    ed.EmpBankAccNumber = employeePortalSPFX.EmpBankAccNumber;
                    ed.EmpBankName = employeePortalSPFX.EmpBankName;
                    ed.EmpBankIfsc = employeePortalSPFX.EmpBankIfsc;

                    ed.CurrentAddress = employeePortalSPFX.CurrentAddress;
                    ed.PermanentAddress = employeePortalSPFX.PermanentAddress;
                    ed.MobileNumber = employeePortalSPFX.MobileNumber;

                    AppDbCxt.Employee.Update(ed);
                    AppDbCxt.SaveChanges();
                    result.IsSuccess = true;
                    result.Message = "Successfully Updated!";

                }
                else
                {
                    result.IsSuccess = false;
                    result.Message = "User email not found.";
                }

            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
            }
            return result;
        }
        #endregion

        #region EmployeeSkills
        public async Task<EmployeeSkills> GetEmployeeSkillsById(int id)
        {
            EmployeeSkills result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = AppDbCxt.EmployeeSkills.FirstOrDefault(o => o.Id == id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            return result;
        }
        public async Task<IEnumerable<EmployeeSkills>> GetAllEmployeeSkills()
        {
            IEnumerable<EmployeeSkills> result = null;

            result = AppDbCxt.EmployeeSkills.ToList();
            return result;
        }
        public async Task<List<EmployeeSkills>> UpsertEmployeeSkills(List<EmployeeSkills> data)
        {
            List<EmployeeSkills> result = null;

            if (data.Count() == 0)
                return result;

            foreach (EmployeeSkills area in data)
            {
                var existing = await AppDbCxt.EmployeeSkills.FirstOrDefaultAsync(c => c.Skill.ToUpper() == area.Skill.ToUpper());
                if (existing != null)
                {
                    continue;
                }
                AppDbCxt.EmployeeSkills.Add(area);
            }

            AppDbCxt.SaveChanges();

            return data;
        }

        public async Task<List<DesignationDTO>> UpsertDesignation(List<DesignationDTO> data)
        {
            List<DesignationDTO> result = null;

            if (data.Count() == 0)
                return result;
            try
            {

                foreach (DesignationDTO area in data)
                {
                    var existing = await AppDbCxt.Designation.FirstOrDefaultAsync(c => c.Designation.ToUpper() == area.Designation.ToUpper());
                    if (existing != null)
                    {
                        continue;
                    }
                    AppDbCxt.Designation.Add(area);
                }

                AppDbCxt.SaveChanges();

                return data;
            }
            catch (Exception ex)
            {
                return result;
            }
        }

        public async Task<IEnumerable<DesignationDTO>> GetAllDesignations()
        {
            IEnumerable<DesignationDTO> result = null;

            result = AppDbCxt.Designation.ToList();
            return result;
        }

        public async Task<bool> UpsertEmployeeSkillsIDsMap(Dictionary<int, List<int>> dict)
        {
            foreach (var kvp in dict)
                await SyncEmployeeSkillsAsync(kvp.Key, kvp.Value);

            return true;
        }

        /// <summary>
        /// The skill ids attached to the employee an /emp/{key} link identifies.
        ///
        /// The self-service pages used to ask for these by employee id through an anonymous
        /// endpoint, which meant anyone could read anyone's. The stamp names the employee here, so
        /// a link only ever reaches the person it was sent to.
        /// </summary>
        public async Task<List<EmployeeSkillMapping>> GetEmployeeSkillsByKey(string key)
        {
            var employeeId = await EmployeeIdForStampAsync(key);
            if (employeeId is null) return new List<EmployeeSkillMapping>();

            return await AppDbCxt.EmployeeSkillMapping.AsNoTracking()
                .Where(m => m.EmployeeId == employeeId.Value)
                .ToListAsync();
        }

        /// <summary>The write half of <see cref="GetEmployeeSkillsByKey"/>: the employee's own
        /// skills, and only theirs, named by the stamp rather than by an id off the wire.</summary>
        public async Task<ApiResponse<bool>> UpsertEmployeeSkillsByKey(string key, List<int> skillIds)
        {
            var result = new ApiResponse<bool>();

            var employeeId = await EmployeeIdForStampAsync(key);
            if (employeeId is null)
            {
                result.IsSuccess = false;
                result.Message = "This link is not valid. Please open the form from your email again.";
                return result;
            }

            try
            {
                await SyncEmployeeSkillsAsync(employeeId.Value, skillIds ?? new List<int>());
                result.IsSuccess = true;
                result.Result = true;
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Explain();
            }

            return result;
        }

        /// <summary>
        /// The document filenames held for the employee an /emp/{key} link identifies.
        ///
        /// The page used to ask for these by employee id, through an endpoint that has since been
        /// closed to anonymous callers precisely because an id is guessable — which left the form
        /// unable to show what had already been uploaded. The stamp answers the same question
        /// without naming anyone.
        /// </summary>
        public async Task<EmployeeFilesMapping> GetEmployeeFilesByKey(string key)
        {
            var employeeId = await EmployeeIdForStampAsync(key);
            if (employeeId is null) return null;

            return await AppDbCxt.EmployeeFilesMapping.AsNoTracking()
                .FirstOrDefaultAsync(f => f.EmployeeId == employeeId.Value);
        }

        /// <summary>
        /// Records the documents that employee just uploaded.
        ///
        /// Only the filled-in names are written, so a form that uploads one document does not blank
        /// the eight it left alone. The employee id comes from the stamp, never from the payload.
        /// </summary>
        public async Task<ApiResponse<EmployeeFilesMapping>> UpsertEmployeeFilesByKey(string key, EmployeeFilesMapping data)
        {
            var result = new ApiResponse<EmployeeFilesMapping>();

            var employeeId = await EmployeeIdForStampAsync(key);
            if (employeeId is null || data is null)
            {
                result.IsSuccess = false;
                result.Message = "This link is not valid. Please open the form from your email again.";
                return result;
            }

            try
            {
                var existing = await AppDbCxt.EmployeeFilesMapping
                    .FirstOrDefaultAsync(f => f.EmployeeId == employeeId.Value);

                if (existing == null)
                {
                    existing = new EmployeeFilesMapping { EmployeeId = employeeId.Value };
                    AppDbCxt.EmployeeFilesMapping.Add(existing);
                }

                static void Keep(string incoming, Action<string> set)
                {
                    if (!string.IsNullOrEmpty(incoming)) set(incoming);
                }

                Keep(data.AadhaarFile, v => existing.AadhaarFile = v);
                Keep(data.PanFile, v => existing.PanFile = v);
                Keep(data.BankPassbookFile, v => existing.BankPassbookFile = v);
                Keep(data.CertificateFile, v => existing.CertificateFile = v);
                Keep(data.ProfilePhotoFile, v => existing.ProfilePhotoFile = v);
                Keep(data.ResumeFile, v => existing.ResumeFile = v);
                Keep(data.Payslip1File, v => existing.Payslip1File = v);
                Keep(data.Payslip2File, v => existing.Payslip2File = v);
                Keep(data.Payslip3File, v => existing.Payslip3File = v);

                await AppDbCxt.SaveChangesAsync();

                result.Result = existing;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Explain();
            }

            return result;
        }

        private async Task<int?> EmployeeIdForStampAsync(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;

            return await AppDbCxt.Employee.AsNoTracking()
                .Where(e => e.SecurityStamp == key)
                .Select(e => (int?)e.Id)
                .FirstOrDefaultAsync();
        }

        /// <summary>Makes one employee's skill rows match <paramref name="skillIds"/> exactly.</summary>
        private async Task SyncEmployeeSkillsAsync(int employeeId, List<int> skillIds)
        {
            skillIds ??= new List<int>();

            var existingEmployeeSkillId = await AppDbCxt.EmployeeSkillMapping
                .Where(tcm => tcm.EmployeeId == employeeId)
                .Select(tcm => tcm.EmployeeSkillId)
                .ToListAsync();

            var EmployeeSkillIdToAdd = skillIds.Except(existingEmployeeSkillId).ToList();
            var EmployeeSkillIdToRemove = existingEmployeeSkillId.Except(skillIds).ToList();

            if (EmployeeSkillIdToRemove.Any())
            {
                var mappingsToRemove = await AppDbCxt.EmployeeSkillMapping
                    .Where(tcm => tcm.EmployeeId == employeeId && EmployeeSkillIdToRemove.Contains(tcm.EmployeeSkillId))
                    .ToListAsync();
                AppDbCxt.RemoveRange(mappingsToRemove);
            }

            if (EmployeeSkillIdToAdd.Any())
            {
                var mappingsToAdd = EmployeeSkillIdToAdd.Select(c => new EmployeeSkillMapping
                {
                    EmployeeId = employeeId,
                    EmployeeSkillId = c
                });
                AppDbCxt.AddRange(mappingsToAdd);
            }

            await AppDbCxt.SaveChangesAsync();
        }


        public async Task<List<EmployeeSkillMapping>> GetEmployeeSkillsIDs(int id)
        {
            var compaignIds = AppDbCxt.EmployeeSkillMapping.Where(o => o.EmployeeId == id);
            return compaignIds.ToList();
        }
        #endregion

        #region Asset
        public async Task<Asset> GetAssetById(int id)
        {
            Asset result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = AppDbCxt.Asset.FirstOrDefault(o => o.Id == id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            return result;
        }

        public async Task<IEnumerable<Asset>> GetAllAsset()
        {
            IEnumerable<Asset> result = null;

            result = AppDbCxt.Asset.ToList();
            return result;
        }
        public async Task<ApiResponse<Asset>> UpsertAssetAsync(Asset data)
        {
            var result = new ApiResponse<Asset>();

            if (data == null)
            {
                result.Message = "Invalid asset data.";
                return result;
            }

            try
            {
                // Serial numbers identify a physical thing, and this check used to run only when
                // adding an asset — so an edit could give two assets the same serial number, after
                // which neither the asset list nor an import can tell them apart. There is no
                // unique index on the column (existing data may already contain duplicates), which
                // makes the check here the only thing standing in the way.
                var serialNumber = (data.SerialNumber ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(serialNumber))
                {
                    var clash = await AppDbCxt.Asset.AsNoTracking()
                        .FirstOrDefaultAsync(c => c.Id != data.Id && c.SerialNumber == serialNumber);
                    if (clash != null)
                    {
                        result.IsSuccess = false;
                        result.Message = $"Duplicate Asset SerialNumber : {data.SerialNumber}";
                        return result;
                    }
                }

                if (data.Id > 0)
                {
                    // Anything already read through this scoped context is still tracked, and
                    // Update() rejects a second instance of a tracked key.
                    AppDbCxt.DetachTrackedGraph(data);
                    AppDbCxt.Asset.Update(data);
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(data.CompanyCode))
                    {
                        result.Message = "Company code is required.";
                        return result;
                    }

                    var company = await AppDbCxt.Company
                        .FirstOrDefaultAsync(o => o.CompanyCode == data.CompanyCode);

                    if (company == null)
                    {
                        result.Message = $"Company code '{data.CompanyCode}' not found.";
                        return result;
                    }

                    // link the asset to the existing company to satisfy the
                    // foreign key constraint in the Asset table
                    data.CompanyId = company.Id;

                    AppDbCxt.Asset.Add(data);

                    company.AssetEngazedCount += 1;
                    AppDbCxt.Company.Update(company);
                }

                await AppDbCxt.SaveChangesAsync();

                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Explain();
            }

            return result;
        }

        public async Task<ApiResponse<List<AssetImport>>> UpsertImportAssetAsync(List<AssetImport> data)
        {
            var result = new ApiResponse<List<AssetImport>>();
            if (data.Count == 0)
            {
                result.IsSuccess = false;
                result.Message = "No data found to import!";
                return result;
            }
            var companyCodes = data.Select(o => o.CompanyCode.Trim()).Distinct().ToList();
            var missingCodes = companyCodes.Except(await AppDbCxt.Company.Select(o => o.CompanyCode).ToListAsync(), StringComparer.OrdinalIgnoreCase);
            if (missingCodes.Any())
            {
                result.IsSuccess = false;
                result.Message = $"The following company codes were not found: {string.Join(", ", missingCodes)}";
                return result;
            }
            var AssetType = data.Select(o => o.AssetType.Trim()).Distinct().ToList();
            var missingAssetType = AssetType.Except(await AppDbCxt.AssetType.Select(o => o.Name).ToListAsync(), StringComparer.OrdinalIgnoreCase);
            if (missingAssetType.Any())
            {
                result.IsSuccess = false;
                result.Message = $"The following AssetType were not found: {string.Join(", ", missingAssetType)}";
                return result;
            }

            try
            {
                var AllAssetType = await AppDbCxt.AssetType.ToListAsync();
                var Companies = await AppDbCxt.Company.ToListAsync();
                // Existing assets are never overwritten by an import; a serial number already on
                // file (or earlier in this same file) is skipped and counted.
                var seenSerials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int added = 0, skipped = 0;
                foreach (var e in data)
                {
                    var serial = e.SerialNumber.Trim();
                    var existingAsset = await AppDbCxt.Asset.FirstOrDefaultAsync(x => x.SerialNumber == serial);
                    if (existingAsset == null && seenSerials.Add(serial))
                    {
                        // Both lookups ignore case, as the checks above do: a sheet that says "abc"
                        // for company ABC passed them, so it must not fail here.
                        var assetType = AllAssetType.First(i => i.Name.Equals(e.AssetType.Trim(), StringComparison.OrdinalIgnoreCase));
                        var _company = Companies.First(o => string.Equals(o.CompanyCode, e.CompanyCode.Trim(), StringComparison.OrdinalIgnoreCase));
                        var asset = new Asset()
                        {
                            CompanyId = _company.Id,
                            CompanyCode = _company.CompanyCode,
                            AssetType = assetType.Name,
                            AssetTypeId = assetType.Id,
                            SubAssetType = e.SubAssetType,
                            Brand = e.Brand,
                            Model = e.Model,
                            Description = e.Description,
                            SerialNumber = serial,
                            MacAddress = e.MacAddress,
                            AcquireDate = e.AcquireDate,
                            VendorName = e.VendorName,
                            VendorContact = e.VendorContact,
                            HasWarranty = e.HasWarranty,
                            WarrantyStartDate = e.WarrantyStartDate,
                            WarrantyEndDate = e.WarrantyEndDate,
                            Status = AllocationStatus.Free,

                        };
                        AppDbCxt.Asset.Add(asset);
                        added++;

                        _company.AssetEngazedCount += 1;
                        AppDbCxt.Company.Update(_company);

                    }
                    else
                    {
                        skipped++;

                        //existingAsset.CompanyCode = e.CompanyCode.ToUpper();
                        //existingAsset.AssetType = e.AssetType;
                        //existingAsset.SubAssetType = e.SubAssetType;
                        //existingAsset.Brand = e.Brand;
                        //existingAsset.Model = e.Model;
                        //existingAsset.Description = e.Description;
                        //existingAsset.MacAddress = e.MacAddress;
                        //existingAsset.AcquireDate = e.AcquireDate;
                        //existingAsset.VendorName = e.VendorName;
                        //existingAsset.Status = AllocationStatus.Free;

                        //AppDbCxt.Asset.Update(existingAsset);
                    }
                }
                await AppDbCxt.SaveChangesAsync();

                result.Result = data;
                result.IsSuccess = true;
                result.Message = $"Imported {added} new asset{(added == 1 ? "" : "s")}."
                    + (skipped > 0 ? $" Skipped {skipped} whose serial number is already on file." : "");
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }

            return result;
        }

        public async Task<(bool, string)> DeleteAssetById(Asset data)
        {
            Asset result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = await AppDbCxt.Asset.FindAsync(data.Id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            if (result != null)
            {
                if (result.Status == AllocationStatus.Free)
                {
                    AppDbCxt.Asset.Remove(result);

                    Company company = await AppDbCxt.Company.Where(o => o.CompanyCode == result.CompanyCode).FirstAsync();
                    company.AssetEngazedCount -= 1;
                    AppDbCxt.Company.Update(company);

                    await AppDbCxt.SaveChangesAsync();
                    return (true, "Asset deleted successfully.");
                }
                else
                {
                    return (false, "Asset Can't be delete because it's allocated!");
                }
            }

            return (false, "Asset not found.");
        }
        #endregion

        #region AssetType
        public async Task<AssetType> GetAssetTypeById(int id)
        {
            AssetType result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = AppDbCxt.AssetType.Include(o => o.SubAssets).FirstOrDefault(o => o.Id == id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            return result;
        }

        public async Task<IEnumerable<AssetType>> GetAllAssetType()
        {
            IEnumerable<AssetType> result = null;

            result = AppDbCxt.AssetType.Include(o => o.SubAssets).ToList();
            return result;
        }
        public async Task<ApiResponse<AssetType>> UpsertAssetTypeAsync(AssetType data)
        {
            var result = new ApiResponse<AssetType>();

            try
            {
                if (data == null || string.IsNullOrWhiteSpace(data.Name))
                {
                    result.IsSuccess = false;
                    result.Message = "An asset type name is required.";
                    return result;
                }

                var name = data.Name.Trim().ToUpper();

                // Renaming was impossible: the row was fetched by the *new* name, so an edit that
                // changed it found nothing and came back "No AssetType found with Name : <the new
                // name>". The Id is what identifies the row being edited.
                var nameTaken = await AppDbCxt.AssetType.AsNoTracking()
                    .AnyAsync(t => t.Id != data.Id && t.Name.ToUpper() == name);
                if (nameTaken)
                {
                    result.IsSuccess = false;
                    result.Message = $"Duplicate AssetType found with Name : {data.Name}";
                    return result;
                }

                if (data.Id > 0)
                {
                    var existing = await AppDbCxt.AssetType.Include(tq => tq.SubAssets)
                                            .FirstOrDefaultAsync(tq => tq.Id == data.Id);
                    if (existing == null)
                    {
                        result.IsSuccess = false;
                        result.Message = $"No AssetType found with Name : {data.Name}";
                        return result;
                    }

                    existing.Name = name;


                    foreach (var answer in existing.SubAssets.ToList())
                    {
                        if (!data.SubAssets.Any(a => a.Id == answer.Id))
                        {
                            AppDbCxt.SubAsset.Remove(answer);
                        }
                    }

                    foreach (var answerDto in data.SubAssets)
                    {
                        // By Id first. Matching on name alone meant renaming a sub-asset added a
                        // second row under the new name and left the old one in place, since the
                        // removal loop above keeps anything whose Id came back in the payload.
                        var existingAnswer = answerDto.Id > 0
                            ? existing.SubAssets.FirstOrDefault(a => a.Id == answerDto.Id)
                            : existing.SubAssets.FirstOrDefault(a => a.Name.ToUpper() == answerDto.Name.ToUpper());
                        if (existingAnswer == null)
                        {
                            var newAnswer = new SubAsset
                            {
                                AssetTypeId = existing.Id,
                                Number = answerDto.Number,
                                Name = answerDto.Name.ToUpper(),
                            };
                            AppDbCxt.SubAsset.Add(newAnswer);
                        }
                        else
                        {
                            existingAnswer.Number = answerDto.Number;
                            existingAnswer.Name = answerDto.Name.ToUpper();
                        }
                    }
                }
                else
                {
                    var newType = new AssetType
                    {
                        Name = name,
                    };
                    AppDbCxt.AssetType.Add(newType);
                    await AppDbCxt.SaveChangesAsync();
                    foreach (var Dto in data.SubAssets)
                    {
                        var newSubAsset = new SubAsset
                        {
                            AssetTypeId = newType.Id,
                            Number = Dto.Number,
                            Name = Dto.Name,
                        };
                        AppDbCxt.SubAsset.Add(newSubAsset);
                    }
                }

                try
                {
                    await AppDbCxt.SaveChangesAsync();
                }
                catch (Exception ex)
                {
                    throw ex;
                }

                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }

            return result;
        }
        #endregion

        #region Allocation
        public async Task<Allocation> GetAllocationById(int id)
        {
            Allocation result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = AppDbCxt.Allocation.FirstOrDefault(o => o.Id == id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            return result;
        }

        public async Task<Allocation> GetAllocationByAssetId(int id)
        {
            Allocation result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = AppDbCxt.Allocation.FirstOrDefault(o => o.AssetId == id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

            return result;
        }

        // returnDate is the day the user says the asset came back; without one (a transfer or a
        // resignation un-allocating in passing) the return is recorded as now.
        public async Task<bool> UnAllocation(int id, DateTime? returnDate = null)
        {
            var allocation = await AppDbCxt.Allocation.FindAsync(id);
            var data = allocation;
            if (allocation == null)
            {
                return false;
            }
            if (returnDate is { } chosen && !Allocation.IsValidReturnDate(allocation.IssueDate, chosen))
            {
                return false;
            }
            if (returnDate.HasValue) data.ReturnDate = returnDate.Value.Date;
            AppDbCxt.Allocation.Remove(allocation);
            Asset asset = AppDbCxt.Asset.FirstOrDefault(o => o.Id == data.AssetId);
            if (asset != null)
            {
                asset.Status = AllocationStatus.Free;
                AppDbCxt.Asset.Update(asset);
            }

            AllocationLog allocationLog = AppDbCxt.AllocationLog.FirstOrDefault(o => o.AllocationId == data.Id);
            if (allocationLog != null)
            {
                allocationLog.ReturnDate = data.ReturnDate ?? IndianStandardTime.Now;
                allocationLog.AllocationStatus = CurrentAllocationStatus.Returned;
                AppDbCxt.AllocationLog.Update(allocationLog);
            }

            Employee employee = AppDbCxt.Employee.FirstOrDefault(o => o.Id == data.EmployeeId);
            if (employee != null)
            {
                employee.EngazeCount -= 1;
                AppDbCxt.Employee.Update(employee);
            }

            await AppDbCxt.SaveChangesAsync();

            return true;
        }

        //public async Task<bool> UnAllocation1(Allocation data)
        //{
        //    using (var context = new AppDbContext())
        //    {
        //        var allocation = await context.Allocation.FindAsync(data.Id);
        //        if (allocation == null)
        //        {
        //            return false;
        //        }

        //        context.Allocation.Remove(allocation);

        //        Asset asset = await context.Asset.FirstOrDefaultAsync(o => o.Id == data.AssetId);
        //        if (asset != null)
        //        {
        //            asset.Status = AllocationStatus.Free;
        //            context.Asset.Update(asset);
        //        }

        //        AllocationLog allocationLog = await context.AllocationLog.FirstOrDefaultAsync(o => o.AllocationId == data.Id);
        //        if (allocationLog != null)
        //        {
        //            allocationLog.ReturnDate = data.ReturnDate ?? DateTime.Now;
        //            context.AllocationLog.Update(allocationLog);
        //        }

        //        Employee employee = await context.Employee.FirstOrDefaultAsync(o => o.Id == data.EmployeeId);
        //        if (employee != null)
        //        {
        //            employee.EngazeCount -= 1;
        //            context.Employee.Update(employee);
        //        }

        //        await context.SaveChangesAsync();

        //        return true;
        //    }
        //}
        public async Task<IEnumerable<Allocation>> GetAllAllocation()
        {
            IEnumerable<Allocation> result = null;

            result = AppDbCxt.Allocation.ToList();
            return result;
        }

        public async Task<ApiResponse<Allocation>> UpsertAllocationAsync(Allocation data)
        {
            var result = new ApiResponse<Allocation>();

            try
            {
                if (data.Id > 0)
                {
                    var key = SecureToken.Generate();
                    var returnUrl = $"/allocation/{key}";
                    data.ReturnUrl = returnUrl;
                    data.Key = key;
                    AppDbCxt.DetachTrackedGraph(data);
                    AppDbCxt.Allocation.Update(data);

                    // First() here threw "Sequence contains no elements" — which names neither the
                    // allocation nor the asset — whenever the asset had been deleted underneath.
                    Asset asset = await AppDbCxt.Asset.FirstOrDefaultAsync(o => o.Id == data.AssetId);
                    if (asset == null)
                    {
                        result.IsSuccess = false;
                        result.Message = "The asset on this allocation no longer exists.";
                        return result;
                    }
                    asset.Status = AllocationStatus.Allocated;
                    AppDbCxt.Asset.Update(asset);

                    AllocationLog allocationLog = AppDbCxt.AllocationLog.Where(o => o.AllocationId == data.Id).FirstOrDefault();
                    if (allocationLog != null)
                    {
                        allocationLog.IssueDate = data.IssueDate;
                        allocationLog.AllocationType = data.AllocationType;
                        allocationLog.IssueTill = data.IssueTill;
                        allocationLog.ReturnDate = data.ReturnDate;

                        allocationLog.CompanyCode = data.CompanyCode;
                        allocationLog.CompanyName = data.Company?.Name;

                        allocationLog.AssetId = data.AssetId;
                        allocationLog.AssetType = data.AssetType;
                        allocationLog.AssetModel = data.AssetModel;
                        allocationLog.AssetDescription = data.Asset?.Description;
                        allocationLog.AssetAquireDate = data.Asset.AcquireDate;

                        allocationLog.EmployeeId = data.EmployeeId;
                        allocationLog.EmployeeCompanyCode = data.EmployeeCompanyCode;
                        allocationLog.EmployeeName = data.EmployeeName;
                        allocationLog.EmployeeEmail = data.EmployeeEmail;
                        allocationLog.EmployeeMobileNumber = data.Employee?.MobileNumber;
                        allocationLog.EmployeeDesignation = data.Employee?.Designation;

                        AppDbCxt.AllocationLog.Update(allocationLog);
                    }
                }
                else
                {
                    var key = SecureToken.Generate();
                    var returnUrl = $"/allocation/{key}";
                    data.ReturnUrl = returnUrl;
                    data.Key = key;
                    // Both of these were First(), so a stale asset or employee id — the pickers
                    // are filled from a list loaded when the page opened — came back as "Sequence
                    // contains no elements" rather than as which one had gone.
                    Asset asset = await AppDbCxt.Asset.FirstOrDefaultAsync(o => o.Id == data.AssetId);
                    if (asset == null)
                    {
                        result.IsSuccess = false;
                        result.Message = "The asset being allocated no longer exists.";
                        return result;
                    }

                    Employee employee = await AppDbCxt.Employee.FirstOrDefaultAsync(o => o.Id == data.EmployeeId);
                    if (employee == null)
                    {
                        result.IsSuccess = false;
                        result.Message = "The employee being allocated to no longer exists.";
                        return result;
                    }

                    AppDbCxt.Allocation.Add(data);

                    asset.Status = AllocationStatus.Allocated;
                    asset.IsEngazed = true;
                    AppDbCxt.Asset.Update(asset);

                    employee.EngazeCount += 1;
                    AppDbCxt.Employee.Update(employee);

                    AppDbCxt.SaveChanges();

                    // Create a new AllocationLog record to log the update
                    AllocationLog allocationLog = new AllocationLog();
                    allocationLog.AllocationId = data.Id;
                    allocationLog.IssueDate = data.IssueDate;
                    allocationLog.AllocationType = data.AllocationType;
                    allocationLog.IssueTill = data.IssueTill;
                    allocationLog.ReturnDate = data.ReturnDate;



                    allocationLog.CompanyCode = data.CompanyCode;
                    allocationLog.CompanyName = data.Company?.Name;

                    allocationLog.AssetId = data.AssetId;
                    allocationLog.AssetType = data.AssetType;
                    allocationLog.AssetBrand = data.Asset.Brand;
                    allocationLog.AssetModel = data.AssetModel;
                    allocationLog.AssetDescription = data.Asset?.Description;
                    allocationLog.AssetAquireDate = data.Asset.AcquireDate;

                    allocationLog.EmployeeId = data.EmployeeId;
                    allocationLog.EmployeeCompanyCode = data.EmployeeCompanyCode;
                    allocationLog.EmployeeName = data.EmployeeName;
                    allocationLog.EmployeeEmail = data.EmployeeEmail;
                    allocationLog.EmployeeMobileNumber = data.Employee?.MobileNumber;
                    allocationLog.EmployeeDesignation = data.Employee?.Designation;

                    AppDbCxt.AllocationLog.Add(allocationLog);
                }

                AppDbCxt.SaveChanges();

                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }

            return result;
        }

        public async Task<ApiResponse<Allocation>> EmployeeAllocationDetails(string key)
        {
            var result = new ApiResponse<Allocation>();
            try
            {
                var data = AppDbCxt.Allocation.FirstOrDefault(o => o.Key == key && o.IsApproved == false);
                if (data == null)
                {
                    result.Message = "You have already Updated";
                    result.IsSuccess = false;
                    result.Result = null;
                    return result;
                }
                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }
            return result;
        }

        /// <summary>
        /// The employee's answer to "are these allocation details correct", posted from the
        /// /allocation/{key} page they reach from an email.
        ///
        /// That page is anonymous, so the key out of the emailed link is the entire proof that the
        /// person answering is the person the asset was issued to. This used to take the Id out of
        /// the request body and call Update(data), writing every column of the row from an
        /// unauthenticated body — which meant anyone at all could rewrite any allocation, and walk
        /// the Ids to rewrite all of them. The row is found by key now, and only the two fields the
        /// acknowledgement exists to set are written.
        /// </summary>
        public async Task<ApiResponse<Allocation>> EmployeeAllocationResponce(Allocation data)
        {
            var result = new ApiResponse<Allocation>();
            try
            {
                if (data == null || string.IsNullOrWhiteSpace(data.Key))
                {
                    result.IsSuccess = false;
                    result.Message = "This acknowledgement link is not valid.";
                    return result;
                }

                var allocation = await AppDbCxt.Allocation
                    .FirstOrDefaultAsync(o => o.Key == data.Key && o.IsApproved == false);

                if (allocation == null)
                {
                    result.IsSuccess = false;
                    result.Message = "You have already Updated";
                    return result;
                }

                allocation.Responce = data.Responce;
                allocation.Comment = data.Responce == Responce.Approved ? string.Empty : data.Comment;
                allocation.IsApproved = true;

                await AppDbCxt.SaveChangesAsync();

                result.Result = allocation;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Explain();
            }

            return result;
        }

        public async Task<Allocation> ShareAllocationDetailsToEmployeeViaEmail(int id)
        {
            Allocation result = null;

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            result = await AppDbCxt.Allocation.FindAsync(id);
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
            result.IsApproved = false;
            result.Responce = Responce.Pending;
            AppDbCxt.Update(result);
            AppDbCxt.SaveChanges();
            if (result != null)
            {
                return result;
            }

            return result;
        }

        public async Task<string> ReadAllocationCommentById(int id)
        {
            string comment = "No Comment Avaible!";

            var result = await AppDbCxt.Allocation.FirstOrDefaultAsync(a => a.Id == id);

            if (result != null)
            {
                comment = result.Comment;
            }

            return comment;
        }

        #endregion

        #region Dashboard
        /// <summary>
        /// The sets the dashboard counts over, narrowed to what the caller's permission scope
        /// reaches. A null restriction means no restriction — that is the All scope, and it must
        /// stay a no-op rather than an empty set.
        /// </summary>
        private (IQueryable<Employee> Employees, IQueryable<Asset> Assets, IQueryable<Allocation> Allocations)
            ScopedSources(IReadOnlyCollection<int>? employeeIds, IReadOnlyCollection<int>? assetIds)
        {
            IQueryable<Employee> employees = AppDbCxt.Employee.Where(e => e.Status != EmployeeStatus.Resigned);
            IQueryable<Asset> assets = AppDbCxt.Asset;
            IQueryable<Allocation> allocations = AppDbCxt.Allocation;

            if (employeeIds is not null)
            {
                var ids = employeeIds as List<int> ?? employeeIds.ToList();
                employees = employees.Where(e => ids.Contains(e.Id));
                allocations = allocations.Where(a => a.EmployeeId != null && ids.Contains(a.EmployeeId.Value));
            }

            if (assetIds is not null)
            {
                var ids = assetIds as List<int> ?? assetIds.ToList();
                assets = assets.Where(a => ids.Contains(a.Id));
            }

            return (employees, assets, allocations);
        }

        public async Task<DashboardStatics> GetLastStatics(
            IReadOnlyCollection<int>? employeeIds = null, IReadOnlyCollection<int>? assetIds = null)
        {
            var outcome = new DashboardStatics();
            try
            {
                var (employees, assets, allocations) = ScopedSources(employeeIds, assetIds);

                // The company list follows the employees: a scoped viewer's dashboard should not
                // name companies they cannot see a single person in.
                var companies = employeeIds is null
                    ? AppDbCxt.Company
                    : AppDbCxt.Company.Where(c => employees.Any(e => e.CompanyId == c.Id));

                outcome.CompanyCodes = await companies.Select(c => c.CompanyCode).Distinct().ToListAsync();
                outcome.Companies = await companies.CountAsync();
                outcome.Employees = await employees.CountAsync();
                outcome.Assets = await assets.CountAsync();
                outcome.Allocations = await allocations.CountAsync();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex.Message);
            }
            return outcome;

        }

        public async Task<MasterStatics> GetMasterStaticsEntires(
            IReadOnlyCollection<int>? employeeIds = null, IReadOnlyCollection<int>? assetIds = null)
        {
            MasterStatics data = new MasterStatics();
            data.CompaniesStatics = new List<CompaniesStatics>();
            data.AssetsStatics = new List<AssetsStatics>();
            data.EmployeeStatics = new List<EmployeeStatics>();
            data.AllocationStatics = new List<AllocationStatics>();
            bool getAllocation = true;

            var (employeeSource, assetSource, allocationSource) = ScopedSources(employeeIds, assetIds);

            // Retrieve all companies upfront and store them in memory
            var companies = employeeIds is null
                ? await AppDbCxt.Company.ToListAsync()
                : await AppDbCxt.Company.Where(c => employeeSource.Any(e => e.CompanyId == c.Id)).ToListAsync();
            var assetsData = await assetSource.ToListAsync();
            var employeeData = await employeeSource.ToListAsync();
            var allocationsData = await allocationSource.ToListAsync();

            var assetResult = from company in companies
                              join asset in assetSource
                                  on company.Id equals asset.CompanyId into assetGroup
                              select new
                              {
                                  CompanyCode = company.CompanyCode,
                                  AssetCount = assetGroup.Count()
                              };

            var employeeResult = from company in companies
                                 join employee in employeeSource
                                     on company.Id equals employee.CompanyId into employeeGroup
                                 select new
                                 {
                                     CompanyCode = company.CompanyCode,
                                     EmployeeCount = employeeGroup.Count()
                                 };

            var allocationResult = from company in companies
                                   join allocation in allocationSource
                                       on company.Id equals allocation.CompanyId into allocationGroup
                                   select new
                                   {
                                       CompanyCode = company.CompanyCode,
                                       AllocationCount = allocationGroup.Count()
                                   };

            var result = from asset in assetResult
                         join employee in employeeResult
                             on asset.CompanyCode equals employee.CompanyCode
                         join allocation in allocationResult
                             on asset.CompanyCode equals allocation.CompanyCode
                         select new
                         {
                             CompanyCode = asset.CompanyCode,
                             AssetCount = asset.AssetCount,
                             EmployeeCount = employee.EmployeeCount,
                             AllocationCount = allocation.AllocationCount
                         };

            foreach (var item in result)
            {
                // Find the corresponding Company entity in memory based on CompanyCode
                var company = companies.FirstOrDefault(c => c.CompanyCode == item.CompanyCode);

                CompaniesStatics companyStatics = new CompaniesStatics
                {
                    company = company,
                    CompanyCode = item.CompanyCode,
                    TotalEmployees = item.EmployeeCount,
                    TotalAssets = item.AssetCount,
                    TotalAllocations = item.AllocationCount
                };
                data.CompaniesStatics.Add(companyStatics);

                var assetsForCompany = assetsData.Where(a => a.CompanyId == company.Id).ToList();
                int totalAssets = item.AssetCount;
                int freeAssets = assetsForCompany.Count(o => o.Status == AllocationStatus.Free);
                int allocatedAssets = assetsForCompany.Count(o => o.Status == AllocationStatus.Allocated);
                int active = assetsForCompany.Count(o => o._AssetStatus == AssetStatus.Active);
                int discarded = assetsForCompany.Count(o => o._AssetStatus == AssetStatus.Discarded);

                AssetsStatics assetsStatics = new AssetsStatics
                {
                    asset = assetsForCompany,
                    CompanyCode = item.CompanyCode,
                    TotalAssets = totalAssets,
                    FreeAssets = freeAssets,
                    AllocatedAssets = allocatedAssets,
                    ActiveAssets = active,
                    DiscardedAssets = discarded
                };
                data.AssetsStatics.Add(assetsStatics);


                var employeeForCompany = employeeData.Where(a => a.CompanyId == company.Id).ToList();
                int totalEmployee = item.EmployeeCount;
                var employeeByDepartment = employeeForCompany
                    .GroupBy(e => e.Department)
                    .Select(g => new EmployeeByDepartment
                    {
                        Department = g.Key,
                        Count = g.Count()
                    })
                    .ToList();
                var employeeByStatus = employeeForCompany
                    .GroupBy(e => e.Status)
                    .Select(g => new EmployeeByStatus
                    {
                        Status = g.Key.ToString(),
                        Count = g.Count()
                    })
                    .ToList();

                EmployeeStatics employeeStatics = new EmployeeStatics
                {
                    employee = employeeForCompany,
                    CompanyCode = item.CompanyCode,
                    TotalEmployee = totalEmployee,
                    EmployeeByDepartment = employeeByDepartment,
                    EmployeeByStatus = employeeByStatus,
                };
                data.EmployeeStatics.Add(employeeStatics);


                if (getAllocation)
                {
                    var allocationsForCompany = allocationsData.Where(a => a.CompanyId == company.Id).ToList();
                    int totalAllocation = item.AllocationCount;
                    int temporaryAllocation = allocationsForCompany.Count(o => o.AllocationType == AllocationType.Temporary);
                    int permanentAllocation = allocationsForCompany.Count(o => o.AllocationType == AllocationType.Permanent);
                    AllocationStatics allocationStatics = new AllocationStatics
                    {
                        allocation = allocationsForCompany,
                        CompanyCode = item.CompanyCode,
                        TemporaryAlloction = allocationsData.Count(o => o.AllocationType == AllocationType.Temporary),
                        PermanentAlloction = allocationsData.Count(o => o.AllocationType == AllocationType.Permanent)
                    };
                    data.AllocationStatics.Add(allocationStatics);
                    //getAllocation = false;
                }
            }

            return data;
        }
        #endregion

        #region ReportGenerate
        public async Task<IEnumerable<AllocationLog>> GetAllAllocationLog()
        {
            List<AllocationLog> result = new List<AllocationLog>();

            result = await AppDbCxt.AllocationLog.ToListAsync();
            return result;
        }

        public async Task<IEnumerable<AllocationLog>> GetFilteredAllocationLogs(AllocationlogReportGenerate data)
        {
            var query = AppDbCxt.AllocationLog.AsQueryable();

            if (data.CompanyCode && data.CompanyCodeSelected != null && data.CompanyCodeSelected.Any())
            {
                query = query.Where(log => data.CompanyCodeSelected.Contains(log.CompanyCode));
            }

            if (data.AssetType && data.AssetTypeSelected != null && data.AssetTypeSelected.Any())
            {
                query = query.Where(log => data.AssetTypeSelected.Contains(log.AssetType));
            }

            if (data.Brand)
            {
                query = query.Include(log => log.AssetBrand);
            }

            if (data.Model)
            {
                query = query.Include(log => log.AssetModel);
            }

            try
            {
                var existingData = await query.ToListAsync();
                return existingData;
            }
            catch (Exception ex)
            {

                return null;
            }
        }
        #endregion


        #region Trasnfer
        public async Task<ApiResponse<Employee>> EmployeeTransfer(EmployeeTransferModel data)
        {
            int newEmpId = 0;
            var result = new ApiResponse<Employee>();

            if (data == null)
            {
                result.IsSuccess = false;
                result.Message = "Invalid transfer data.";
                return result;
            }

            // Everything below is checked before a single row is touched. A transfer resigns the
            // source employee and returns their assets before it inserts the new record, so a
            // failure discovered halfway through used to leave the person resigned in the company
            // they still work for, with no record in the one they moved to — and the retry then
            // failed differently, because the source no longer appears in the transfer screen's
            // (active-only) employee list.
            var source = await AppDbCxt.Employee.FirstOrDefaultAsync(a => a.Id == data.Id);
            if (source == null)
            {
                result.IsSuccess = false;
                result.Message = "The employee being transferred no longer exists.";
                return result;
            }

            var targetCompanyCode = (data.TargetCompanyCode ?? string.Empty).Trim().ToUpper();
            var targetCompany = await AppDbCxt.Company.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == data.TargetCompanyId
                                          || (c.CompanyCode != null && c.CompanyCode.ToUpper() == targetCompanyCode));
            if (targetCompany == null)
            {
                result.IsSuccess = false;
                result.Message = "The company being transferred to could not be found.";
                return result;
            }

            targetCompanyCode = (targetCompany.CompanyCode ?? targetCompanyCode).Trim().ToUpper();

            if (string.Equals(source.CompanyCode?.Trim(), targetCompanyCode, StringComparison.OrdinalIgnoreCase))
            {
                result.IsSuccess = false;
                result.Message = $"{source.EmployeeName} is already in {targetCompanyCode}.";
                return result;
            }

            // The screen suggests the new Employee ID from the employee list it loaded when it
            // opened — which is scoped, excludes nobody's resigned records reliably, and is stale
            // the moment anyone else adds an employee. An ID that is blank or already taken is
            // therefore ordinary, not exceptional: replace it with a live, collision-free one
            // rather than letting the unique index reject the insert.
            var requestedId = (data.NewEmployeeId ?? string.Empty).Trim();
            var newEmployeeId = await GenerateUniqueEmployeeIdAsync(
                targetCompanyCode, EmployeeStatus.Permanent, requestedId);

            var transferDate = data.TransferDate == default ? IndianStandardTime.Now : data.TransferDate;

            using var transaction = await AppDbCxt.Database.BeginTransactionAsync();
            try
            {
                {
                    var allocations = AppDbCxt.Allocation.Where(a => a.EmployeeId == data.Id).ToList();
                    if (allocations.Count > 0)
                    {
                        foreach (var allocation in allocations)
                        {
                            var response = await UnAllocation(allocation.Id);
                        }
                    }

                    var modEmployee = source;
                    {
                        modEmployee.DateOfLeaving = transferDate;
                        modEmployee.Status = EmployeeStatus.Resigned;
                        AppDbCxt.Update(modEmployee);
                        await AppDbCxt.SaveChangesAsync();

                        var key = SecureToken.Generate();
                        var returnUrl = $"/emp/{key}";

                        var employee = new Employee()
                        {
                            CompanyId = targetCompany.Id,
                            CompanyCode = targetCompanyCode,
                            EmployeeId = newEmployeeId,
                            EmployeeName = modEmployee.EmployeeName,
                            fatherName = modEmployee.fatherName,
                            Status = EmployeeStatus.Permanent,
                            EmailId = data.NewEmail,
                            MobileNumber = modEmployee.MobileNumber,
                            PermanentAddress = modEmployee.PermanentAddress,
                            PState = modEmployee.PState,
                            PCountry = modEmployee.PCountry,
                            PPin = modEmployee.PPin,
                            checkbox = modEmployee.checkbox,
                            CurrentAddress = modEmployee.CurrentAddress,
                            CState = modEmployee.CState,
                            CCountry = modEmployee.CCountry,
                            CPin = modEmployee.CPin,
                            DateOfBirth = modEmployee.DateOfBirth,
                            AadhaarNumber = modEmployee.AadhaarNumber,
                            PANNumber = modEmployee.PANNumber,
                            UANNo = modEmployee.UANNo,
                            EmpBankName = modEmployee.EmpBankName,
                            EmpAccountName = modEmployee.EmpAccountName,
                            EmpBankAccNumber = modEmployee.EmpBankAccNumber,
                            EmpBankIfsc = modEmployee.EmpBankIfsc,
                            EmergencyContactNumber = modEmployee.EmergencyContactNumber,
                            DateOfJoin = transferDate.AddDays(1),
                            DateOfLeaving = DateTime.MinValue,
                            Department = modEmployee.Department,
                            EmployeeEducation = modEmployee.EmployeeEducation,
                            EmployeeCategory = modEmployee.EmployeeCategory,
                            EmployeeEducationDetails = modEmployee.EmployeeEducationDetails,
                            ReportingTo = modEmployee.ReportingTo,
                            SecurityStamp = key,
                            ReturnUrl = returnUrl,
                            Designation = modEmployee.Designation
                        };

                        AppDbCxt.Employee.Add(employee);

                        var newCompany = await AppDbCxt.Company.FirstOrDefaultAsync(c => c.Id == targetCompany.Id);
                        if (newCompany != null) newCompany.EmployeeEngazedCount += 1;

                        await AppDbCxt.SaveChangesAsync(); // Save to get the generated Id
                        newEmpId = employee.Id;

                        if (allocations.Count > 0)
                        {
                            foreach (var allocation in allocations)
                            {
                                var newAllocation = new Allocation()
                                {
                                    AllocationType = allocation.AllocationType,
                                    IssueDate = IndianStandardTime.Now.AddDays(1),
                                    IssueTill = allocation.IssueTill,
                                    AssetId = allocation.AssetId,
                                    AssetModel = allocation.AssetModel,
                                    AssetType = allocation.AssetType,
                                    CompanyCode = allocation.CompanyCode,
                                    CompanyId = allocation.CompanyId,
                                    IsVerified = allocation.IsVerified,
                                    Responce = allocation.Responce,
                                    ReturnDate = allocation.ReturnDate,
                                    EmployeeId = employee.Id,
                                    EmployeeCompanyCode = employee.CompanyCode,
                                    EmployeeName = employee.EmployeeName,
                                    EmployeeEmail = employee.EmailId,
                                    BaseUrl = data.BaseUrl
                                };

                                var response = await UpsertAllocationAsync(newAllocation);
                            }
                        }

                        result.Result = employee;

                        var fileMapping = await AppDbCxt.EmployeeFilesMapping.FirstOrDefaultAsync(e => e.EmployeeId == data.Id);
                        if (fileMapping != null)
                        {
                            string Aadhaar = ReplaceFirstWordAfterHyphen(fileMapping.AadhaarFile, newEmployeeId);
                            string Pan = ReplaceFirstWordAfterHyphen(fileMapping.PanFile, newEmployeeId);
                            string BankPassBook = ReplaceFirstWordAfterHyphen(fileMapping.BankPassbookFile, newEmployeeId);
                            string Cert = ReplaceFirstWordAfterHyphen(fileMapping.CertificateFile, newEmployeeId);
                            string Profile = ReplaceFirstWordAfterHyphen(fileMapping.ProfilePhotoFile, newEmployeeId);
                            string Resume = ReplaceFirstWordAfterHyphen(fileMapping.ResumeFile, newEmployeeId);

                            // Copy the files on the file system
                            CopyFile(fileMapping.AadhaarFile, Aadhaar);
                            CopyFile(fileMapping.PanFile, Pan);
                            CopyFile(fileMapping.BankPassbookFile, BankPassBook);
                            CopyFile(fileMapping.CertificateFile, Cert);
                            CopyFile(fileMapping.ProfilePhotoFile, Profile);
                            CopyFile(fileMapping.ResumeFile, Resume);

                            var newFileMapping = new EmployeeFilesMapping
                            {
                                EmployeeId = newEmpId, // Use the newly generated Id
                                AadhaarFile = Aadhaar,
                                PanFile = Pan,
                                BankPassbookFile = BankPassBook,
                                CertificateFile = Cert,
                                ProfilePhotoFile = Profile,
                                ResumeFile = Resume
                            };

                            AppDbCxt.EmployeeFilesMapping.Add(newFileMapping);
                            await AppDbCxt.SaveChangesAsync();
                        }

                        await transaction.CommitAsync();

                        result.IsSuccess = true;
                        result.Message = newEmployeeId.Equals(requestedId, StringComparison.OrdinalIgnoreCase)
                            ? "Employee Data Transferred Successfully"
                            : $"Employee Data Transferred Successfully. Employee ID {newEmployeeId} was assigned"
                              + (string.IsNullOrWhiteSpace(requestedId) ? "." : $" because {requestedId} was already in use in {targetCompanyCode}.");
                    }
                }
            }
            catch (Exception ex)
            {
                // Nothing is left half-done: the source stays active with their assets, so the
                // transfer can simply be tried again once the reason is dealt with.
                await transaction.RollbackAsync();

                // The rollback undid the rows, not the change tracker: the source employee is still
                // held in memory as Resigned, and the next SaveChanges on this request's context
                // would write that back on its own.
                AppDbCxt.ChangeTracker.Clear();

                Logger?.LogError(ex, "Transferring employee {EmployeeId} to {CompanyCode} failed.", data.Id, targetCompanyCode);

                result.IsSuccess = false;
                result.Result = null;
                result.Message = $"The transfer could not be completed and nothing was changed. {ex.Explain()}";
                return result;
            }
            return result;
        }


        private void CopyFile(string oldFileName, string newFileName)
        {
            if (string.IsNullOrEmpty(oldFileName) || string.IsNullOrEmpty(newFileName)) return;

            try
            {
                string path;
                //#if DEBUG
                path = Directory.GetParent(Directory.GetCurrentDirectory()).Parent.FullName + "\\AssetManagement\\Client\\wwwroot\\EmployeesZone";
                //#else
                //        path = Path.Combine(env.ContentRootPath, "wwwroot", "EmployeesZone");
                //#endif

                string oldFilePath = Path.Combine(path, oldFileName);
                string newFilePath = Path.Combine(path, newFileName);

                if (File.Exists(oldFilePath))
                {
                    File.Copy(oldFilePath, newFilePath);
                }
            }
            catch (Exception ex)
            {
                // Log or handle the error as needed
            }
        }

        private string ReplaceFirstWordAfterHyphen(string input, string replacement)
        {
            // An employee with no document uploaded has null file names, and this used to throw on
            // the first of them — after the transfer had already been written — so a transfer that
            // had in fact succeeded was reported to the user as a failure.
            if (string.IsNullOrEmpty(input)) return string.Empty;

            // Split the input string by hyphens
            string[] parts = input.Split('-');

            // Trim whitespace from each part
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = parts[i].Trim();
            }

            // Check if there are enough parts to replace the first word after the first hyphen
            if (parts.Length > 1)
            {
                // Replace the first word after the first hyphen with the replacement string
                parts[1] = replacement;
            }

            // Join the parts back together with hyphens and return the result
            return string.Join(" - ", parts);
        }



        public async Task<ApiResponse<Asset>> AssetTransfer(AssetTransferModel data)
        {
            var result = new ApiResponse<Asset>();

            try
            {
                if (data != null)
                {
                    var allocation = AppDbCxt.Allocation.Where(a => a.AssetId == data.AssetID).FirstOrDefault();
                    if (allocation != null)
                    {
                        var responce = await UnAllocation(allocation.Id);
                    }

                    var modAsset = await AppDbCxt.Asset.FirstOrDefaultAsync(a => a.Id == data.AssetID);
                    if (modAsset != null)
                    {
                        modAsset.CompanyId = data.TargetCompanyId;
                        modAsset.CompanyCode = data.TargetCompanyCode;
                        AppDbCxt.Update(modAsset);
                        await AppDbCxt.SaveChangesAsync();

                        if (allocation != null)
                        {
                            var NewAllocation = new Allocation();
                            NewAllocation.AllocationType = allocation.AllocationType;
                            NewAllocation.IssueDate = IndianStandardTime.Now.AddDays(1);
                            NewAllocation.IssueTill = allocation.IssueTill;
                            NewAllocation.AssetId = allocation.AssetId;
                            NewAllocation.AssetModel = allocation.AssetModel;
                            NewAllocation.AssetType = allocation.AssetType;
                            NewAllocation.CompanyCode = modAsset.CompanyCode;
                            NewAllocation.CompanyId = modAsset.CompanyId;

                            NewAllocation.IsVerified = allocation.IsVerified;
                            NewAllocation.Responce = allocation.Responce;
                            NewAllocation.ReturnDate = allocation.ReturnDate;

                            NewAllocation.EmployeeId = allocation.EmployeeId;
                            NewAllocation.EmployeeCompanyCode = allocation.EmployeeCompanyCode;
                            NewAllocation.EmployeeName = allocation.EmployeeName;
                            NewAllocation.EmployeeEmail = allocation.EmployeeEmail;
                            NewAllocation.BaseUrl = data.BaseUrl;

                            var responce = await UpsertAllocationAsync(NewAllocation);
                        }


                        result.Result = modAsset;
                        result.IsSuccess = true;
                        result.Message = "Asset Data Transfered Successfully";
                        return result;
                    }
                }
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;
                return result;
            }
            return result;
        }
        #endregion

        #region Custom Report
        public async Task<ReportFilters> GetEmployeeReportFileters()
        {
            var result = new List<string>();
            ReportFilters reportFilters = new ReportFilters();

            var manager = AppDbCxt.Employee.Select(o => o.ReportingTo).ToHashSet().Where(o => !o.Equals("")).ToList();
            var location = AppDbCxt.Employee.Select(o => o.PState).ToHashSet().Where(o => !o.Equals("")).ToList();
            var designation = AppDbCxt.Employee.Select(o => o.Designation).ToHashSet().Where(o => !o.Equals("")).ToList();
            //var branch = AppDbCxt.Employee.Select(o => o.).ToHashSet().Where(o => !o.Equals("")).ToList();
            reportFilters.Managers = manager;
            reportFilters.Locations = location;
            reportFilters.Designations = designation;
            //reportFilters.Branches = brach;
            return reportFilters;
        }

        public async Task<List<Employee>> GetFilteredEmployeeReport(EmployeeFilterModel model)
        {
            var result = new List<Employee>();
            try
            {
                var employeeData = AppDbCxt.Employee.ToList();
                if (model.EmployeeStatus == "Resigned")
                    employeeData = employeeData.Where(c => c.Status == EmployeeStatus.Resigned).ToList();
                if (model.EmployeeStatus == "Active")
                    employeeData = employeeData.Where(c => c.Status == EmployeeStatus.Permanent || c.Status == EmployeeStatus.Probation || c.Status == EmployeeStatus.Temporary).ToList();
                if (model.Company != null)
                    employeeData = employeeData.Where(c => c.CompanyCode == model.Company).ToList();

                if (model.Designation != null)
                    employeeData = employeeData.Where(c => c.Designation == model.Designation).ToList();

                if (model.ManagerName != null)
                    employeeData = employeeData.Where(c => c.ReportingTo == model.ManagerName).ToList();

                if (model.Location != null)
                    employeeData = employeeData.Where(c => c.PState == model.Location).ToList();

                if (model.JoinDateStart != DateTime.MinValue && model.JoinDateEnd != DateTime.MinValue)
                {
                    employeeData = employeeData.Where(o => o.DateOfJoin >= model.JoinDateStart && o.DateOfJoin <= model.JoinDateEnd).ToList();
                }

                if (model.ResignDateStart != DateTime.MinValue && model.ResignDateEnd != DateTime.MinValue)
                {
                    employeeData = employeeData.Where(o => o.DateOfLeaving >= model.ResignDateStart && o.DateOfLeaving <= model.ResignDateEnd).ToList();
                }

                var employeesWithSkills = employeeData
                    .GroupJoin(
                        AppDbCxt.EmployeeSkillMapping,
                        employee => employee.Id,
                        mapping => mapping.EmployeeId,
                        (employee, mappings) => new { Employee = employee, Mappings = mappings }
                    )
                    .SelectMany(
                        x => x.Mappings.DefaultIfEmpty(),
                        (employee, mapping) => new { Employee = employee.Employee, Mapping = mapping }
                    )
                    .GroupJoin(
                        AppDbCxt.EmployeeSkills,
                        x => x.Mapping?.EmployeeSkillId,
                        skill => skill.Id,
                        (x, skills) => new { Employee = x.Employee, Skills = skills }
                    )
                    .SelectMany(
                        x => x.Skills.DefaultIfEmpty(),
                        (employee, skill) => new { Employee = employee.Employee, Skill = skill != null ? skill.Skill : string.Empty }
                    )
                    .GroupBy(
                        x => new
                        {
                            x.Employee.Id,
                            x.Employee.CompanyId,
                            x.Employee.CompanyCode,
                            x.Employee.EmployeeId,
                            x.Employee.EmployeeName,
                            x.Employee.Status,
                            x.Employee.EmailId,
                            x.Employee.ExternalEmailId,
                            x.Employee.MobileNumber,
                            x.Employee.PermanentAddress,
                            x.Employee.PCountry,
                            x.Employee.PState,
                            x.Employee.PPin,
                            x.Employee.AadhaarNumber,
                            x.Employee.PANNumber,
                            x.Employee.UANNo,
                            x.Employee.EmergencyContactNumber,
                            x.Employee.EmployeeEducation,
                            x.Employee.EmployeeEducationDetails,
                            x.Employee.EmployeeCategory,
                            x.Employee.Department,
                            x.Employee.DateOfBirth,
                            x.Employee.DateOfJoin,
                            x.Employee.DateOfLeaving,
                            x.Employee.Designation,
                            x.Employee.ReportingTo,
                            x.Employee.fatherName,
                            x.Employee.EmpBankName,
                            x.Employee.EmpBankAccNumber,
                            x.Employee.EmpBankIfsc,
                            x.Employee.OtherSkills,
                            x.Employee.CurrentAddress,
                            x.Employee.Gender,
                            x.Employee.MaritalStatus,

                        },
                        (key, skills) => new
                        {
                            Employee = key,
                            Skills = string.Join(", ", skills.Select(x => x.Skill).Where(skill => !string.IsNullOrEmpty(skill)))
                        }
                    )
                    .ToList();

                result = employeesWithSkills.Select(anonymousType => new Employee
                {
                    Id = anonymousType.Employee.Id,
                    CompanyId = anonymousType.Employee.CompanyId,
                    CompanyCode = anonymousType.Employee.CompanyCode,
                    EmployeeId = anonymousType.Employee.EmployeeId,
                    EmployeeName = anonymousType.Employee.EmployeeName,
                    Status = anonymousType.Employee.Status,
                    EmailId = anonymousType.Employee.EmailId,
                    ExternalEmailId = anonymousType.Employee.ExternalEmailId,
                    MobileNumber = anonymousType.Employee.MobileNumber,
                    PermanentAddress = anonymousType.Employee.PermanentAddress,
                    PCountry = anonymousType.Employee.PCountry,
                    PState = anonymousType.Employee.PState,
                    PPin = anonymousType.Employee.PPin,
                    AadhaarNumber = anonymousType.Employee.AadhaarNumber,
                    PANNumber = anonymousType.Employee.PANNumber,
                    UANNo = anonymousType.Employee.UANNo,
                    EmergencyContactNumber = anonymousType.Employee.EmergencyContactNumber,
                    EmployeeEducation = anonymousType.Employee.EmployeeEducation,
                    EmployeeEducationDetails = anonymousType.Employee.EmployeeEducationDetails,
                    EmployeeCategory = anonymousType.Employee.EmployeeCategory,
                    Department = anonymousType.Employee.Department,
                    DateOfBirth = anonymousType.Employee.DateOfBirth,
                    DateOfJoin = anonymousType.Employee.DateOfJoin,
                    DateOfLeaving = anonymousType.Employee.DateOfLeaving,
                    Designation = anonymousType.Employee.Designation,
                    ReportingTo = anonymousType.Employee.ReportingTo,
                    fatherName = anonymousType.Employee.fatherName,
                    EmpBankName = anonymousType.Employee.EmpBankName,
                    EmpBankAccNumber = anonymousType.Employee.EmpBankAccNumber,
                    EmpBankIfsc = anonymousType.Employee.EmpBankIfsc,
                    OtherSkills = anonymousType.Employee.OtherSkills,
                    CurrentAddress = anonymousType.Employee.CurrentAddress,
                    Gender = anonymousType.Employee.Gender,
                    MaritalStatus = anonymousType.Employee.MaritalStatus,
                    Skills = anonymousType.Skills,
                })
                .ToList();

                // Highest Qualification: if the employee has structured education, use the
                // highest level; otherwise keep the legacy free-text EmployeeEducation value.
                var highestLevelByEmployee = AppDbCxt.EmployeeEducationDetail
                    .GroupBy(e => e.EmployeeId)
                    .Select(g => new { EmployeeId = g.Key, MaxLevel = g.Max(x => (int)x.Level) })
                    .ToList()
                    .ToDictionary(x => x.EmployeeId, x => x.MaxLevel);

                foreach (var emp in result)
                {
                    if (highestLevelByEmployee.TryGetValue(emp.Id, out var level))
                    {
                        emp.EmployeeEducation = level switch
                        {
                            0 => "10th",
                            1 => "12th",
                            2 => "Graduation",
                            3 => "Post Graduation",
                            _ => emp.EmployeeEducation
                        };
                    }
                }

                if (model.Skills != null && model.Skills.Any())
                {
                    //result = result
                    //    .Where(employee =>
                    //    {
                    //        // Split the Skills property by commas
                    //        var employeeSkills = employee.Skills.Split(',');

                    //        // Check if any of the specified skills are in the employee's skills
                    //        return model.Skills.Any(skill => employeeSkills.Contains(skill.Trim()));
                    //    })
                    //    .ToList();

                    if (model.Skills != null && model.Skills.Any())
                    {
                        result = result
                            .Where(employee => model.Skills.Any(skill => employee.Skills.Contains(skill)))
                            .ToList();
                    }

                }




            }
            catch (Exception ex)
            {

            }
            return result;

        }

        public async Task<AssetReportFilters> GetAssetReportFilters()
        {
            AssetReportFilters reportFilters = new AssetReportFilters();

            var assets = AppDbCxt.Asset;

            reportFilters.AssetType = await assets
                .Select(o => new assetType
                {
                    CompanyCode = o.CompanyCode,
                    AssetTypeName = o.AssetType
                })
                .Where(b => !string.IsNullOrWhiteSpace(b.AssetTypeName))
                .Distinct()
                .ToListAsync();

            reportFilters.Brand = await assets
                .Select(o => new brand
                {
                    BrandName = o.Brand,
                    AssetType = o.AssetType
                })
                .Where(b => !string.IsNullOrWhiteSpace(b.BrandName))
                .Distinct()
                .ToListAsync();

            reportFilters.Model = await assets
                .Select(o => new model
                {
                    Brand = o.Brand,
                    ModelName = o.Model
                })
                .Where(b => !string.IsNullOrWhiteSpace(b.ModelName))
                .Distinct()
                .ToListAsync();

            return reportFilters;
        }


        public async Task<List<Asset>> GetFilteredAssetReport(AssetFilterModel model)
        {
            var result = new List<Asset>();
            try
            {
                // Query to join Asset, Allocation, and Employee tables
                var assetData = from ast in AppDbCxt.Asset
                                join alloc in AppDbCxt.Allocation on ast.Id equals alloc.AssetId into allocGroup
                                from alloc in allocGroup.DefaultIfEmpty() // Left join for Allocation
                                join emp in AppDbCxt.Employee on alloc.EmployeeId equals emp.Id into empGroup
                                from emp in empGroup.DefaultIfEmpty() // Left join for Employee
                                select new Asset
                                {
                                    Id = ast.Id,
                                    CompanyId = ast.CompanyId,
                                    CompanyCode = ast.CompanyCode,
                                    AssetTypeId = ast.AssetTypeId,
                                    AssetType = ast.AssetType,
                                    SubAssetType = ast.SubAssetType,
                                    Brand = ast.Brand,
                                    Model = ast.Model,
                                    SerialNumber = ast.SerialNumber,
                                    Description = ast.Description,
                                    MacAddress = ast.MacAddress,
                                    AcquireDate = ast.AcquireDate,
                                    VendorName = ast.VendorName,
                                    VendorContact = ast.VendorContact,
                                    HasWarranty = ast.HasWarranty,
                                    WarrantyStartDate = ast.WarrantyStartDate,
                                    WarrantyEndDate = ast.WarrantyEndDate,
                                    ImagePath = ast.ImagePath,
                                    DiscardDate = ast.DiscardDate,
                                    Status = ast.Status,
                                    IsEngazed = ast.IsEngazed,
                                    _AssetStatus = ast._AssetStatus,
                                    // Add employee details if they exist, otherwise default to empty
                                    EmployeeId = emp != null ? emp.Id.ToString() : string.Empty,
                                    EmployeeEmail = emp != null ? emp.EmailId : string.Empty,
                                    EmployeeName = emp != null ? emp.EmployeeName : "Unassigned"
                                };

                // Apply filters based on the model input
                if (model.Company != null)
                    assetData = assetData.Where(c => c.CompanyCode == model.Company);

                if (model.AssetType != null)
                    assetData = assetData.Where(c => c.AssetType == model.AssetType);

                if (model.Brand != null)
                    assetData = assetData.Where(c => c.Brand == model.Brand);

                if (model.Model != null)
                    assetData = assetData.Where(c => c.Model == model.Model);

                if (model.Status != null)
                    assetData = assetData.Where(c => c.Status == model.Status);

                if (model.AquireDateStart != DateTime.MinValue && model.AquireDateEnd != DateTime.MinValue)
                {
                    assetData = assetData.Where(o => o.AcquireDate >= model.AquireDateStart && o.AcquireDate <= model.AquireDateEnd);
                }

                if (model.DiscardDateStart != DateTime.MinValue && model.DiscardDateEnd != DateTime.MinValue)
                {
                    assetData = assetData.Where(o => o.DiscardDate >= model.DiscardDateStart && o.DiscardDate <= model.DiscardDateEnd);
                }

                result = await assetData.ToListAsync();
            }
            catch (Exception ex)
            {
                // Handle exceptions as needed
            }

            return result;
        }

        #endregion

        #region Temporary
        public async Task<ApiResponse<Employee>> EmployeeInsuranceByKey(string key)
        {
            var result = new ApiResponse<Employee>();
            try
            {
                var data = AppDbCxt.Employee.Include(o => o.EmployeeInsurance).FirstOrDefault(o => o.SecurityStamp == key);
                if (data == null)
                {
                    result.Message = "You have already Updated your details";
                    return result;
                }

                result.Result = data;
                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = ex.Message;
            }
            return result;
        }


        public async Task<ApiResponse<string>> ChangeReturnUrl()
        {
            var result = new ApiResponse<string>();
            try
            {
                // Update Employee ReturnUrl
                var employees = await AppDbCxt.Employee.ToListAsync();
                foreach (var e in employees)
                {
                    if (!string.IsNullOrEmpty(e.ReturnUrl))
                    {
                        e.ReturnUrl = e.ReturnUrl.Replace("assetmanagementapplication.azurewebsites.net", "credenthr.credentinfotech.com")
                                                 .Replace("asset.credentinfotech.com", "credenthr.credentinfotech.com");
                        AppDbCxt.Employee.Update(e);
                    }
                }

                // Update Allocation ReturnUrl
                var allocations = await AppDbCxt.Allocation.ToListAsync();
                foreach (var a in allocations)
                {
                    if (!string.IsNullOrEmpty(a.ReturnUrl))
                    {
                        a.ReturnUrl = a.ReturnUrl.Replace("assetmanagementapplication.azurewebsites.net", "credenthr.credentinfotech.com")
                                                 .Replace("asset.credentinfotech.com", "credenthr.credentinfotech.com");
                        AppDbCxt.Allocation.Update(a);
                    }
                }

                // Update EmployeeOnboarding ReturnUrl
                var employeeOnboardings = await AppDbCxt.EmployeeOnboarding.ToListAsync();
                foreach (var eo in employeeOnboardings)
                {
                    if (!string.IsNullOrEmpty(eo.ReturnUrl))
                    {
                        eo.ReturnUrl = eo.ReturnUrl.Replace("assetmanagementapplication.azurewebsites.net", "credenthr.credentinfotech.com")
                                                   .Replace("asset.credentinfotech.com", "credenthr.credentinfotech.com");
                        AppDbCxt.EmployeeOnboarding.Update(eo);
                    }
                }

                // Save changes asynchronously
                await AppDbCxt.SaveChangesAsync();

                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                result.Message = $"An error occurred while updating ReturnUrl: {ex.Message}";
                result.IsSuccess = false;
            }
            return result;
        }

        #endregion
    }
}
