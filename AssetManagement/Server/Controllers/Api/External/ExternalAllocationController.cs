using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Attendance;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Modules.Attendance;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using AssetManagement.DataContext;
namespace AssetManagement.Server.Controllers.Api.External
{
    [ApiController]
    [Route("api/external/[Controller]")]
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]

    public class ExternalAllocationController : ControllerBase
    {
        private readonly IAllocationRepository _allocationRepository;
        private readonly NotificationService _notificationService;
        private readonly AppDbContext _db;

        public ExternalAllocationController(
            IAllocationRepository allocationRepository,
            NotificationService notificationService,
            AppDbContext db)
        {
            _allocationRepository = allocationRepository;
            _notificationService = notificationService;
            _db = db;
        }

        [HttpGet("{id}")]
        [ApiKey(ApiScopes.AssetManage)]
        public async Task<Allocation> GetAllocationById(int id) => await _allocationRepository.GetAllocationById(id);

        [HttpGet("GetAllocationByAssetId/{id}")]
        [ApiKey(ApiScopes.AssetManage)]
        public async Task<Allocation> GetAllocationByAssetId(int id) => await _allocationRepository.GetAllocationByAssetId(id);

        [HttpDelete("UnAllocation/{id}")]
        [ApiKey(ApiScopes.AssetManage)]
        public async Task<bool> UnAllocation(int id, [FromQuery] DateTime? returnDate = null)
        {
            var allocation = await _allocationRepository.GetAllocationById(id);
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
        [HttpPost("UpsertAllocation")]
        [ApiKey(ApiScopes.AssetManage)]
        public async Task<ApiResponse<Allocation>> UpsertAllocation([FromBody] Allocation data)
        {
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
        [ApiKey(ApiScopes.AssetManage)]

        public async Task<Allocation> ShareAllocationDetailsToEmployeeViaEmail(int id) => await _allocationRepository.ShareAllocationDetailsToEmployeeViaEmail(id);

        [HttpGet("ReadAllocationCommentById/{id}")]
        [ApiKey(ApiScopes.AssetManage)]

        public async Task<string> ReadAllocationCommentById(int id) => await _allocationRepository.ReadAllocationCommentById(id);
    }
}