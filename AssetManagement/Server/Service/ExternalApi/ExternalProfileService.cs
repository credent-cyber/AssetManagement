using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace AssetManagement.Server.Service.ExternalApi
{
    /// <summary>
    /// Builds the rich <see cref="ExternalUserProfile"/> returned to external
    /// consumers by joining the Employee record (matched by email) with the
    /// profile photo and the resolved reporting manager.
    /// </summary>
    public class ExternalProfileService
    {
        private readonly AppDbContext _db;
        private readonly IConfiguration _config;
        private readonly AssetManagement.Server.Security.ReportingLineService _reportingLines;
        private readonly Microsoft.AspNetCore.Hosting.IWebHostEnvironment? _env;

        /// <summary>Signs avatar URLs. The mobile app draws them with an image component that
        /// cannot send credentials, so the URL carries its own authority.</summary>
        private readonly AssetManagement.Server.Security.PrivateFileUrl _fileUrl;

        public ExternalProfileService(
            AppDbContext db,
            IConfiguration config,
            AssetManagement.Server.Security.ReportingLineService reportingLines,
            Microsoft.AspNetCore.Hosting.IWebHostEnvironment? env = null,
            AssetManagement.Server.Security.PrivateFileUrl? fileUrl = null)
        {
            _fileUrl = fileUrl ?? AssetManagement.Server.Security.PrivateFileUrl.Ephemeral();
            _db = db;
            _config = config;
            _reportingLines = reportingLines;
            _env = env;
        }

        private string PublicAssetBaseUrl =>
            (_config.GetValue<string>("ExternalApi:PublicAssetBaseUrl")
             ?? "https://credenthr.credentinfotech.com").TrimEnd('/');

        private const int MaxPhotoBytes = 10 * 1024 * 1024; // 10 MB limit for mobile uploads

        /// <summary>
        /// Decodes a base64 profile image, validates its format, writes it to wwwroot/EmployeesZone
        /// under a unique filename, and updates the EmployeeFilesMapping record.
        /// </summary>
        public async Task<(bool Success, string? Error, string? PhotoUrl, string? FileName)> UpdateProfilePhotoAsync(
            Employee employee, string? base64OrDataUri)
        {
            if (employee == null)
                return (false, "Employee not found.", null, null);

            if (string.IsNullOrWhiteSpace(base64OrDataUri))
                return (false, "No image data provided.", null, null);

            var comma = base64OrDataUri.IndexOf(',');
            var raw = comma >= 0 ? base64OrDataUri[(comma + 1)..] : base64OrDataUri;

            byte[] bytes;
            try
            {
                bytes = System.Convert.FromBase64String(raw.Trim());
            }
            catch
            {
                return (false, "The image data is invalid.", null, null);
            }

            if (bytes.Length == 0)
                return (false, "The image is empty.", null, null);

            if (bytes.Length > MaxPhotoBytes)
                return (false, "The image exceeds the 10 MB limit.", null, null);

            var ext = SniffImage(bytes);
            if (ext is null)
                return (false, "The photo must be a valid JPEG, PNG, or WebP image.", null, null);

            var root = _env != null && !string.IsNullOrWhiteSpace(_env.WebRootPath)
                ? _env.WebRootPath
                : (_env != null ? System.IO.Path.Combine(_env.ContentRootPath, "wwwroot") : System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "wwwroot"));

            var zoneRoot = System.IO.Path.Combine(root, "EmployeesZone");
            System.IO.Directory.CreateDirectory(zoneRoot);

            var suffix = System.Guid.NewGuid().ToString("N")[..8];
            var storedFileName = $"emp_{employee.Id}_{System.DateTime.UtcNow:yyyyMMddHHmmss}_{suffix}{ext}";
            var targetPath = System.IO.Path.Combine(zoneRoot, storedFileName);

            await System.IO.File.WriteAllBytesAsync(targetPath, bytes);

            // Update or insert EmployeeFilesMapping
            var mapping = await _db.EmployeeFilesMapping.FirstOrDefaultAsync(f => f.EmployeeId == employee.Id);
            if (mapping == null)
            {
                mapping = new EmployeeFilesMapping
                {
                    EmployeeId = employee.Id,
                    ProfilePhotoFile = storedFileName
                };
                _db.EmployeeFilesMapping.Add(mapping);
            }
            else
            {
                mapping.ProfilePhotoFile = storedFileName;
                _db.EmployeeFilesMapping.Update(mapping);
            }

            await _db.SaveChangesAsync();

            var photoUrl = _fileUrl.Signed(PublicAssetBaseUrl, "EmployeesZone", storedFileName);
            return (true, null, photoUrl, storedFileName);
        }

        private static string? SniffImage(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return ".jpg";
            if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return ".png";
            if (bytes.Length >= 12 && bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
                bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50) return ".webp";
            if (bytes.Length >= 6 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return ".gif";
            return null;
        }

        /// <summary>
        /// Assembles a profile for the employee whose <c>EmailId</c> matches
        /// <paramref name="email"/>. Returns null if no employee record exists.
        /// </summary>
        public async Task<ExternalUserProfile?> BuildByEmailAsync(string email, IEnumerable<string> roles)
        {
            if (string.IsNullOrWhiteSpace(email))
                return null;

            var normalized = email.Trim().ToLower();
            var emp = await _db.Employee.AsNoTracking()
                .Where(e =>
                    (e.EmailId != null && e.EmailId.Trim().ToLower() == normalized) ||
                    (e.ExternalEmailId != null && e.ExternalEmailId.Trim().ToLower() == normalized) ||
                    (e.EmployeeId != null && e.EmployeeId.Trim().ToLower() == normalized))
                .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                .ThenByDescending(e => e.DateOfJoin)
                .ThenByDescending(e => e.Id)
                .FirstOrDefaultAsync();

            if (emp == null)
                return null;

            return await BuildFromEmployeeAsync(emp, roles);
        }

        /// <summary>Assembles a profile for the employee with the given employee code.</summary>
        public async Task<ExternalUserProfile?> BuildByEmployeeCodeAsync(string employeeCode, IEnumerable<string> roles)
        {
            if (string.IsNullOrWhiteSpace(employeeCode))
                return null;

            var code = employeeCode.Trim();
            var emp = await _db.Employee.AsNoTracking()
                .Where(e => e.EmployeeId == code)
                .OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0)
                .ThenByDescending(e => e.DateOfJoin)
                .ThenByDescending(e => e.Id)
                .FirstOrDefaultAsync();

            if (emp == null)
                return null;

            return await BuildFromEmployeeAsync(emp, roles);
        }

        /// <summary>
        /// Returns a page of employee profiles for the roster endpoint. Photos and
        /// managers are resolved in batched queries (no N+1). Roles are omitted
        /// here (they are per-login-account, not per-employee).
        /// </summary>
        public async Task<PagedProfiles> BuildRosterAsync(string? search, int page, int pageSize)
        {
            page = page < 1 ? 1 : page;
            pageSize = pageSize < 1 ? 25 : (pageSize > 1000 ? 1000 : pageSize);

            var query = _db.Employee.AsNoTracking()
                .Where(e => e.Status != EmployeeStatus.Resigned)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLower();
                query = query.Where(e =>
                    e.EmployeeName.ToLower().Contains(s) ||
                    e.EmployeeId.ToLower().Contains(s) ||
                    e.EmailId.ToLower().Contains(s) ||
                    (e.Designation != null && e.Designation.ToLower().Contains(s)) ||
                    (e.Department != null && e.Department.ToLower().Contains(s)));
            }

            var total = await query.CountAsync();

            var employees = await query
                .OrderBy(e => e.EmployeeName)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            // Batch: photos for this page's employees.
            var empIds = employees.Select(e => e.Id).ToList();
            var photoMap = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => empIds.Contains(f.EmployeeId))
                .ToDictionaryAsync(f => f.EmployeeId, f => f.ProfilePhotoFile);

            // Batch: the manager each row reports to, resolved through the same precedence as the
            // single-profile endpoint (linked id, then employee code, email or name).
            var managers = await _reportingLines.ResolveManagersAsync(employees);

            var items = employees.Select(emp =>
            {
                photoMap.TryGetValue(emp.Id, out var photoFile);
                var photoUrl = string.IsNullOrWhiteSpace(photoFile)
                    ? string.Empty
                    : _fileUrl.Signed(PublicAssetBaseUrl, "EmployeesZone", photoFile);

                managers.TryGetValue(emp.Id, out var resolved);

                ManagerInfo? manager = null;
                if (resolved.Manager != null)
                {
                    var mgr = resolved.Manager;
                    manager = new ManagerInfo
                    {
                        EmployeeId = mgr.Id,
                        EmployeeCode = mgr.EmployeeId,
                        Name = mgr.EmployeeName,
                        Email = mgr.EmailId,
                        MobileNumber = mgr.MobileNumber,
                        Designation = mgr.Designation ?? string.Empty,
                        Department = mgr.Department ?? string.Empty,
                        Source = resolved.Source
                    };
                }
                else if (!string.IsNullOrWhiteSpace(emp.ReportingTo))
                {
                    manager = new ManagerInfo { Name = emp.ReportingTo.Trim(), Source = resolved.Source };
                }

                return new ExternalUserProfile
                {
                    EmployeeId = emp.Id,
                    EmployeeCode = emp.EmployeeId,
                    FullName = emp.EmployeeName,
                    Email = emp.EmailId,
                    ExternalEmail = emp.ExternalEmailId ?? string.Empty,
                    MobileNumber = emp.MobileNumber,
                    Gender = emp.Gender.ToString(),
                    MaritalStatus = emp.MaritalStatus.ToString(),
                    DateOfBirth = emp.DateOfBirth,
                    Designation = emp.Designation ?? string.Empty,
                    Department = emp.Department ?? string.Empty,
                    DateOfJoining = emp.DateOfJoin,
                    Status = emp.Status.ToString(),
                    CompanyCode = emp.CompanyCode ?? string.Empty,
                    ProfilePhotoUrl = photoUrl,
                    IsFieldEmployee = emp.IsFieldEmployee,
                    IsFlexibleTiming = emp.IsFlexibleTiming,
                    Manager = manager
                };
            }).ToList();

            return new PagedProfiles
            {
                Items = items,
                Page = page,
                PageSize = pageSize,
                Total = total,
                TotalPages = (int)System.Math.Ceiling(total / (double)pageSize)
            };
        }

        private async Task<ExternalUserProfile> BuildFromEmployeeAsync(Employee emp, IEnumerable<string> roles)
        {
            // Profile photo (keyed by Employee.Id in EmployeeFilesMapping).
            var photoFile = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => f.EmployeeId == emp.Id)
                .Select(f => f.ProfilePhotoFile)
                .FirstOrDefaultAsync();

            var photoUrl = string.IsNullOrWhiteSpace(photoFile)
                ? string.Empty
                : _fileUrl.Signed(PublicAssetBaseUrl, "EmployeesZone", photoFile);

            // Manager: whoever the reporting line points at. Resolved centrally because the stored
            // value is an employee code on most rows, an email on some and a name on others —
            // matching only one of those shapes is how this used to come back empty.
            var (mgr, source) = await _reportingLines.ResolveManagerAsync(emp);

            ManagerInfo? manager = null;
            if (mgr != null)
            {
                manager = new ManagerInfo
                {
                    EmployeeId = mgr.Id,
                    EmployeeCode = mgr.EmployeeId,
                    Name = mgr.EmployeeName,
                    Email = mgr.EmailId,
                    MobileNumber = mgr.MobileNumber,
                    Designation = mgr.Designation ?? string.Empty,
                    Department = mgr.Department ?? string.Empty,
                    Source = source
                };
            }
            else if (!string.IsNullOrWhiteSpace(emp.ReportingTo))
            {
                // A reporting line that names somebody who is not an employee. Surfaced as stored
                // rather than dropped, so the app can show what the record actually says.
                manager = new ManagerInfo { Name = emp.ReportingTo.Trim(), Source = source };
            }

            return new ExternalUserProfile
            {
                EmployeeId = emp.Id,
                EmployeeCode = emp.EmployeeId,
                FullName = emp.EmployeeName,
                Email = emp.EmailId,
                ExternalEmail = emp.ExternalEmailId ?? string.Empty,
                MobileNumber = emp.MobileNumber,
                Gender = emp.Gender.ToString(),
                MaritalStatus = emp.MaritalStatus.ToString(),
                DateOfBirth = emp.DateOfBirth,
                Designation = emp.Designation ?? string.Empty,
                Department = emp.Department ?? string.Empty,
                DateOfJoining = emp.DateOfJoin,
                Status = emp.Status.ToString(),
                CompanyCode = emp.CompanyCode ?? string.Empty,
                ProfilePhotoUrl = photoUrl,
                IsFieldEmployee = emp.IsFieldEmployee,
                IsFlexibleTiming = emp.IsFlexibleTiming,
                Roles = roles?.Where(r => !string.IsNullOrWhiteSpace(r)).ToList() ?? new List<string>(),
                Manager = manager
            };
        }
    }
}
