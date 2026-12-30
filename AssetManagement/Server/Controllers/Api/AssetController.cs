using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// A second route to the asset repository, alongside api/App. Unused by the client and gated
    /// anyway — see <see cref="EmployeeController"/>.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class AssetController : ControllerBase
    {
        private readonly IAssetRepository _assetRepository;
        private readonly ScopedQuery _scope;
        private readonly PermissionResolver _permissions;

        public AssetController(IAssetRepository assetRepository, ScopedQuery scope, PermissionResolver permissions)
        {
            _assetRepository = assetRepository;
            _scope = scope;
            _permissions = permissions;
        }

        [HttpGet("{id}")]
        [RequiresPermission(Permissions.Assets.View)]
        public async Task<Asset> GetAssetById(int id)
        {
            var reachable = await ReachableAssetIdsAsync(Permissions.Assets.View);
            if (reachable is not null && !reachable.Contains(id)) return null!;

            return await _assetRepository.GetAssetById(id);
        }

        [HttpGet("all-Asset")]
        [RequiresPermission(Permissions.Assets.View)]
        public async Task<IEnumerable<Asset>> GetAllAsset()
        {
            var all = await _assetRepository.GetAllAsset();

            var reachable = await ReachableAssetIdsAsync(Permissions.Assets.View);
            return reachable is null ? all : all.Where(a => reachable.Contains(a.Id)).ToList();
        }

        /// <summary>
        /// The assets a permission reaches, or null for all of them. Assets have no employee key,
        /// so reachability comes from who holds them — see <see cref="ScopedQuery.AssetIdsAsync"/>.
        ///
        /// The permission is a parameter rather than a constant because the reads here are gated on
        /// asset.view and the writes on asset.manage, and an administrator may hold the two at
        /// different scopes. Resolving the wrong one would wave through a caller with asset.view at
        /// All but asset.manage at Team, and block the caller with that pair the other way round.
        /// </summary>
        private async Task<HashSet<int>?> ReachableAssetIdsAsync(string permission)
        {
            var scope = await _scope.ForAsync(User, permission);
            var ids = await _scope.AssetIdsAsync(scope);
            return ids is null ? null : new HashSet<int>(ids);
        }

        /// <summary>
        /// The answer for a record the caller's scope does not reach. Deliberately the same shape
        /// as "no such record": a scoped user learning that id 412 exists but is off-limits is
        /// itself a disclosure.
        /// </summary>
        private static ApiResponse<T> NotReachable<T>() =>
            new() { IsSuccess = false, Message = "That record is outside your access." };

        [HttpPost("UpsertAsset")]
        [RequiresPermission(Permissions.Assets.Manage)]
        public async Task<ApiResponse<Asset>> UpsertAsset(Asset data)
        {
            // The attribute answers "may you edit assets at all"; it cannot answer "which ones".
            // asset.manage is declared Scoped, so the role editor offers it at Self/Team/Department/
            // Company, and without this check every one of those grants edits the whole inventory.
            // A null body is left to the repository, which already answers it with "Invalid asset
            // data." — reading data.Id before that test would be a null reference.
            if (data is not null && data.Id > 0)
            {
                var reachable = await ReachableAssetIdsAsync(Permissions.Assets.Manage);
                if (reachable is not null && !reachable.Contains(data.Id)) return NotReachable<Asset>();

                // Moving an asset between companies is asset.transfer's job. AssetTransfer un-allocates,
                // moves and re-allocates; reparenting the asset here does none of that, so it would
                // leave every Allocation row  pointing at the company the
                // asset just left. The guard only fires when the company actually changes, so an
                // ordinary edit that round-trips the same company is untouched.
                var current = await _assetRepository.GetAssetById(data.Id);

                // CompanyId is the foreign key and CompanyCode is only the text beside it, and
                // AssetTransfer writes the two together — so either one moving on its own is still a
                // move. Testing the code alone would let a caller post the stored code next to another
                // company's id and walk straight past this: the edit branch of UpsertAssetAsync saves
                // the posted object verbatim and, unlike the create branch, never re-derives CompanyId
                // from the code, so whatever id arrives in the body is the id that lands in the column.
                var movingCompany = current is not null
                    && (!string.Equals(current.CompanyCode, data.CompanyCode, StringComparison.OrdinalIgnoreCase)
                        || current.CompanyId != data.CompanyId);

                if (movingCompany && !await _permissions.HasAsync(User, Permissions.Assets.Transfer))
                {
                    // Not NotReachable: this is "wrong endpoint", not "no such record", and there is
                    // nothing to disclose — the caller has already proved they may edit this asset.
                    return new ApiResponse<Asset>
                    {
                        IsSuccess = false,
                        Message = "Use Asset Transfer to move an asset to another company."
                    };
                }
            }

            return await _assetRepository.UpsertAssetAsync(data);
        }

        [HttpPost("UpsertImportAssets")]
        [RequiresPermission(Permissions.Assets.Manage)]
        public async Task<ApiResponse<List<AssetImport>>> UpsertImportAsset(List<AssetImport> data) => await _assetRepository.UpsertImportAssetAsync(data);

        [HttpPost("DeleteAsset")]
        [RequiresPermission(Permissions.Assets.Manage)]
        public async Task<(bool, string)> DeleteAssetById(Asset data)
        {
            // Same two gates as the edit above: the attribute says whether you may delete assets,
            // this says which. The action returns a tuple and has nowhere to put a status code, so
            // the refusal is the tuple form the rest of the codebase uses rather than Forbid().
            // Note this narrows delete to All for stock that has never been allocated — an asset
            // held by nobody is reached by nobody below All, and only Free assets are deletable —
            // which is the deliberate reading of AssetIdsAsync, not an oversight.
            var reachable = await ReachableAssetIdsAsync(Permissions.Assets.Manage);
            if (data is not null && reachable is not null && !reachable.Contains(data.Id))
                return (false, "That asset is outside your access.");

            return await _assetRepository.DeleteAssetById(data);
        }

        // Asset types are reference data — the category list the asset forms select from.
        [HttpGet("AssetType/{id}")]
        public async Task<AssetType> GetAssetTypeById(int id) => await _assetRepository.GetAssetTypeById(id);

        [HttpGet("all-AssetType")]
        public async Task<IEnumerable<AssetType>> GetAllAssetType() => await _assetRepository.GetAllAssetType();

        [HttpPost("UpsertAssetType")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<ApiResponse<AssetType>> UpsertAssetType(AssetType data) => await _assetRepository.UpsertAssetTypeAsync(data);
    }
}
