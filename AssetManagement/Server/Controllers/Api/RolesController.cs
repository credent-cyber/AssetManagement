using AssetManagement.DataContext.Models;
using AssetManagement.DataContext;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// Role administration. POST here creates a role, and it carried only [Authorize] — any signed
    /// in user could add one. Roles are what permissions hang off, so the whole controller is
    /// gated on admin.roles.
    ///
    /// The role list the user-admin screen fills its dropdown from is a different endpoint
    /// (api/Authorize/GetRoles), so gating this does not lock an admin.users holder out of
    /// assigning roles.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [RequiresPermission(Permissions.Administration.ManageRoles)]
    public class RolesController : ControllerBase
    {
        private readonly RoleManager<ApplicationRole> _roleManager;
        public RolesController(RoleManager<ApplicationRole> roleManager)
        {
            _roleManager = roleManager;
        }

        [HttpGet]
        public async Task<IActionResult> GetRoles()
        {
            var roles = await _roleManager.Roles.ToListAsync();
            var roleViewModels = roles.Select(r => new RoleViewModel { Name = r.Name }).ToList();
            return Ok(roleViewModels);
        }

        [HttpPost]
        public async Task<IActionResult> CreateRole([FromBody] CreateRoleRequest request)
        {
            var role = new ApplicationRole { Name = request.Name };
            var result = await _roleManager.CreateAsync(role);
            if (!result.Succeeded)
            {
                return BadRequest(result.Errors.FirstOrDefault()?.Description);
            }
            return Ok();
        }

        // assign-permission removed. It found the role and returned Ok() without assigning
        // anything, so every call reported success and changed nothing. Permission grants are
        // managed through RoleGrantsController now — see docs/Authorization.md.

        // with-permissions removed with the PagePermissions table it reported. Nothing called it;
        // grants are read through RoleGrantsController.

        public class CreateRoleRequest
        {
            public string Name { get; set; }
        }
    }
}
