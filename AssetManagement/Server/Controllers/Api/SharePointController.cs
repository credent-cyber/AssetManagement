using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Dto;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Controllers.Api
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class SharePointController : ControllerBase
    {
        private readonly SharePointService _sharePointService;

        public SharePointController(SharePointService sharePointService)
        {
            _sharePointService = sharePointService;
        }

        [HttpPost]
        [Route("updateListItem")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<SharepointSyncResult> UpdateListItem(SharepointListUpdate request)
        {
            // Upsert semantics: match by Email -> EmployeeID -> AadharNumber, then update or insert.
            return await _sharePointService.InsertOrUpdateListItemAsync(request);
        }

        [HttpPost]
        [Route("insertListItem")]
        [RequiresPermission(Permissions.Employees.Manage)]
        public async Task<SharepointSyncResult> InsertListItem(SharepointListUpdate request)
        {
            return await _sharePointService.InsertOrUpdateListItemAsync(request);
        }
        
        [HttpPost]
        [Route("getListItemByEmail")]
        [RequiresPermission(Permissions.Employees.View)]
        public async Task<SharepointListUpdate> GetListItemByEmail(string Email)
        {
            return await _sharePointService.GetListItemByEmail(Email);
        }
    }
}

