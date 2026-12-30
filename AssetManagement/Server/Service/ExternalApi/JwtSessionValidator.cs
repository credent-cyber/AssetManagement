using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AssetManagement.DataContext.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;

namespace AssetManagement.Server.Service.ExternalApi
{
    /// <summary>
    /// Keeps a mobile or partner JWT in step with the account it was issued for.
    ///
    /// A JWT carries the user's roles as they were at sign-in and stays valid for its whole
    /// lifetime (ExternalApi:Jwt:ExpiryMinutes, two hours by default). Without this, a role an
    /// administrator removed kept working on the phone until the token expired, and a deactivated
    /// account kept calling the API. The web app's cookie does not have that gap: the security-stamp
    /// validator re-reads the user every minute (Program.cs). This does the same for the JWT — on
    /// each request it refuses a token whose account is gone or deactivated, and replaces the
    /// roles baked into the token with the user's current ones. The answer is cached for the same
    /// minute, so a busy phone costs one user lookup a minute, not one per call.
    /// </summary>
    public class JwtSessionValidator
    {
        /// <summary>How stale a token's account state may get. Matches the cookie's ValidationInterval.</summary>
        public static readonly TimeSpan RecheckInterval = TimeSpan.FromMinutes(1);

        private readonly UserManager<ApplicationUser> _users;
        private readonly IMemoryCache _cache;

        public JwtSessionValidator(UserManager<ApplicationUser> users, IMemoryCache cache)
        {
            _users = users;
            _cache = cache;
        }

        /// <summary>JwtBearerEvents.OnTokenValidated: runs after the signature and lifetime checks pass.</summary>
        public async Task ValidateAsync(TokenValidatedContext context)
        {
            var principal = context.Principal;
            var identity = principal?.Identity as ClaimsIdentity;
            // JwtTokenService writes the user id as both sub and nameid; inbound mapping turns
            // either into NameIdentifier, and sub survives when mapping is off.
            var userId = principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                         ?? principal?.FindFirstValue(JwtRegisteredClaimNames.Sub);
            if (identity is null || string.IsNullOrWhiteSpace(userId))
            {
                context.Fail("The token does not name a user.");
                return;
            }

            var roles = await CurrentRolesAsync(userId);
            if (roles is null)
            {
                context.Fail("The account is no longer available.");
                return;
            }

            // "role" too, in case a token is ever read with inbound claim mapping turned off.
            foreach (var stale in identity.Claims.Where(c => c.Type == identity.RoleClaimType || c.Type == "role").ToList())
                identity.RemoveClaim(stale);
            foreach (var role in roles)
                identity.AddClaim(new Claim(identity.RoleClaimType, role));
        }

        /// <summary>The user's roles now, or null when the account no longer exists or is deactivated.</summary>
        public async Task<IReadOnlyList<string>?> CurrentRolesAsync(string userId) =>
            await _cache.GetOrCreateAsync(CacheKey(userId), async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = RecheckInterval;
                var user = await _users.FindByIdAsync(userId);
                if (user is null || !user.IsActive) return null;
                IReadOnlyList<string> roles = (await _users.GetRolesAsync(user)).ToArray();
                return roles;
            });

        private static string CacheKey(string userId) => "jwt-session:" + userId;
    }
}
