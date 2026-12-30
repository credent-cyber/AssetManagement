using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Routing.Controllers;

namespace AssetManagement.Server.Controllers.Api.OData
{
    [Authorize]
    public class AssetController : ODataController
    {
        public ILogger<AssetController> Logger { get; }
        public AppDbContext DbContext { get; }
        private readonly ScopedQuery _scope;

        public AssetController(ILogger<AssetController> logger, AppDbContext dbContext, ScopedQuery scope)
        {
            Logger = logger;
            DbContext = dbContext;
            _scope = scope;
        }

        [EnableQuery(PageSize = ODataPaging.MaxPageSize)]
        [RequiresPermission(Permissions.Assets.View)]
        public async Task<IQueryable<Asset>> Get()
        {
            // Narrowed before the projection, so the restriction is part of the SQL that $filter
            // and $top compose with rather than something applied to an already-built page.
            var scope = await _scope.ForAsync(User, Permissions.Assets.View);
            var assets = DbContext.Asset.InIds(await _scope.AssetIdsAsync(scope), a => a.Id);

            // Null-safe projection. All string columns default to empty so that
            // OData $filter expressions like contains(tolower(X), 'y') translate
            // to SQL cleanly and don't fall back to client-side evaluation,
            // which would throw NRE on null values and truncate the HTTP/2 response.
            var data = from ast in assets
                       join alloc in DbContext.Allocation on ast.Id equals alloc.AssetId into allocGroup
                       from alloc in allocGroup.DefaultIfEmpty()
                       join emp in DbContext.Employee on alloc.EmployeeId equals emp.Id into empGroup
                       from emp in empGroup.DefaultIfEmpty()
                       select new Asset
                       {
                           Id = ast.Id,
                           CompanyId = ast.CompanyId,
                           CompanyCode = ast.CompanyCode ?? string.Empty,
                           AssetTypeId = ast.AssetTypeId,
                           AssetType = ast.AssetType ?? string.Empty,
                           SubAssetType = ast.SubAssetType ?? string.Empty,
                           Brand = ast.Brand ?? string.Empty,
                           Model = ast.Model ?? string.Empty,
                           SerialNumber = ast.SerialNumber ?? string.Empty,
                           Description = ast.Description ?? string.Empty,
                           MacAddress = ast.MacAddress ?? string.Empty,
                           AcquireDate = ast.AcquireDate,
                           VendorName = ast.VendorName ?? string.Empty,
                           VendorContact = ast.VendorContact ?? string.Empty,
                           HasWarranty = ast.HasWarranty,
                           WarrantyStartDate = ast.WarrantyStartDate,
                           WarrantyEndDate = ast.WarrantyEndDate,
                           ImagePath = ast.ImagePath ?? string.Empty,
                           DiscardDate = ast.DiscardDate,
                           Status = ast.Status,
                           IsEngazed = ast.IsEngazed,
                           _AssetStatus = ast._AssetStatus,
                           // Avoid string interpolation ($"...") — EF translates + concatenation
                           // to SQL CONCAT; interpolation forces client-side evaluation.
                           EmployeeName = emp != null
                               ? ((emp.EmployeeName ?? string.Empty) + " (" + (emp.EmailId ?? string.Empty) + ")")
                               : "Unassigned"
                       };

            return data.OrderByDescending(a => a.Id);
        }



    }
}
