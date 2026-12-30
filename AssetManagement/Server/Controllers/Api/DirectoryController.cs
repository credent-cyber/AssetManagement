using AssetManagement.Dto.Directory;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.Integration;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// Reads and imports users from the Microsoft 365 directory. Gated on the same permission as
    /// the rest of user management, since importing creates accounts.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    public class DirectoryController : ControllerBase
    {
        private readonly GraphDirectoryService _directory;

        public DirectoryController(GraphDirectoryService directory) => _directory = directory;

        /// <summary>List directory users, optionally filtered by a name/email prefix.</summary>
        [HttpGet("users")]
        [RequiresPermission(Permissions.Administration.ManageUsers)]
        public async Task<DirectoryListResult> Users([FromQuery] string? search, [FromQuery] int max = 100) =>
            await _directory.ListUsersAsync(search, max);

        [HttpPost("import")]
        [RequiresPermission(Permissions.Administration.ManageUsers)]
        public async Task<ImportUsersResult> Import(ImportUsersRequest request) =>
            await _directory.ImportAsync(request);
    }
}
