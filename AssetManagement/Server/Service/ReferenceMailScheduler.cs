using AssetManagement.DataContext;
using AssetManagement.Server.EmailService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace AssetManagement.Server.Service
{
    public class ReferenceMailScheduler
    {
        private readonly AppDbContext _db;
        private readonly IMailService _mail;
        private readonly IConfiguration _config;

        public ReferenceMailScheduler(AppDbContext db, IMailService mail, IConfiguration config)
        {
            _db = db;
            _mail = mail;
            _config = config;
        }

        public async Task RunAsync()
        {
            var baseUrl = (_config["AppBaseUrl"] ?? "https://localhost:7053").TrimEnd('/');
            var now = DateTime.Now;

            var rows = await _db.EmployeeOnboarding
                .Where(x =>
                    x.IsReplied == true &&
                    x.TentativeDate != null &&
                    now >= x.TentativeDate.Value.AddMinutes(2) &&
                    x.ReferenceMailSentAt == null &&
                    x.ReferenceConfirmed == null &&
                    !string.IsNullOrWhiteSpace(x.ReferenceEmail)
                )
                .ToListAsync();

            foreach (var row in rows)
            {
                // ✅ baseUrl already contains /asset in production
                var confirmUrl = $"{baseUrl}/reference-confirm/{row.SecurityStamp}";

                var path = Directory.GetParent(Directory.GetCurrentDirectory())!.Parent!.FullName
                           + "\\AssetManagement\\Client\\wwwroot\\EmailTemplets\\ReferenceConfirmTemplate.txt";

                var raw = System.IO.File.ReadAllText(path);

                var contents = raw
                    .Replace("###ReferenceName###", row.ReferenceName ?? row.ReferenceEmail)
                    .Replace("###CandidateName###", row.Name)
                    .Replace("###CompanyName###", row.CompanyName)
                    .Replace("###RETURN_URL###", confirmUrl)
                    .Replace("###HRName###", "Pradeep Sharma")
                    .Replace("###HRMobile###", "9312291234");


                await _mail.SendEmailAsync(row.ReferenceEmail, "Please Confirm Employee Joining", contents);

                row.ReferenceMailSentAt = DateTime.Now;
                _db.EmployeeOnboarding.Update(row);
                await _db.SaveChangesAsync();
            }
        }
    }
        }
    
