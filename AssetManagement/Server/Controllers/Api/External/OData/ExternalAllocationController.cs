using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.External;
using AssetManagement.Dto.Models;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Routing.Controllers;

namespace AssetManagement.Server.Controllers.Api.External.OData
{
    [Authorize(AuthenticationSchemes = ExternalApiConstants.JwtScheme)]
    [ApiKey(ApiScopes.AssetManage)]
    public class ExternalAllocationController : ODataController
    {
        public ILogger<AllocationController> Logger { get; }
        public AppDbContext DbContext { get; }
        public ExternalAllocationController(ILogger<AllocationController> logger, AppDbContext dbContext)
        {
            Logger = logger;
            DbContext = dbContext;
        }

        [EnableQuery]
        [Authorize]
        public IQueryable<Allocation> Get()
        {
            return DbContext.Allocation.OrderByDescending(a => a.Id);
        }
    }
}

