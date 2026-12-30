using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.External;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// Internal admin API backing the Developer portal in the Blazor app. Manages
    /// the API keys issued to external consumers. Uses the app's normal cookie
    /// auth and is restricted to holders of admin.developer.
    ///
    /// The gate is a permission rather than a role name because the nav entry already is:
    /// NavRegistry renders "Developer &amp; API" off admin.developer, so a role holding the
    /// permission under any other name used to see the page and get a 403 from every call on
    /// it. Nothing is scoped — an ApiClient is a machine credential with no employee column,
    /// and admin.developer is declared Scoped: false, so the permission is the whole check.
    /// </summary>
    [ApiController]
    [Route("api/[controller]")]
    [RequiresPermission(Permissions.Administration.Developer)]
    public class DeveloperController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly ApiKeyService _apiKeys;

        public DeveloperController(AppDbContext db, ApiKeyService apiKeys)
        {
            _db = db;
            _apiKeys = apiKeys;
        }

        /// <summary>GET /api/Developer/api-clients — list registered API clients (no secrets).</summary>
        [HttpGet("api-clients")]
        public async Task<ActionResult<System.Collections.Generic.List<ApiClientDto>>> GetClients()
        {
            var clients = await _db.ApiClients
                .AsNoTracking()
                .OrderByDescending(c => c.CreatedOn)
                .ToListAsync();

            var dtos = clients.Select(ToDto).ToList();
            return Ok(dtos);
        }

        /// <summary>POST /api/Developer/api-clients — create a key. Returns the plaintext ONCE.</summary>
        [HttpPost("api-clients")]
        public async Task<ActionResult<CreateApiClientResponse>> CreateClient([FromBody] CreateApiClientRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Name))
                return BadRequest(new { message = "A client name is required." });

            var createdBy = User.FindFirstValue(ClaimTypes.Name)
                            ?? User.Identity?.Name
                            ?? "admin";

            // Keep only recognised scopes, then refuse an empty selection rather than widening it.
            // This used to fall back to ApiScopes.All, so a request with no scopes, a null list, or
            // nothing but misspelled scope names minted a key holding all seventeen — profile.roster
            // and profile.manage among them. An authorization decision belongs to an explicit grant,
            // not to a default, and the Developer page has no path that means "all" by ticking none.
            var scopes = (request.Scopes ?? new System.Collections.Generic.List<string>())
                .Where(s => ApiScopes.All.Contains(s))
                .ToList();

            if (scopes.Count == 0)
                return BadRequest(new { message = "Select at least one scope for this API key." });

            var (client, plainText) = await _apiKeys.CreateAsync(request.Name, request.ExpiresOn, createdBy, scopes);

            return Ok(new CreateApiClientResponse
            {
                PlainTextKey = plainText,
                Client = ToDto(client)
            });
        }

        private static ApiClientDto ToDto(AssetManagement.Dto.Models.ApiClient c) => new()
        {
            Id = c.Id,
            Name = c.Name,
            KeyPrefix = c.KeyPrefix,
            Last4 = c.Last4,
            IsActive = c.IsActive,
            Scopes = string.IsNullOrWhiteSpace(c.Scopes)
                ? new System.Collections.Generic.List<string>()
                : c.Scopes.Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries).ToList(),
            CreatedOn = c.CreatedOn,
            CreatedBy = c.CreatedBy,
            LastUsedOn = c.LastUsedOn,
            ExpiresOn = c.ExpiresOn
        };

        /// <summary>POST /api/Developer/api-clients/{id}/revoke — disable a key without deleting it.</summary>
        [HttpPost("api-clients/{id:int}/revoke")]
        public async Task<IActionResult> RevokeClient(int id)
        {
            var client = await _db.ApiClients.FirstOrDefaultAsync(c => c.Id == id);
            if (client == null) return NotFound();

            client.IsActive = false;
            await _db.SaveChangesAsync();
            return Ok();
        }

        /// <summary>POST /api/Developer/api-clients/{id}/activate — re-enable a revoked key.</summary>
        [HttpPost("api-clients/{id:int}/activate")]
        public async Task<IActionResult> ActivateClient(int id)
        {
            var client = await _db.ApiClients.FirstOrDefaultAsync(c => c.Id == id);
            if (client == null) return NotFound();

            client.IsActive = true;
            await _db.SaveChangesAsync();
            return Ok();
        }

        /// <summary>DELETE /api/Developer/api-clients/{id} — permanently remove a key.</summary>
        [HttpDelete("api-clients/{id:int}")]
        public async Task<IActionResult> DeleteClient(int id)
        {
            var client = await _db.ApiClients.FirstOrDefaultAsync(c => c.Id == id);
            if (client == null) return NotFound();

            _db.ApiClients.Remove(client);
            await _db.SaveChangesAsync();
            return Ok();
        }
    }
}
