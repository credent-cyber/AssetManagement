using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Service.ExternalApi
{
    /// <summary>
    /// Generates, hashes and validates API keys for external clients. Keys are
    /// stored only as SHA-256 hashes; the plaintext is returned once at creation.
    /// </summary>
    public class ApiKeyService
    {
        private readonly AppDbContext _db;

        public ApiKeyService(AppDbContext db)
        {
            _db = db;
        }

        /// <summary>
        /// Creates a new key: builds a random secret, stores its hash, and returns
        /// both the persisted client record and the one-time plaintext key.
        /// </summary>
        public async Task<(ApiClient Client, string PlainTextKey)> CreateAsync(
            string name, DateTime? expiresOn, string createdBy, IEnumerable<string>? scopes = null)
        {
            // 32 random bytes -> URL-safe base64 (~43 chars), prefixed for clarity.
            var randomBytes = RandomNumberGenerator.GetBytes(32);
            var secret = Convert.ToBase64String(randomBytes)
                .Replace("+", "").Replace("/", "").Replace("=", "");

            var plainTextKey = ExternalApiConstants.KeyPrefixLabel + secret;

            var scopeCsv = scopes == null
                ? string.Empty
                : string.Join(",", scopes.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct());

            var client = new ApiClient
            {
                Name = string.IsNullOrWhiteSpace(name) ? "Unnamed client" : name.Trim(),
                KeyHash = Hash(plainTextKey),
                KeyPrefix = plainTextKey.Substring(0, Math.Min(plainTextKey.Length, ExternalApiConstants.KeyPrefixLabel.Length + 6)),
                Last4 = plainTextKey.Length >= 4 ? plainTextKey[^4..] : plainTextKey,
                Scopes = scopeCsv,
                IsActive = true,
                CreatedOn = IndianStandardTime.Now,
                CreatedBy = createdBy ?? string.Empty,
                ExpiresOn = expiresOn
            };

            _db.ApiClients.Add(client);
            await _db.SaveChangesAsync();

            return (client, plainTextKey);
        }

        /// <summary>
        /// Validates a presented key. Returns the matching active, non-expired
        /// client or null. Updates LastUsedOn on success.
        /// </summary>
        public async Task<ApiClient?> ValidateAsync(string? presentedKey)
        {
            if (string.IsNullOrWhiteSpace(presentedKey))
                return null;

            var hash = Hash(presentedKey.Trim());
            var client = await _db.ApiClients.FirstOrDefaultAsync(c => c.KeyHash == hash);

            if (client == null || !client.IsActive)
                return null;

            if (client.ExpiresOn.HasValue && client.ExpiresOn.Value < IndianStandardTime.Now)
                return null;

            client.LastUsedOn = IndianStandardTime.Now;
            try { await _db.SaveChangesAsync(); } catch { /* best-effort last-used stamp */ }

            return client;
        }

        public static string Hash(string value)
        {
            using var sha = SHA256.Create();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
            return Convert.ToHexString(bytes); // uppercase hex
        }
    }
}
