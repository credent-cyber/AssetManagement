using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using AssetManagement.DataContext.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace AssetManagement.Server.Service.ExternalApi
{
    /// <summary>
    /// Issues short-lived JWTs for external API consumers. Signing key, issuer,
    /// audience and lifetime all come from the <c>ExternalApi:Jwt</c> config
    /// section. This service is used ONLY by the external API — the internal
    /// Blazor app never touches it.
    /// </summary>
    public class JwtTokenService
    {
        private readonly IConfiguration _config;

        public JwtTokenService(IConfiguration config)
        {
            _config = config;
        }

        public int ExpiryMinutes =>
            _config.GetValue<int?>("ExternalApi:Jwt:ExpiryMinutes") ?? 120;

        public string Issuer =>
            _config.GetValue<string>("ExternalApi:Jwt:Issuer") ?? "AssetManagement";

        public string Audience =>
            _config.GetValue<string>("ExternalApi:Jwt:Audience") ?? "AssetManagement.External";

        public string SigningKey =>
            _config.GetValue<string>("ExternalApi:Jwt:Key")
            ?? throw new InvalidOperationException("ExternalApi:Jwt:Key is not configured.");

        public SymmetricSecurityKey GetSecurityKey() =>
            new(Encoding.UTF8.GetBytes(SigningKey));

        /// <summary>
        /// Builds a signed JWT for the given user. Claims include the user id,
        /// email, display name and each role — enough for the partner backend to
        /// authorize the mobile session.
        /// </summary>
        public (string Token, DateTime ExpiresAtUtc) CreateToken(ApplicationUser user, IEnumerable<string> roles)
        {
            var now = DateTime.UtcNow;
            var expires = now.AddMinutes(ExpiryMinutes);

            var claims = new List<Claim>
            {
                new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                new(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new(ClaimTypes.Name, user.UserName ?? user.Email ?? string.Empty),
                new(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
            };

            foreach (var role in roles)
            {
                if (!string.IsNullOrWhiteSpace(role))
                    claims.Add(new Claim(ClaimTypes.Role, role));
            }

            var creds = new SigningCredentials(GetSecurityKey(), SecurityAlgorithms.HmacSha256);

            var jwt = new JwtSecurityToken(
                issuer: Issuer,
                audience: Audience,
                claims: claims,
                notBefore: now,
                expires: expires,
                signingCredentials: creds);

            var token = new JwtSecurityTokenHandler().WriteToken(jwt);
            return (token, expires);
        }
    }
}
