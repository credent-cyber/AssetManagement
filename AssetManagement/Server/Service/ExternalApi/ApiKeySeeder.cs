using System;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.External;
using AssetManagement.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AssetManagement.Server.Service.ExternalApi
{
    /// <summary>
    /// Seeds the API key the mobile application authenticates with.
    ///
    /// This key used to be a <c>const string</c> in this file, which made it a published
    /// credential: present in the repository, in every clone, and in the mobile bundle. It was
    /// also seeded with <c>Scopes = string.Empty</c>, which the authorization filter read as
    /// "every scope". Any reader of the source therefore held a permanent, non-expiring,
    /// all-scopes key to the entire external API.
    ///
    /// It now comes from configuration — <c>ExternalApi:DefaultApiKey</c>, supplied in production
    /// as the environment variable <c>ExternalApi__DefaultApiKey</c> and never written to
    /// appsettings. When it is absent nothing is seeded: an environment with no key configured
    /// should have no key, rather than fall back to one everybody knows.
    /// </summary>
    public static class ApiKeySeeder
    {
        /// <summary>
        /// What the mobile app actually needs, enumerated rather than left blank so the key
        /// reaches these and nothing else. Adding an endpoint no longer widens it silently.
        /// </summary>
        private static readonly string[] MobileScopes =
        {
            ApiScopes.Login,
            ApiScopes.ProfileRead,
            ApiScopes.ProfileRoster,
            ApiScopes.ProfileManage,
            ApiScopes.LeaveRead,
            ApiScopes.LeaveApply,
            ApiScopes.LeaveApprove,
            ApiScopes.AttendanceRead,
            ApiScopes.AttendancePunch,
            ApiScopes.AttendanceApprove,
            ApiScopes.AnnouncementsRead,
            ApiScopes.AnnouncementsSend,
            ApiScopes.PerformanceRead,
            ApiScopes.PerformanceFeedback,
        };

        public static async Task SeedAsync(AppDbContext db, IConfiguration config, ILogger logger)
        {
            var key = config["ExternalApi:DefaultApiKey"];

            if (string.IsNullOrWhiteSpace(key))
            {
                logger.LogInformation(
                    "No ExternalApi:DefaultApiKey configured, so no API key was seeded. Set " +
                    "ExternalApi__DefaultApiKey to provision the mobile client's key.");
                return;
            }

            var hash = ApiKeyService.Hash(key);
            var existing = await db.ApiClients.FirstOrDefaultAsync(c => c.KeyHash == hash);
            if (existing != null)
            {
                var newScopes = string.Join(",", MobileScopes);
                if (existing.Scopes != newScopes)
                {
                    existing.Scopes = newScopes;
                    await db.SaveChangesAsync();
                    logger.LogInformation("Updated existing mobile API key with required scopes.");
                }
                return;
            }

            db.ApiClients.Add(new ApiClient
            {
                Name = "Mobile App Client",
                KeyHash = hash,
                KeyPrefix = key.Substring(0, Math.Min(key.Length, ExternalApiConstants.KeyPrefixLabel.Length + 6)),
                Last4 = key.Length >= 4 ? key[^4..] : key,
                Scopes = string.Join(",", MobileScopes),
                IsActive = true,
                CreatedOn = IndianStandardTime.Now,
                CreatedBy = "SystemSeeder",
                ExpiresOn = null
            });

            await db.SaveChangesAsync();
            logger.LogInformation("Seeded the mobile API key with {Count} scopes.", MobileScopes.Length);
        }
    }
}
