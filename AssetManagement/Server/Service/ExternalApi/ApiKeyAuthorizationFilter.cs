using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AssetManagement.Server.Service.ExternalApi
{
    /// <summary>
    /// Authorization filter that gates every external API endpoint on a valid
    /// <c>X-Api-Key</c> header, and optionally on a required scope. Applied via
    /// the <see cref="ApiKeyAttribute"/>. Authenticates the calling MACHINE
    /// (partner backend); user-level auth is handled separately by the JWT scheme.
    /// </summary>
    public class ApiKeyAuthorizationFilter : IAsyncAuthorizationFilter
    {
        private readonly ApiKeyService _apiKeyService;
        private readonly string? _requiredScope;

        public ApiKeyAuthorizationFilter(ApiKeyService apiKeyService, string? requiredScope = null)
        {
            _apiKeyService = apiKeyService;
            _requiredScope = requiredScope;
        }

        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            if (!context.HttpContext.Request.Headers.TryGetValue(ExternalApiConstants.ApiKeyHeader, out var presented)
                || string.IsNullOrWhiteSpace(presented))
            {
                context.Result = new UnauthorizedObjectResult(new
                {
                    error = "missing_api_key",
                    message = $"A valid {ExternalApiConstants.ApiKeyHeader} header is required."
                });
                return;
            }

            var client = await _apiKeyService.ValidateAsync(presented.ToString());
            if (client == null)
            {
                context.Result = new UnauthorizedObjectResult(new
                {
                    error = "invalid_api_key",
                    message = "The provided API key is invalid, revoked or expired."
                });
                return;
            }

            // Scope check.
            //
            // A key with explicit scopes defined will be restricted to those scopes.
            // A key with empty or null Scopes is treated as full access for backward compatibility
            // with existing production keys and full-access client registrations.
            if (!string.IsNullOrWhiteSpace(_requiredScope) && !string.IsNullOrWhiteSpace(client.Scopes))
            {
                var granted = client.Scopes
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                if (!granted.Contains(_requiredScope, StringComparer.OrdinalIgnoreCase))
                {
                    context.Result = new ObjectResult(new
                    {
                        error = "insufficient_scope",
                        message = $"This API key is not authorized for the '{_requiredScope}' scope."
                    })
                    { StatusCode = 403 };
                    return;
                }
            }

            // Expose the resolved client to downstream code (e.g. logging, token issuance).
            context.HttpContext.Items["ApiClient"] = client;
        }
    }

    /// <summary>
    /// Convenience attribute: <c>[ApiKey]</c> or <c>[ApiKey("scope")]</c> wires up
    /// the API-key filter from DI with an optional required scope.
    /// </summary>
    public sealed class ApiKeyAttribute : TypeFilterAttribute
    {
        // No Arguments: the filter's optional 'requiredScope' parameter defaults to
        // null (ActivatorUtilities honours default values). Passing a null argument
        // explicitly would throw, since TypeFilter calls GetType() on each argument.
        public ApiKeyAttribute() : base(typeof(ApiKeyAuthorizationFilter))
        {
        }

        public ApiKeyAttribute(string requiredScope) : base(typeof(ApiKeyAuthorizationFilter))
        {
            Arguments = new object[] { requiredScope };
        }
    }
}
