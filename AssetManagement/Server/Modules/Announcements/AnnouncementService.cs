using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Server.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Modules.Announcements
{
    /// <summary>
    /// Owns every read and write for the Announcements module.
    ///
    /// Module services do not go through AppRepository. It is 3,000 lines with no tests, and the
    /// point of keeping new modules out of it is that it stops growing and can be carved up later
    /// against something smaller than the whole application.
    /// </summary>
    public class AnnouncementService
    {
        private readonly AppDbContext _db;
        private readonly IHubContext<NotificationHub> _hub;
        private readonly AssetManagement.Server.Service.NotificationService _notifications;
        private readonly ILogger<AnnouncementService> _logger;
        private readonly Microsoft.Extensions.Configuration.IConfiguration _config;
        private readonly Microsoft.AspNetCore.Hosting.IWebHostEnvironment _env;
        private readonly AnnouncementAttachmentService? _attachments;
        private readonly AssetManagement.Server.Service.Integration.PushNotificationService? _pushService;

        /// <summary>Signs avatar URLs. The mobile app draws them with an image component that
        /// cannot send credentials, so the URL carries its own authority.</summary>
        private readonly AssetManagement.Server.Security.PrivateFileUrl _fileUrl;

        public AnnouncementService(
            AppDbContext db,
            IHubContext<NotificationHub> hub,
            AssetManagement.Server.Service.NotificationService notifications,
            ILogger<AnnouncementService> logger,
            Microsoft.Extensions.Configuration.IConfiguration config,
            Microsoft.AspNetCore.Hosting.IWebHostEnvironment env,
            // Optional so the existing query tests, which construct this service by hand against
            // in-memory SQLite and never touch a file, do not have to stand up a storage service.
            // Every path that dereferences it is an attachment path and says so.
            AnnouncementAttachmentService? attachments = null,
            AssetManagement.Server.Service.Integration.PushNotificationService? pushService = null,
            AssetManagement.Server.Security.PrivateFileUrl? fileUrl = null)
        {
            _fileUrl = fileUrl ?? AssetManagement.Server.Security.PrivateFileUrl.Ephemeral();
            _db = db;
            _hub = hub;
            _notifications = notifications;
            _logger = logger;
            _config = config;
            _env = env;
            _attachments = attachments;
            _pushService = pushService;
        }

        private AnnouncementAttachmentService Files =>
            _attachments ?? throw new InvalidOperationException(
                "AnnouncementService was built without attachment storage.");

        /// <summary>What a given reader should see, newest first with pinned items on top.</summary>
        public async Task<List<AnnouncementView>> GetFeedAsync(
            string email,
            IReadOnlyCollection<string> roles,
            bool isAdmin = false,
            string? employeeCompanyCode = null)
        {
            var announcements = await _db.Announcement
                .AsNoTracking()
                .Include(a => a.PollOptions)
                .Include(a => a.PollVotes)
                .Include(a => a.Audiences)
                .Include(a => a.Attachments)
                .Include(a => a.Reads)
                .Where(AnnouncementVisibility.VisibleTo(roles, DateTime.UtcNow))
                .OrderByDescending(a => a.IsPinned)
                .ThenByDescending(a => a.PublishedAt)
                .ToListAsync();

            var result = new List<AnnouncementView>();
            foreach (var a in announcements)
            {
                if (!string.IsNullOrWhiteSpace(a.CompanyCode) && !isAdmin)
                {
                    if (string.IsNullOrWhiteSpace(employeeCompanyCode) ||
                        !string.Equals(a.CompanyCode, employeeCompanyCode, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                var view = new AnnouncementView
                {
                    Id = a.Id,
                    Type = a.Type,
                    Title = a.Title,
                    Body = a.Body,
                    IsPinned = a.IsPinned,
                    PublishedAt = a.PublishedAt,
                    PublishedBy = a.PublishedBy ?? string.Empty,
                    IsRead = a.Reads.Any(r => string.Equals(r.UserEmail, email, StringComparison.OrdinalIgnoreCase)),
                    PollClosingDate = a.PollClosingDate,
                    Attachments = ViewOf(a.Attachments)
                };

                if (a.Type == AnnouncementType.Poll)
                {
                    view.Poll = BuildPollDetails(a, email, isAdmin);
                }

                result.Add(view);
            }

            return result;
        }

        /// <summary>Everything, including drafts and archived. For the authoring screen only.</summary>
        public Task<List<Announcement>> GetAllAsync() =>
            _db.Announcement
                .AsNoTracking()
                .Include(a => a.Audiences)
                .Include(a => a.Attachments)
                .Include(a => a.PollOptions)
                .OrderByDescending(a => a.CreatedAt)
                .ToListAsync();

        public Task<Announcement?> GetAsync(int id) =>
            _db.Announcement
                .Include(a => a.Audiences)
                .Include(a => a.Attachments)
                .Include(a => a.PollOptions)
                .Include(a => a.PollVotes)
                .FirstOrDefaultAsync(a => a.Id == id);

        public async Task<Announcement> SaveAsync(Announcement input, string editor)
        {
            if (!input.TargetsEveryone && input.Audiences.Count == 0)
                throw new InvalidOperationException(
                    "An announcement must target at least one role, or everyone.");

            var announcement = input.Id == 0 ? null : await GetAsync(input.Id);

            if (announcement is null)
            {
                announcement = new Announcement
                {
                    CreatedBy = editor,
                    CreatedAt = DateTime.UtcNow
                };
                _db.Announcement.Add(announcement);
            }
            else if (announcement.Status == AnnouncementStatus.Archived)
            {
                throw new InvalidOperationException("An archived announcement cannot be edited.");
            }

            announcement.Title = input.Title;
            announcement.Body = input.Body;
            announcement.IsPinned = input.IsPinned;
            announcement.ExpiresAt = input.ExpiresAt;
            announcement.TargetsEveryone = input.TargetsEveryone;

            // Replace the audience wholesale — diffing a handful of role names would cost more
            // than it saves, and the cascade keeps the old rows from lingering.
            announcement.Audiences.Clear();
            if (!input.TargetsEveryone)
                foreach (var role in input.Audiences.Select(a => a.RoleName).Distinct(StringComparer.Ordinal))
                    announcement.Audiences.Add(new AnnouncementAudience { RoleName = role });

            // input.Attachments is deliberately ignored. Attachments are rows that own a file on
            // disk, so they are only ever created by AddAttachmentsAsync and destroyed by
            // RemoveAttachmentAsync — the two places that also write and delete the bytes. Mirroring
            // the Audiences.Clear() above would let a JSON body invent attachment rows pointing at
            // nothing, and orphan the real files.

            await _db.SaveChangesAsync();
            return announcement;
        }

        // --- attachments ------------------------------------------------------------------

        /// <summary>
        /// Validates and stores files against an existing announcement.
        /// </summary>
        /// <returns>The announcement's full attachment list, or null when no announcement has that id.</returns>
        /// <exception cref="InvalidOperationException">The upload breaks a limit or the announcement
        /// is archived — the caller's mistake, which the controller turns into a 400.</exception>
        public async Task<List<AnnouncementAttachmentView>?> AddAttachmentsAsync(
            int announcementId, IReadOnlyList<IFormFile> files)
        {
            var announcement = await GetAsync(announcementId);
            if (announcement is null) return null;

            if (announcement.Status == AnnouncementStatus.Archived)
                throw new InvalidOperationException("An archived announcement cannot be edited.");

            if (files.Count == 0) return ViewOf(announcement.Attachments);

            if (announcement.Attachments.Count + files.Count > AnnouncementAttachmentLimits.MaxCount)
                throw new InvalidOperationException(
                    $"An announcement can carry at most {AnnouncementAttachmentLimits.MaxCount} attachments.");

            var alreadyUsed = announcement.Attachments.Sum(a => a.SizeBytes);
            if (alreadyUsed + files.Sum(f => f.Length) > AnnouncementAttachmentLimits.MaxTotalBytes)
                throw new InvalidOperationException(
                    $"The attachments come to more than the {AnnouncementAttachmentLimits.MaxTotalBytes / (1024 * 1024)} MB total for one announcement.");

            // Track what this call put on disk so a refusal halfway through leaves nothing behind.
            var written = new List<string>();
            foreach (var file in files)
            {
                var (attachment, error) = await Files.SaveAsync(file);
                if (attachment is null)
                {
                    foreach (var stored in written) Files.Delete(stored);
                    throw new InvalidOperationException(error ?? "The file could not be saved.");
                }

                written.Add(attachment.StoredName);
                announcement.Attachments.Add(attachment);
            }

            try
            {
                await _db.SaveChangesAsync();
            }
            catch
            {
                // The rows never landed, so the bytes must not linger either.
                foreach (var stored in written) Files.Delete(stored);
                throw;
            }

            _logger.LogInformation("Announcement {Id} gained {Count} attachment(s).",
                announcementId, files.Count);

            return ViewOf(announcement.Attachments);
        }

        /// <summary>Removes one attachment and its file. False when it is not on that announcement.</summary>
        public async Task<bool> RemoveAttachmentAsync(int announcementId, int attachmentId)
        {
            // Both ids, always: an attachment id on its own is not proof of anything.
            var attachment = await _db.AnnouncementAttachment
                .FirstOrDefaultAsync(x => x.Id == attachmentId && x.AnnouncementId == announcementId);
            if (attachment is null) return false;

            // File first. If the row goes and this fails, nothing left knows the file is there.
            Files.Delete(attachment.StoredName);
            _db.AnnouncementAttachment.Remove(attachment);
            await _db.SaveChangesAsync();
            return true;
        }

        /// <summary>
        /// Opens an attachment for the download endpoint, having re-checked that this reader may see
        /// the announcement it hangs off.
        ///
        /// This is the whole point of the endpoint. The attachment id is a small integer that anyone
        /// can guess, so it proves nothing on its own; what decides is
        /// <see cref="AnnouncementVisibility"/> — the same rule the feed runs — plus, for authors,
        /// the publish permission, which is what lets a draft's own files be previewed before it goes
        /// out. Anything else gets the same answer as a file that does not exist.
        /// </summary>
        public async Task<(Stream Stream, string ContentType, string FileName)?> OpenAttachmentAsync(
            int announcementId, int attachmentId, IReadOnlyCollection<string> roles, bool canManage)
        {
            var announcements = _db.Announcement.AsNoTracking().Where(a => a.Id == announcementId);
            if (!canManage)
                announcements = announcements.Where(AnnouncementVisibility.VisibleTo(roles, DateTime.UtcNow));

            if (!await announcements.AnyAsync()) return null;

            var attachment = await _db.AnnouncementAttachment.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == attachmentId && x.AnnouncementId == announcementId);
            if (attachment is null) return null;

            var opened = Files.Open(attachment.StoredName);
            return opened is null
                ? null
                : (opened.Value.Stream, opened.Value.ContentType, attachment.FileName);
        }

        private static List<AnnouncementAttachmentView> ViewOf(IEnumerable<AnnouncementAttachment> attachments) =>
            attachments.OrderBy(a => a.Id).Select(a => new AnnouncementAttachmentView
            {
                Id = a.Id,
                FileName = a.FileName,
                ContentType = a.ContentType,
                SizeBytes = a.SizeBytes
            }).ToList();

        /// <summary>
        /// Hard delete. The database cascade takes the audience, read and attachment rows; the files
        /// on disk are nobody's cascade, so they go first — after the row is gone there is no record
        /// that they exist.
        /// </summary>
        public async Task<bool> DeleteAsync(int id)
        {
            var announcement = await _db.Announcement
                .Include(a => a.Attachments)
                .FirstOrDefaultAsync(a => a.Id == id);
            if (announcement is null) return false;

            foreach (var attachment in announcement.Attachments)
                Files.Delete(attachment.StoredName);

            _db.Announcement.Remove(announcement);
            await _db.SaveChangesAsync();

            _logger.LogInformation("Announcement {Id} deleted with {Count} attachment(s).",
                id, announcement.Attachments.Count);
            return true;
        }

        /// <returns>null when no announcement has that id.</returns>
        public async Task<Announcement?> PublishAsync(int id, string publishedBy)
        {
            var announcement = await GetAsync(id);
            if (announcement is null) return null;

            if (!announcement.TargetsEveryone && announcement.Audiences.Count == 0)
                throw new InvalidOperationException(
                    "This announcement targets nobody, so publishing it would do nothing.");

            // Republishing an already-published item must not reset who it was first published by.
            if (announcement.Status != AnnouncementStatus.Published)
            {
                announcement.Status = AnnouncementStatus.Published;
                announcement.PublishedAt = DateTime.UtcNow;
                announcement.PublishedBy = publishedBy;
            }

            await _db.SaveChangesAsync();
            await PushAsync(announcement);

            _logger.LogInformation(
                "Announcement {Id} published by {User} to {Audience}.",
                announcement.Id, publishedBy,
                announcement.TargetsEveryone
                    ? "everyone"
                    : string.Join(", ", announcement.Audiences.Select(a => a.RoleName)));

            return announcement;
        }

        /// <summary>
        /// Today's and upcoming birthdays / work anniversaries, soonest first, derived live from the
        /// employee list. Optionally narrowed to one company. Read-only; nothing is stored.
        /// </summary>
        public async Task<List<CelebrationDto>> UpcomingCelebrationsAsync(int days, string? companyCode = null, string? currentUserEmail = null)
        {
            if (days < 0) days = 0;
            if (days > 366) days = 366;

            var query = _db.Employee.AsNoTracking().Where(e => e.Status != EmployeeStatus.Resigned);
            if (!string.IsNullOrWhiteSpace(companyCode))
                query = query.Where(e => e.CompanyCode == companyCode);

            // Only the handful of columns the calculator needs, so a wide Employee row never loads.
            var people = await query
                .Select(e => new Employee
                {
                    Id = e.Id,
                    EmployeeName = e.EmployeeName,
                    EmailId = e.EmailId,
                    Department = e.Department,
                    CompanyCode = e.CompanyCode,
                    Status = e.Status,
                    DateOfBirth = e.DateOfBirth,
                    DateOfJoin = e.DateOfJoin
                })
                .ToListAsync();

            var today = AssetManagement.Shared.Helpers.IndianStandardTime.Today;
            var list = Celebrations.Upcoming(people, today, days);

            // Flag whoever has an uploaded photo so the widget can show it instead of an icon.
            var idToEmail = people.Where(p => !string.IsNullOrWhiteSpace(p.EmailId))
                .GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().EmailId);
            var celebrantEmails = list.Select(c => idToEmail.GetValueOrDefault(c.EmployeeId))
                .Where(e => !string.IsNullOrWhiteSpace(e)).Distinct().ToList();

            var celebrantIds = list.Select(c => c.EmployeeId).Distinct().ToList();
            var photoMap = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => celebrantIds.Contains(f.EmployeeId))
                .ToDictionaryAsync(f => f.EmployeeId, f => f.ProfilePhotoFile);

            var baseUrl = (_config["ExternalApi:PublicAssetBaseUrl"] ?? "https://credenthr.credentinfotech.com").TrimEnd('/');
            var withPhoto = celebrantEmails.Count > 0
                ? (await _db.UserProfilePicUpld.AsNoTracking()
                    .Where(p => celebrantEmails.Contains(p.Email) && p.ProfileImage != null)
                    .Select(p => p.Email).ToListAsync())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var c in list)
            {
                var email = idToEmail.GetValueOrDefault(c.EmployeeId);
                var hasUpld = email != null && withPhoto.Contains(email);
                photoMap.TryGetValue(c.EmployeeId, out var pf);

                if (!string.IsNullOrWhiteSpace(pf))
                {
                    c.ProfilePhotoUrl = _fileUrl.Signed(baseUrl, "EmployeesZone", pf);
                    c.HasPhoto = true;
                }
                else if (hasUpld)
                {
                    c.HasPhoto = true;
                }
            }

            // Whose day is it today — the only ones that carry a wish/auto-wish state.
            var todays = list.Where(c => c.DaysAway == 0).ToList();
            if (todays.Count > 0)
            {
                var autoWished = await GreetingsRanTodayAsync(today);
                var myWishes = string.IsNullOrWhiteSpace(currentUserEmail)
                    ? new HashSet<(int, CelebrationType)>()
                    : (await _db.CelebrationWish.AsNoTracking()
                        .Where(w => w.OccurredOn == today && w.WisherEmail == currentUserEmail)
                        .Select(w => new { w.CelebrantEmployeeId, w.Type })
                        .ToListAsync())
                        .Select(w => (w.CelebrantEmployeeId, w.Type))
                        .ToHashSet();

                foreach (var c in todays)
                {
                    c.AutoWished = autoWished;
                    c.WishedByMe = myWishes.Contains((c.EmployeeId, c.Type));
                }
            }

            return list;
        }

        /// <summary>The celebrant's uploaded profile photo bytes, or null when they have none.</summary>
        public async Task<byte[]?> CelebrantPhotoAsync(int employeeId)
        {
            var email = await _db.Employee.AsNoTracking()
                .Where(e => e.Id == employeeId).Select(e => e.EmailId).FirstOrDefaultAsync();
            
            if (!string.IsNullOrWhiteSpace(email))
            {
                var img = await _db.UserProfilePicUpld.AsNoTracking()
                    .Where(p => p.Email == email).Select(p => p.ProfileImage).FirstOrDefaultAsync();
                if (img != null && img.Length > 0) return img;
            }

            var photoFile = await _db.EmployeeFilesMapping.AsNoTracking()
                .Where(f => f.EmployeeId == employeeId).Select(f => f.ProfilePhotoFile).FirstOrDefaultAsync();

            if (!string.IsNullOrWhiteSpace(photoFile) && _env != null)
            {
                var filePath = System.IO.Path.Combine(_env.WebRootPath, "EmployeesZone", photoFile);
                if (System.IO.File.Exists(filePath))
                {
                    return await System.IO.File.ReadAllBytesAsync(filePath);
                }
            }

            return null;
        }

        /// <summary>Records a peer's wish for today's celebrant and rings the celebrant's bell. Idempotent
        /// per (celebrant, wisher, type, day) via the unique index.</summary>
        /// <returns>An error message when the wish is not valid, otherwise null.</returns>
        public async Task<string?> WishAsync(int celebrantEmployeeId, CelebrationType type, string wisherEmail)
        {
            if (string.IsNullOrWhiteSpace(wisherEmail))
                return "You must be signed in to send a wish.";

            var celebrant = await _db.Employee.AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == celebrantEmployeeId && e.Status != EmployeeStatus.Resigned);
            if (celebrant is null)
                return "That employee could not be found.";

            var today = AssetManagement.Shared.Helpers.IndianStandardTime.Today;

            // Guard: only today's real celebrant of that type can be wished — no arbitrary pinging.
            var isToday = type == CelebrationType.Birthday
                ? Celebrations.IsBirthdayToday(celebrant, today)
                : Celebrations.AnniversaryYearsToday(celebrant, today) > 0;
            if (!isToday)
                return "It isn't their celebration today.";

            if (string.Equals(celebrant.EmailId, wisherEmail, StringComparison.OrdinalIgnoreCase))
                return "That's your own celebration — enjoy it!";

            // De-dupe in the common case; the unique index is the real guarantee.
            var already = await _db.CelebrationWish.AnyAsync(w =>
                w.CelebrantEmployeeId == celebrantEmployeeId && w.WisherEmail == wisherEmail &&
                w.Type == type && w.OccurredOn == today);
            if (already) return null; // Treat a repeat as success — they've already wished.

            _db.CelebrationWish.Add(new CelebrationWish
            {
                CelebrantEmployeeId = celebrantEmployeeId,
                WisherEmail = wisherEmail,
                Type = type,
                OccurredOn = today,
                CreatedAt = DateTime.UtcNow
            });

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Two tabs wished at once; the unique index kept it to one. Already-wished is the outcome.
                _db.ChangeTracker.Clear();
                return null;
            }

            var occasion = type == CelebrationType.Birthday ? "a happy birthday 🎂" : "a happy work anniversary 🎊";
            if (!string.IsNullOrWhiteSpace(celebrant.EmailId))
                await _notifications.AddNotification(
                    $"wished you {occasion}", initiatorEmail: wisherEmail, recipientEmail: celebrant.EmailId);

            return null;
        }

        /// <summary>Whether the daily greeting job has already run today (its watermark is stamped with
        /// today's date). Kept in sync with the key AnnouncementNotifier writes.</summary>
        private async Task<bool> GreetingsRanTodayAsync(DateOnly today)
        {
            var stamp = today.ToString("yyyy-MM-dd");
            var watermark = await _db.AppSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == "Announcement:GreetingsLastRun");
            return watermark?.Value == stamp;
        }

        public async Task<bool> ArchiveAsync(int id)
        {
            var announcement = await _db.Announcement.FindAsync(id);
            if (announcement is null) return false;

            announcement.Status = AnnouncementStatus.Archived;
            await _db.SaveChangesAsync();
            return true;
        }

        public async Task MarkReadAsync(int id, string email)
        {
            if (await _db.AnnouncementRead.AnyAsync(r => r.AnnouncementId == id && r.UserEmail == email))
                return;

            _db.AnnouncementRead.Add(new AnnouncementRead
            {
                AnnouncementId = id,
                UserEmail = email,
                ReadAt = DateTime.UtcNow
            });

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Two tabs opened the same announcement at once. The unique index on
                // (AnnouncementId, UserEmail) is what actually guarantees one receipt; the check
                // above only avoids the round-trip in the common case. Already-read is the
                // outcome either way.
                _db.ChangeTracker.Clear();
            }
        }

        /// <summary>
        /// Pushes to the role groups the announcement targets rather than to every connection.
        /// Clients.All would hand it to anyone connected — including the anonymous onboarding
        /// pages, which hold a hub connection but no identity.
        /// </summary>
        private async Task PushAsync(Announcement announcement)
        {
            var payload = new AnnouncementView
            {
                Id = announcement.Id,
                Type = announcement.Type,
                Title = announcement.Title,
                Body = announcement.Body,
                IsPinned = announcement.IsPinned,
                PublishedAt = announcement.PublishedAt,
                PublishedBy = announcement.PublishedBy ?? string.Empty,
                PollClosingDate = announcement.PollClosingDate,
                IsRead = false,
                Attachments = ViewOf(announcement.Attachments),
                Poll = announcement.Type == AnnouncementType.Poll ? BuildPollDetails(announcement, string.Empty, isAdmin: false) : null
            };

            var groups = announcement.TargetsEveryone
                ? new[] { NotificationHub.SignedInGroup }
                : announcement.Audiences.Select(a => NotificationHub.RoleGroup(a.RoleName)).ToArray();

            foreach (var group in groups)
                await _hub.Clients.Group(group).SendAsync("ReceiveAnnouncement", payload);

            if (_pushService != null)
            {
                try
                {
                    var prefix = announcement.Type == AnnouncementType.Poll ? "📊 Poll: " : "📢 ";
                    var pushBody = string.IsNullOrWhiteSpace(announcement.Body)
                        ? "A new announcement has been published."
                        : (announcement.Body.Length > 100 ? announcement.Body.Substring(0, 97) + "..." : announcement.Body);
                    await _pushService.SendPushToAllAsync(prefix + announcement.Title, pushBody, "Home");
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[AnnouncementService] Push broadcast failed for announcement {Id}", announcement.Id);
                }
            }
        }

        // ============================ Polls ============================

        public static PollDetailsView BuildPollDetails(Announcement announcement, string email, bool isAdmin)
        {
            var now = DateTime.UtcNow;
            var isClosed = announcement.PollClosingDate.HasValue && announcement.PollClosingDate.Value <= now;
            var userVote = announcement.PollVotes
                .FirstOrDefault(v => !string.IsNullOrEmpty(email) && string.Equals(v.UserEmail, email, StringComparison.OrdinalIgnoreCase));
            var hasVoted = userVote != null;
            var showResults = isAdmin || hasVoted || isClosed;
            var totalVotes = announcement.PollVotes.Count;

            var options = announcement.PollOptions
                .OrderBy(o => o.DisplayOrder)
                .ThenBy(o => o.Id)
                .Select(o =>
                {
                    int? count = null;
                    double? pct = null;
                    if (showResults)
                    {
                        count = announcement.PollVotes.Count(v => v.PollOptionId == o.Id);
                        pct = totalVotes > 0 ? Math.Round((double)count.Value * 100.0 / totalVotes, 1) : 0.0;
                    }
                    return new PollOptionView
                    {
                        Id = o.Id,
                        Text = o.Text,
                        DisplayOrder = o.DisplayOrder,
                        VoteCount = count,
                        Percentage = pct
                    };
                }).ToList();

            return new PollDetailsView
            {
                AnnouncementId = announcement.Id,
                Question = announcement.Title,
                ClosingDate = announcement.PollClosingDate,
                IsClosed = isClosed,
                HasVoted = hasVoted,
                SelectedOptionId = userVote?.PollOptionId,
                TotalVotes = showResults ? totalVotes : null,
                CanVote = !isClosed,
                CanChangeVote = !isClosed,
                Options = options
            };
        }

        public async Task<Announcement> CreatePollAsync(CreatePollRequest request, string creatorEmail)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            var question = (request.Question ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(question))
                throw new InvalidOperationException("Poll question is required.");

            if (question.Length > 200)
                throw new InvalidOperationException("Poll question cannot exceed 200 characters.");

            var options = (request.Options ?? new List<string>())
                .Select(o => (o ?? string.Empty).Trim())
                .Where(o => !string.IsNullOrEmpty(o))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (options.Count < 2 || options.Count > 6)
                throw new InvalidOperationException("A poll must have between 2 and 6 distinct options.");

            if (request.ClosingDate.HasValue && request.ClosingDate.Value <= DateTime.UtcNow)
                throw new InvalidOperationException("Closing date must be in the future.");

            if (!request.TargetsEveryone && (request.TargetRoles == null || request.TargetRoles.Count == 0))
                throw new InvalidOperationException("A poll must target at least one role, or everyone.");

            var announcement = new Announcement
            {
                Title = question,
                Body = question,
                Type = AnnouncementType.Poll,
                Status = AnnouncementStatus.Published,
                TargetsEveryone = request.TargetsEveryone,
                PollClosingDate = request.ClosingDate,
                CompanyCode = string.IsNullOrWhiteSpace(request.CompanyCode) ? null : request.CompanyCode.Trim(),
                CreatedBy = creatorEmail,
                PublishedBy = creatorEmail,
                CreatedAt = DateTime.UtcNow,
                PublishedAt = DateTime.UtcNow
            };

            if (!request.TargetsEveryone && request.TargetRoles != null)
            {
                foreach (var role in request.TargetRoles.Distinct(StringComparer.Ordinal))
                    announcement.Audiences.Add(new AnnouncementAudience { RoleName = role });
            }

            for (int i = 0; i < options.Count; i++)
            {
                announcement.PollOptions.Add(new AnnouncementPollOption
                {
                    Text = options[i],
                    DisplayOrder = i
                });
            }

            _db.Announcement.Add(announcement);
            await _db.SaveChangesAsync();

            await PushAsync(announcement);

            _logger.LogInformation("Poll {Id} created and published by {User} with {OptionCount} options.",
                announcement.Id, creatorEmail, options.Count);

            return announcement;
        }

        public async Task<PollDetailsView> VotePollAsync(
            int announcementId,
            int pollOptionId,
            string userEmail,
            IReadOnlyCollection<string>? roles,
            string? employeeCompanyCode,
            int? employeeId = null,
            bool isAdmin = false)
        {
            if (string.IsNullOrWhiteSpace(userEmail))
                throw new UnauthorizedAccessException("User email is required.");

            var announcement = await _db.Announcement
                .Include(a => a.Audiences)
                .Include(a => a.PollOptions)
                .Include(a => a.PollVotes)
                .FirstOrDefaultAsync(a => a.Id == announcementId);

            if (announcement == null || announcement.Type != AnnouncementType.Poll)
                throw new KeyNotFoundException("Poll not found.");

            if (announcement.Status != AnnouncementStatus.Published)
                throw new InvalidOperationException("Poll is not published.");

            if (announcement.ExpiresAt.HasValue && announcement.ExpiresAt.Value <= DateTime.UtcNow)
                throw new InvalidOperationException("Poll has expired.");

            // Scope check:
            bool inScope = announcement.TargetsEveryone
                || (roles != null && announcement.Audiences.Any(aud => roles.Contains(aud.RoleName)));

            if (!inScope && !isAdmin)
                throw new UnauthorizedAccessException("Employee is not in scope for this poll.");

            if (!string.IsNullOrWhiteSpace(announcement.CompanyCode))
            {
                if (string.IsNullOrWhiteSpace(employeeCompanyCode) ||
                    !string.Equals(announcement.CompanyCode, employeeCompanyCode, StringComparison.OrdinalIgnoreCase))
                {
                    if (!isAdmin)
                        throw new UnauthorizedAccessException("Employee company is not in scope for this poll.");
                }
            }

            // Closing date check:
            if (announcement.PollClosingDate.HasValue && announcement.PollClosingDate.Value <= DateTime.UtcNow)
                throw new InvalidOperationException("Voting has closed for this poll.");

            // Option check:
            var option = announcement.PollOptions.FirstOrDefault(o => o.Id == pollOptionId);
            if (option == null)
                throw new InvalidOperationException("Selected option does not belong to this poll.");

            // Vote or change vote:
            var existingVote = announcement.PollVotes
                .FirstOrDefault(v => string.Equals(v.UserEmail, userEmail, StringComparison.OrdinalIgnoreCase));

            if (existingVote != null)
            {
                existingVote.PollOptionId = pollOptionId;
                existingVote.UpdatedAt = DateTime.UtcNow;
                if (employeeId.HasValue && !existingVote.EmployeeId.HasValue)
                    existingVote.EmployeeId = employeeId;
            }
            else
            {
                var newVote = new AnnouncementPollVote
                {
                    AnnouncementId = announcementId,
                    PollOptionId = pollOptionId,
                    UserEmail = userEmail,
                    EmployeeId = employeeId,
                    VotedAt = DateTime.UtcNow
                };
                announcement.PollVotes.Add(newVote);
            }

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                _db.ChangeTracker.Clear();
                var reloaded = await _db.AnnouncementPollVote
                    .FirstOrDefaultAsync(v => v.AnnouncementId == announcementId && v.UserEmail == userEmail);
                if (reloaded != null)
                {
                    reloaded.PollOptionId = pollOptionId;
                    reloaded.UpdatedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync();
                }
            }

            return BuildPollDetails(announcement, userEmail, isAdmin);
        }

        public async Task<PollDetailsView?> GetPollAsync(
            int announcementId,
            string userEmail,
            IReadOnlyCollection<string>? roles,
            string? employeeCompanyCode,
            bool isAdmin = false)
        {
            var announcement = await _db.Announcement
                .AsNoTracking()
                .Include(a => a.Audiences)
                .Include(a => a.PollOptions)
                .Include(a => a.PollVotes)
                .FirstOrDefaultAsync(a => a.Id == announcementId && a.Type == AnnouncementType.Poll);

            if (announcement == null) return null;

            if (announcement.Status != AnnouncementStatus.Published && !isAdmin)
                return null;

            bool inScope = announcement.TargetsEveryone
                || (roles != null && announcement.Audiences.Any(aud => roles.Contains(aud.RoleName)));

            if (!string.IsNullOrWhiteSpace(announcement.CompanyCode))
            {
                if (string.IsNullOrWhiteSpace(employeeCompanyCode) ||
                    !string.Equals(announcement.CompanyCode, employeeCompanyCode, StringComparison.OrdinalIgnoreCase))
                {
                    inScope = false;
                }
            }

            if (!inScope && !isAdmin)
                return null;

            return BuildPollDetails(announcement, userEmail, isAdmin);
        }
    }
}
