using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Announcements;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Announcements
{
    /// <summary>
    /// Reads and writes the admin-editable wish wording, stored as AppSettings rows. Anything unset (or
    /// blanked) falls back to the defaults in <see cref="GreetingTemplates"/>, so the greeting job always
    /// has something to send.
    /// </summary>
    public class GreetingContentService
    {
        private readonly AppDbContext _db;

        public GreetingContentService(AppDbContext db) => _db = db;

        private static class Keys
        {
            public const string BdaySubject = "Greeting:Birthday:EmailSubject";
            public const string BdayBody = "Greeting:Birthday:EmailBody";
            public const string BdayWhatsApp = "Greeting:Birthday:WhatsApp";
            public const string AnnSubject = "Greeting:Anniversary:EmailSubject";
            public const string AnnBody = "Greeting:Anniversary:EmailBody";
            public const string AnnWhatsApp = "Greeting:Anniversary:WhatsApp";
        }

        /// <summary>The current wording, with defaults filled in for anything unset.</summary>
        public async Task<GreetingSettingsDto> GetAsync()
        {
            var map = await _db.AppSettings.AsNoTracking()
                .Where(s => s.Key.StartsWith("Greeting:"))
                .ToDictionaryAsync(s => s.Key, s => s.Value);

            string V(string key, string def) =>
                map.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : def;

            return new GreetingSettingsDto
            {
                BirthdayEmailSubject = V(Keys.BdaySubject, GreetingTemplates.DefaultBirthdayEmailSubject),
                BirthdayEmailBody = V(Keys.BdayBody, GreetingTemplates.DefaultBirthdayEmailBody),
                BirthdayWhatsApp = V(Keys.BdayWhatsApp, GreetingTemplates.DefaultBirthdayWhatsApp),
                AnniversaryEmailSubject = V(Keys.AnnSubject, GreetingTemplates.DefaultAnniversaryEmailSubject),
                AnniversaryEmailBody = V(Keys.AnnBody, GreetingTemplates.DefaultAnniversaryEmailBody),
                AnniversaryWhatsApp = V(Keys.AnnWhatsApp, GreetingTemplates.DefaultAnniversaryWhatsApp),
            };
        }

        public async Task SaveAsync(GreetingSettingsDto dto)
        {
            await UpsertAsync(Keys.BdaySubject, dto.BirthdayEmailSubject);
            await UpsertAsync(Keys.BdayBody, dto.BirthdayEmailBody);
            await UpsertAsync(Keys.BdayWhatsApp, dto.BirthdayWhatsApp);
            await UpsertAsync(Keys.AnnSubject, dto.AnniversaryEmailSubject);
            await UpsertAsync(Keys.AnnBody, dto.AnniversaryEmailBody);
            await UpsertAsync(Keys.AnnWhatsApp, dto.AnniversaryWhatsApp);
            await _db.SaveChangesAsync();
        }

        private async Task UpsertAsync(string key, string? value)
        {
            var row = await _db.AppSettings.FirstOrDefaultAsync(s => s.Key == key);
            if (row is null)
                _db.AppSettings.Add(new AppSetting { Key = key, Value = value ?? string.Empty });
            else
                row.Value = value ?? string.Empty;
        }
    }
}
