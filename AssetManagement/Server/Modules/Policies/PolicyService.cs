using System.Security.Claims;
using AssetManagement.DataContext;
using AssetManagement.Dto.Modules.Policies;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Shared.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Policies
{
    public sealed class PolicyService
    {
        private readonly AppDbContext _db;
        private readonly PolicyStorageService _storage;
        private readonly CurrentEmployeeAccessor _currentEmployee;
        private readonly PermissionResolver _permissions;
        private readonly ILogger<PolicyService> _logger;

        public PolicyService(
            AppDbContext db,
            PolicyStorageService storage,
            CurrentEmployeeAccessor currentEmployee,
            PermissionResolver permissions,
            ILogger<PolicyService> logger)
        {
            _db = db;
            _storage = storage;
            _currentEmployee = currentEmployee;
            _permissions = permissions;
            _logger = logger;
        }

        private static string GetActorIdentifier(ClaimsPrincipal user) =>
            user.FindFirstValue(ClaimTypes.Email)
            ?? user.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
            ?? user.FindFirstValue(ClaimTypes.Name)
            ?? user.Identity?.Name
            ?? "System";

        private static string ResolveCategory(string? category)
        {
            if (string.IsNullOrWhiteSpace(category))
                return PolicyCategories.Other;

            var match = PolicyCategories.All.FirstOrDefault(c =>
                string.Equals(c, category.Trim(), StringComparison.OrdinalIgnoreCase));
            return match ?? throw new InvalidOperationException($"Invalid policy category '{category}'.");
        }

        private async Task<string?> ResolveCompanyCodeAsync(string? companyCode)
        {
            if (string.IsNullOrWhiteSpace(companyCode) ||
                string.Equals(companyCode.Trim(), "ALL", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var trimmed = companyCode.Trim();
            var match = await _db.Company.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CompanyCode.ToLower() == trimmed.ToLower());

            if (match is null)
                throw new InvalidOperationException($"Company '{trimmed}' does not exist.");

            return match.CompanyCode;
        }

        private static bool AppliesToCompany(string? policyCompanyCode, string? employeeCompanyCode)
        {
            if (string.IsNullOrWhiteSpace(policyCompanyCode))
                return true;

            if (string.IsNullOrWhiteSpace(employeeCompanyCode))
                return false;

            return string.Equals(policyCompanyCode.Trim(), employeeCompanyCode.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private async Task<Dictionary<string, string>> LoadCompanyNamesAsync()
        {
            var companies = await _db.Company.AsNoTracking()
                .Select(c => new { c.CompanyCode, c.Name })
                .ToListAsync();

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in companies)
            {
                if (!string.IsNullOrWhiteSpace(c.CompanyCode))
                    map[c.CompanyCode] = c.Name;
            }
            return map;
        }

        private static PolicySummaryDto ToDto(CompanyPolicy p, IReadOnlyDictionary<string, string> companyNames) => new()
        {
            Id = p.Id,
            Title = p.Title,
            Description = p.Description,
            Category = p.Category,
            Version = p.Version,
            EffectiveDate = p.EffectiveDate,
            CompanyCode = p.CompanyCode,
            CompanyName = string.IsNullOrWhiteSpace(p.CompanyCode)
                ? "All Companies"
                : companyNames.GetValueOrDefault(p.CompanyCode, p.CompanyCode),
            OriginalFileName = p.OriginalFileName,
            ContentType = p.ContentType,
            FileSizeBytes = p.FileSizeBytes,
            IsActive = p.IsActive,
            UploadedBy = p.UploadedBy,
            UploadedAt = p.UploadedAt,
            UpdatedAt = p.UpdatedAt,
            UpdatedBy = p.UpdatedBy,
            ConcurrencyToken = p.ConcurrencyToken
        };

        public async Task<List<PolicySummaryDto>> GetActiveForUserAsync(
            ClaimsPrincipal user, string? search = null, string? category = null)
        {
            var employee = await _currentEmployee.GetAsync(user);
            var empCompany = employee?.CompanyCode;

            var query = _db.CompanyPolicy.AsNoTracking()
                .Where(p => !p.IsDeleted && p.IsActive);

            if (!string.IsNullOrWhiteSpace(category) &&
                !string.Equals(category.Trim(), "All", StringComparison.OrdinalIgnoreCase))
            {
                var cat = category.Trim().ToLower();
                query = query.Where(p => p.Category.ToLower() == cat);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(p =>
                    p.Title.ToLower().Contains(term) ||
                    (p.Description != null && p.Description.ToLower().Contains(term)) ||
                    p.Version.ToLower().Contains(term));
            }

            var rows = await query
                .OrderByDescending(p => p.EffectiveDate)
                .ThenBy(p => p.Title)
                .ToListAsync();

            var companyNames = await LoadCompanyNamesAsync();

            return rows
                .Where(p => AppliesToCompany(p.CompanyCode, empCompany))
                .Select(p => ToDto(p, companyNames))
                .ToList();
        }

        public async Task<List<PolicySummaryDto>> GetAllForManageAsync(
            string? search = null, string? category = null, bool includeInactive = true)
        {
            var query = _db.CompanyPolicy.AsNoTracking()
                .Where(p => !p.IsDeleted);

            if (!includeInactive)
                query = query.Where(p => p.IsActive);

            if (!string.IsNullOrWhiteSpace(category) &&
                !string.Equals(category.Trim(), "All", StringComparison.OrdinalIgnoreCase))
            {
                var cat = category.Trim().ToLower();
                query = query.Where(p => p.Category.ToLower() == cat);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(p =>
                    p.Title.ToLower().Contains(term) ||
                    (p.Description != null && p.Description.ToLower().Contains(term)) ||
                    p.Version.ToLower().Contains(term));
            }

            var rows = await query
                .OrderByDescending(p => p.UpdatedAt)
                .ThenBy(p => p.Title)
                .ToListAsync();

            var companyNames = await LoadCompanyNamesAsync();
            return rows.Select(p => ToDto(p, companyNames)).ToList();
        }

        public async Task<(Stream Stream, string ContentType, string FileName)?> OpenFileAsync(ClaimsPrincipal user, int id)
        {
            var policy = await _db.CompanyPolicy.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);

            if (policy is null)
                return null;

            var canManage = await _permissions.HasAsync(user, Permissions.Policies.Manage);
            if (!canManage)
            {
                if (!policy.IsActive)
                    return null;

                var employee = await _currentEmployee.GetAsync(user);
                if (!AppliesToCompany(policy.CompanyCode, employee?.CompanyCode))
                    return null;
            }

            var opened = _storage.Open(policy.StoredFileName);
            if (opened is null)
                return null;

            return (opened.Value.Stream, opened.Value.ContentType, policy.OriginalFileName);
        }

        public async Task<PolicySummaryDto> CreateAsync(
            ClaimsPrincipal user,
            string title,
            string? description,
            string category,
            string? version,
            DateTime? effectiveDate,
            string? companyCode,
            bool isActive,
            IFormFile? file)
        {
            if (string.IsNullOrWhiteSpace(title))
                throw new InvalidOperationException("Policy title is required.");

            var cleanTitle = title.Trim();
            if (cleanTitle.Length > 200)
                throw new InvalidOperationException("Policy title cannot exceed 200 characters.");

            var resolvedCategory = ResolveCategory(category);
            var cleanVersion = string.IsNullOrWhiteSpace(version) ? "1.0" : version.Trim();
            if (cleanVersion.Length > 32)
                throw new InvalidOperationException("Version label cannot exceed 32 characters.");

            var resolvedCompany = await ResolveCompanyCodeAsync(companyCode);
            var actor = GetActorIdentifier(user);
            var now = IndianStandardTime.Now;

            var saved = await _storage.SavePdfAsync(file);
            if (saved.Error is not null)
                throw new InvalidOperationException(saved.Error);

            var entity = new CompanyPolicy
            {
                Title = cleanTitle,
                Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                Category = resolvedCategory,
                Version = cleanVersion,
                EffectiveDate = (effectiveDate ?? now).Date,
                CompanyCode = resolvedCompany,
                OriginalFileName = saved.OriginalFileName,
                StoredFileName = saved.StoredFileName,
                ContentType = saved.ContentType,
                FileSizeBytes = saved.FileSizeBytes,
                IsActive = isActive,
                IsDeleted = false,
                UploadedBy = actor,
                UploadedAt = now,
                UpdatedAt = now,
                UpdatedBy = actor,
                ConcurrencyToken = Guid.NewGuid()
            };

            try
            {
                _db.CompanyPolicy.Add(entity);
                await _db.SaveChangesAsync();
            }
            catch
            {
                _storage.Delete(saved.StoredFileName);
                throw;
            }

            var companyNames = await LoadCompanyNamesAsync();
            return ToDto(entity, companyNames);
        }

        public async Task<PolicySummaryDto> UpdateMetadataAsync(
            ClaimsPrincipal user, int id, PolicyMetadataUpdateDto dto)
        {
            var policy = await _db.CompanyPolicy
                .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);

            if (policy is null)
                throw new KeyNotFoundException($"Policy #{id} not found.");

            if (policy.ConcurrencyToken != dto.ConcurrencyToken)
                throw new DbUpdateConcurrencyException("This policy was modified by another user. Please reload.");

            if (string.IsNullOrWhiteSpace(dto.Title))
                throw new InvalidOperationException("Policy title is required.");

            var cleanTitle = dto.Title.Trim();
            if (cleanTitle.Length > 200)
                throw new InvalidOperationException("Policy title cannot exceed 200 characters.");

            var cleanVersion = string.IsNullOrWhiteSpace(dto.Version) ? policy.Version : dto.Version.Trim();
            if (cleanVersion.Length > 32)
                throw new InvalidOperationException("Version label cannot exceed 32 characters.");

            var actor = GetActorIdentifier(user);
            policy.Title = cleanTitle;
            policy.Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim();
            policy.Category = ResolveCategory(dto.Category);
            policy.Version = cleanVersion;
            policy.EffectiveDate = (dto.EffectiveDate == default ? policy.EffectiveDate : dto.EffectiveDate).Date;
            policy.CompanyCode = await ResolveCompanyCodeAsync(dto.CompanyCode);
            policy.IsActive = dto.IsActive;
            policy.UpdatedAt = IndianStandardTime.Now;
            policy.UpdatedBy = actor;

            await _db.SaveChangesAsync();

            var companyNames = await LoadCompanyNamesAsync();
            return ToDto(policy, companyNames);
        }

        public async Task<PolicySummaryDto> ReplaceFileAsync(
            ClaimsPrincipal user,
            int id,
            string? newVersion,
            DateTime? effectiveDate,
            IFormFile? file,
            Guid concurrencyToken)
        {
            var policy = await _db.CompanyPolicy
                .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);

            if (policy is null)
                throw new KeyNotFoundException($"Policy #{id} not found.");

            if (policy.ConcurrencyToken != concurrencyToken)
                throw new DbUpdateConcurrencyException("This policy was modified by another user. Please reload.");

            if (string.IsNullOrWhiteSpace(newVersion))
                throw new InvalidOperationException("A version label is required when replacing a policy PDF.");

            var cleanVersion = newVersion.Trim();
            if (cleanVersion.Length > 32)
                throw new InvalidOperationException("Version label cannot exceed 32 characters.");

            var saved = await _storage.SavePdfAsync(file);
            if (saved.Error is not null)
                throw new InvalidOperationException(saved.Error);

            var oldStoredName = policy.StoredFileName;
            var actor = GetActorIdentifier(user);

            policy.OriginalFileName = saved.OriginalFileName;
            policy.StoredFileName = saved.StoredFileName;
            policy.ContentType = saved.ContentType;
            policy.FileSizeBytes = saved.FileSizeBytes;
            policy.Version = cleanVersion;
            if (effectiveDate.HasValue && effectiveDate.Value != default)
                policy.EffectiveDate = effectiveDate.Value.Date;
            policy.UpdatedAt = IndianStandardTime.Now;
            policy.UpdatedBy = actor;

            try
            {
                await _db.SaveChangesAsync();
            }
            catch
            {
                _storage.Delete(saved.StoredFileName);
                throw;
            }

            if (!string.Equals(oldStoredName, saved.StoredFileName, StringComparison.Ordinal))
                _storage.Delete(oldStoredName);

            var companyNames = await LoadCompanyNamesAsync();
            return ToDto(policy, companyNames);
        }

        public async Task SoftDeleteAsync(ClaimsPrincipal user, int id)
        {
            var policy = await _db.CompanyPolicy
                .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);

            if (policy is null)
                throw new KeyNotFoundException($"Policy #{id} not found.");

            var actor = GetActorIdentifier(user);
            var now = IndianStandardTime.Now;

            policy.IsDeleted = true;
            policy.IsActive = false;
            policy.DeletedAt = now;
            policy.DeletedBy = actor;
            policy.UpdatedAt = now;
            policy.UpdatedBy = actor;

            await _db.SaveChangesAsync();
        }
    }
}
