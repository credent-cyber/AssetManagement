using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using AssetManagement.Repositories;
using AssetManagement.Server.Modules.Announcements;
using AssetManagement.Server.Service;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;

namespace AssetManagement.Server.Controllers.Api.External
{
    [ApiController]
    [Route("api/external/assets")]
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
    public class ExternalAssetController : ControllerBase
    {
        private readonly UserManager<ApplicationUser> _userManager;  // must
        private readonly AppDbContext _db;
        private readonly IAllocationRepository _allocationRepository;
        private readonly NotificationService _notificationService;
        private readonly IAssetRepository _assetRepository;



        public ExternalAssetController(
            UserManager<ApplicationUser> userManager,
            AppDbContext db,
            IAllocationRepository allocationRepository,
            NotificationService notificationService,
            IAssetRepository assetRepository)
        {
            _userManager = userManager;
            _db = db;
            _allocationRepository = allocationRepository;
            _notificationService = notificationService;
            _assetRepository = assetRepository;
        }

        [HttpGet("view-alloted-assets")]
        [ApiKey(ApiScopes.ProfileRead)]
        [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
        public async Task<IActionResult> GetMyAssets()
        {
            var email = User.FindFirstValue(ClaimTypes.Email)
                        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email);
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

            ApplicationUser? user = null;
            if (!string.IsNullOrWhiteSpace(email))
                user = await _userManager.FindByEmailAsync(email);
            if (user == null && !string.IsNullOrWhiteSpace(userId))
                user = await _userManager.FindByIdAsync(userId);

            // Both lookups can miss — a token whose subject no longer resolves to a user, or one
            // carrying neither claim. Dereferencing user.Email here threw a NullReferenceException
            // and surfaced as a 500 to the phone; an unresolvable caller has no allocations, which
            // is an empty list, not a server fault.
            var userEmail = (user?.Email ?? email ?? string.Empty).Trim().ToLower();
            if (userEmail.Length == 0) return Ok(new List<ExternalUserAssets>());

            var allocations = await _db.Allocation.AsNoTracking()
                .Where(a => (a.EmployeeEmail != null && a.EmployeeEmail.ToLower() == userEmail))
                .ToListAsync();
            var result = allocations.Select(a => new ExternalUserAssets
            {
                AssetType = a.AssetType,
                AssetModel = a.AssetModel,
                IssueDate = a.IssueDate
            }).ToList();

            return Ok(result);
        }
        [HttpGet("{id}")]
        [ApiKey(ApiScopes.AssetManage)]
        public async Task<Asset> GetAssetById(int id) => await _assetRepository.GetAssetById(id);

        [HttpGet("all-Asset")]
        [ApiKey(ApiScopes.AssetManage)]

        public async Task<IEnumerable<Asset>> GetAllAsset() => await _assetRepository.GetAllAsset();

        [HttpPost("UpsertAsset")]
        [ApiKey(ApiScopes.AssetManage)]
        public async Task<ApiResponse<Asset>> UpsertAsset(Asset data) => await _assetRepository.UpsertAssetAsync(data);

        [HttpPost("DeleteAsset")]
        [ApiKey(ApiScopes.AssetManage)]
        public async Task<(bool, string)> DeleteAssetById(Asset data) => await _assetRepository.DeleteAssetById(data);

        [HttpGet("AssetType/{id}")]
        [ApiKey(ApiScopes.AssetManage)]
        public async Task<AssetType> GetAssetTypeById(int id) => await _assetRepository.GetAssetTypeById(id);

        [HttpGet("all-AssetType")]
        [ApiKey(ApiScopes.AssetManage)]
        public async Task<IEnumerable<AssetType>> GetAllAssetType() => await _assetRepository.GetAllAssetType();

        [HttpPost("UpsertAssetType")]
        [ApiKey(ApiScopes.AssetManage)]
        public async Task<ApiResponse<AssetType>> UpsertAssetType(AssetType data) => await _assetRepository.UpsertAssetTypeAsync(data);



    }
}