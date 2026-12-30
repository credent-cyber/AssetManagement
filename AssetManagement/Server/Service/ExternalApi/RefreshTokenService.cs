using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace AssetManagement.Server.Service.ExternalApi
{
    /// <summary>
    /// Issues, validates and rotates long-lived refresh tokens for external
    /// (mobile) sessions. Only SHA-256 hashes are stored; tokens are single-use
    /// (rotated on refresh).
    /// </summary>
    public class RefreshTokenService
    {
        private readonly AppDbContext _db;
        private readonly IConfiguration _config;

        public RefreshTokenService(AppDbContext db, IConfiguration config)
        {
            _db = db;
            _config = config;
        }

        public int RefreshExpiryDays =>
            _config.GetValue<int?>("ExternalApi:Jwt:RefreshExpiryDays") ?? 30;

        /// <summary>Creates and persists a new refresh token for a user.</summary>
        public async Task<(string PlainToken, DateTime ExpiresOn)> IssueAsync(Guid userId, int? apiClientId)
        {
            var plain = GenerateToken();
            var entity = new ExternalRefreshToken
            {
                UserId = userId.ToString(),
                TokenHash = ApiKeyService.Hash(plain),
                ApiClientId = apiClientId,
                CreatedOn = IndianStandardTime.Now,
                ExpiresOn = IndianStandardTime.Now.AddDays(RefreshExpiryDays)
            };
            _db.ExternalRefreshTokens.Add(entity);
            await _db.SaveChangesAsync();
            return (plain, entity.ExpiresOn);
        }

        /// <summary>
        /// Validates a presented refresh token. Returns the stored token entity if
        /// it is active (not revoked, not expired), otherwise null.
        /// </summary>
        public async Task<ExternalRefreshToken?> ValidateAsync(string? presented)
        {
            if (string.IsNullOrWhiteSpace(presented))
                return null;

            var hash = ApiKeyService.Hash(presented.Trim());
            var token = await _db.ExternalRefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash);

            if (token == null || token.RevokedOn != null || token.ExpiresOn <= IndianStandardTime.Now)
                return null;

            return token;
        }

        /// <summary>Revokes a token (used on rotation and logout).</summary>
        public async Task RevokeAsync(ExternalRefreshToken token)
        {
            token.RevokedOn = IndianStandardTime.Now;
            await _db.SaveChangesAsync();
        }

        /// <summary>
        /// Rotates a token: revokes the old one and issues a fresh token for the
        /// same user. Returns the new plaintext token and its expiry.
        /// </summary>
        public async Task<(string PlainToken, DateTime ExpiresOn)> RotateAsync(ExternalRefreshToken old)
        {
            old.RevokedOn = IndianStandardTime.Now;

            var plain = GenerateToken();
            var entity = new ExternalRefreshToken
            {
                UserId = old.UserId,
                TokenHash = ApiKeyService.Hash(plain),
                ApiClientId = old.ApiClientId,
                CreatedOn = IndianStandardTime.Now,
                ExpiresOn = IndianStandardTime.Now.AddDays(RefreshExpiryDays)
            };
            _db.ExternalRefreshTokens.Add(entity);
            await _db.SaveChangesAsync();
            return (plain, entity.ExpiresOn);
        }

        private static string GenerateToken()
        {
            var bytes = RandomNumberGenerator.GetBytes(32);
            return Convert.ToBase64String(bytes)
                .Replace("+", "").Replace("/", "").Replace("=", "");
        }
    }
}
