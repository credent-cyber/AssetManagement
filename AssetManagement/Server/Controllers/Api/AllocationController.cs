using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// A second route to the allocation repository, alongside api/App. Unused by the client and
    /// gated anyway — see <see cref="EmployeeController"/>.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class AllocationController : ControllerBase
    {
        private readonly IAllocationRepository _allocationRepository;
        private readonly NotificationService _notificationService;
        private readonly DataContext.AppDbContext _db;
        private readonly ScopedQuery _scope;

        public AllocationController(
            IAllocationRepository allocationRepository,
            NotificationService notificationService,
            DataContext.AppDbContext db,
            ScopedQuery scope)
        {
            _allocationRepository = allocationRepository;
            _notificationService = notificationService;
            _db = db;
            _scope = scope;
        }

        [HttpGet("{id}")]
        [RequiresPermission(Permissions.Allocations.View)]
        public async Task<Allocation> GetAllocationById(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.View);
            var row = await _allocationRepository.GetAllocationById(id);
            return row is not null && scope.Reaches(row.EmployeeId) ? row : null!;
        }

        [HttpGet("GetAllocationByAssetId/{id}")]
        [RequiresPermission(Permissions.Allocations.View)]
        public async Task<Allocation> GetAllocationByAssetId(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.View);
            var row = await _allocationRepository.GetAllocationByAssetId(id);
            return row is not null && scope.Reaches(row.EmployeeId) ? row : null!;
        }

        [HttpDelete("UnAllocation/{id}")]
        [RequiresPermission(Permissions.Allocations.Manage)]
        public async Task<bool> UnAllocation(int id, [FromQuery] DateTime? returnDate = null)
        {
            var allocation = await _allocationRepository.GetAllocationById(id);

            var scope = await _scope.ForAsync(User, Permissions.Allocations.Manage);
            if (allocation is not null && !scope.Reaches(allocation.EmployeeId)) return false;

            var result = await _allocationRepository.UnAllocation(id, returnDate);
            if (result && allocation != null)
            {
                var assetName = allocation.AssetType ?? "Asset";
                var serial = "";
                if (allocation.AssetId.HasValue)
                {
                    var asset = await _db.Asset.FindAsync(allocation.AssetId.Value);
                    if (asset != null)
                    {
                        assetName = $"{asset.AssetType} {asset.Brand} {asset.Model}";
                        serial = asset.SerialNumber;
                    }
                }
                await _notificationService.AddNotification($"Asset {assetName} (Serial: {serial}) unallocated/returned from employee {allocation.EmployeeName}", User.Identity.Name ?? "System", "Admin");
                if (!string.IsNullOrEmpty(allocation.EmployeeEmail))
                {
                    await _notificationService.AddNotification($"Asset {assetName} (Serial: {serial}) has been successfully returned/unallocated from your account", User.Identity.Name ?? "System", recipientEmail: allocation.EmployeeEmail);
                }
            }
            return result;
        }

        [HttpGet("all-Allocation")]
        [RequiresPermission(Permissions.Allocations.View)]
        public async Task<IEnumerable<Allocation>> GetAllAllocation()
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.View);
            if (scope.ReachesNobody) return System.Array.Empty<Allocation>();

            var all = await _allocationRepository.GetAllAllocation();
            return scope.IsUnrestricted ? all : all.Where(a => scope.Reaches(a.EmployeeId)).ToList();
        }

        [HttpPost("UpsertAllocation")]
        [RequiresPermission(Permissions.Allocations.Manage)]
        public async Task<ApiResponse<Allocation>> UpsertAllocation(Allocation data)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.Manage);
            if (!scope.Reaches(data.EmployeeId))
                return new ApiResponse<Allocation> { IsSuccess = false, Message = "That record is outside your access." };

            var isNew = data.Id == 0;
            var response = await _allocationRepository.UpsertAllocationAsync(data);
            if (response.IsSuccess)
            {
                var action = isNew ? "created" : "updated";
                var assetName = data.AssetType ?? "Asset";
                var serial = "";
                if (data.AssetId.HasValue)
                {
                    var asset = await _db.Asset.FindAsync(data.AssetId.Value);
                    if (asset != null)
                    {
                        assetName = $"{asset.AssetType} {asset.Brand} {asset.Model}";
                        serial = asset.SerialNumber;
                    }
                }
                await _notificationService.AddNotification($"Asset allocation {action} for employee {data.EmployeeName} (Asset: {assetName}, Serial: {serial})", User.Identity.Name ?? "System", "Admin");
                if (!string.IsNullOrEmpty(data.EmployeeEmail))
                {
                    await _notificationService.AddNotification($"New asset {assetName} (Serial: {serial}) has been allocated to you. Please approve or reject.", User.Identity.Name ?? "System", recipientEmail: data.EmployeeEmail);
                }
            }
            return response;
        }

        // Kept anonymous, like their api/App twins: the /allocation/{key} acknowledgement page is
        // opened from an email by someone with no login, gated on the allocation's unguessable key.
        [HttpPost("EmployeeAllocationDetails")]
        [AllowAnonymous]
        public async Task<ApiResponse<Allocation>> EmployeeAllocationDetails(GenericApiRequest<string> request) => await _allocationRepository.EmployeeAllocationDetails(request.Param);

        [HttpPost("EmployeeAllocationResponce")]
        [AllowAnonymous]
        public async Task<ApiResponse<Allocation>> EmployeeAllocationResponce(Allocation data)
        {
            var result = await _allocationRepository.EmployeeAllocationResponce(data);
            if (result.IsSuccess)
            {
                var status = data.Responce switch
                {
                    Responce.Approved => "approved",
                    Responce.Reject => "rejected",
                    _ => "updated"
                };
                var assetName = data.AssetType ?? "Asset";
                var serial = "";
                if (data.AssetId.HasValue)
                {
                    var asset = await _db.Asset.FindAsync(data.AssetId.Value);
                    if (asset != null)
                    {
                        assetName = $"{asset.AssetType} {asset.Brand} {asset.Model}";
                        serial = asset.SerialNumber;
                    }
                }
                await _notificationService.AddNotification($"Asset allocation for {data.EmployeeName} has been {status} by employee. Comment: {data.Comment}", data.EmployeeEmail ?? "System", "Admin");
                if (!string.IsNullOrEmpty(data.EmployeeEmail))
                {
                    await _notificationService.AddNotification($"You have {status} the allocation of asset {assetName} (Serial: {serial})", data.EmployeeEmail, recipientEmail: data.EmployeeEmail);
                }
            }
            return result;
        }

        [HttpGet("ShareAllocationDetailsToEmployeeViaEmail/{id}")]
        [RequiresPermission(Permissions.Allocations.Manage)]
        public async Task<Allocation> ShareAllocationDetailsToEmployeeViaEmail(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.Manage);
            var existing = await _allocationRepository.GetAllocationById(id);
            if (existing is not null && !scope.Reaches(existing.EmployeeId)) return null!;

            return await _allocationRepository.ShareAllocationDetailsToEmployeeViaEmail(id);
        }

        [HttpGet("ReadAllocationCommentById/{id}")]
        [RequiresPermission(Permissions.Allocations.View)]
        public async Task<string> ReadAllocationCommentById(int id)
        {
            var scope = await _scope.ForAsync(User, Permissions.Allocations.View);
            var allocation = await _allocationRepository.GetAllocationById(id);
            if (allocation is not null && !scope.Reaches(allocation.EmployeeId)) return string.Empty;

            return await _allocationRepository.ReadAllocationCommentById(id);
        }
    }
}
