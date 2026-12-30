using AssetManagement.Dto.RBAC;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace AssetManagement.Server.Security
{
    /// <summary>Encodes a permission and a minimum scope into an ASP.NET policy name.</summary>
    public static class PermissionPolicy
    {
        private const string Prefix = "perm:";

        public static string Name(string permission, PermissionScope atLeast) =>
            $"{Prefix}{permission}:{(int)atLeast}";

        public static bool TryParse(string policyName, out string permission, out PermissionScope atLeast)
        {
            permission = string.Empty;
            atLeast = PermissionScope.None;

            if (!policyName.StartsWith(Prefix, StringComparison.Ordinal)) return false;

            var body = policyName[Prefix.Length..];
            var split = body.LastIndexOf(':');
            if (split <= 0) return false;

            if (!int.TryParse(body[(split + 1)..], out var scope)) return false;

            permission = body[..split];
            atLeast = (PermissionScope)scope;
            return true;
        }
    }

    /// <summary>
    /// Requires <paramref name="permission"/> at <paramref name="atLeast"/> or wider.
    ///
    /// This answers "may you do this at all". It cannot answer "to whose records", because that is
    /// a filter over rows — ask <see cref="PermissionResolver"/> inside the query for that.
    /// </summary>
    public sealed class RequiresPermissionAttribute : AuthorizeAttribute
    {
        public RequiresPermissionAttribute(string permission, PermissionScope atLeast = PermissionScope.Self)
            => Policy = PermissionPolicy.Name(permission, atLeast);
    }

    public sealed class PermissionRequirement : IAuthorizationRequirement
    {
        public PermissionRequirement(string permission, PermissionScope atLeast)
        {
            Permission = permission;
            AtLeast = atLeast;
        }

        public string Permission { get; }
        public PermissionScope AtLeast { get; }
    }

    /// <summary>
    /// Builds permission policies on demand.
    ///
    /// Every permission crossed with every scope is a few hundred policies; registering them all
    /// up front would mean a new permission is a two-place change and one day someone only does
    /// one of them. Anything not a permission policy — including the deny-by-default fallback —
    /// is left to the default provider.
    /// </summary>
    public sealed class PermissionPolicyProvider : IAuthorizationPolicyProvider
    {
        private readonly DefaultAuthorizationPolicyProvider _fallback;

        public PermissionPolicyProvider(IOptions<AuthorizationOptions> options)
            => _fallback = new DefaultAuthorizationPolicyProvider(options);

        public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
        {
            if (PermissionPolicy.TryParse(policyName, out var permission, out var atLeast))
                return Task.FromResult<AuthorizationPolicy?>(new AuthorizationPolicyBuilder()
                    .AddRequirements(new PermissionRequirement(permission, atLeast))
                    .Build());

            return _fallback.GetPolicyAsync(policyName);
        }

        public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _fallback.GetDefaultPolicyAsync();

        // Must delegate: this is what carries the deny-by-default fallback policy.
        public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => _fallback.GetFallbackPolicyAsync();
    }

    public sealed class PermissionHandler : AuthorizationHandler<PermissionRequirement>
    {
        private readonly PermissionResolver _resolver;

        public PermissionHandler(PermissionResolver resolver) => _resolver = resolver;

        protected override async Task HandleRequirementAsync(
            AuthorizationHandlerContext context, PermissionRequirement requirement)
        {
            // Not signed in: say nothing and let the pipeline answer 401 rather than 403. "Log in"
            // and "you may not" are different answers to different questions.
            if (context.User?.Identity?.IsAuthenticated != true) return;

            var granted = await _resolver.ScopeForAsync(context.User, requirement.Permission);

            if (granted > PermissionScope.None && granted >= requirement.AtLeast)
                context.Succeed(requirement);
        }
    }
}
