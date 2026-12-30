using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AssetManagement.Dto;
using AssetManagement.Dto.Modules.Announcements;
using AssetManagement.Dto.Modules.Events;
using AssetManagement.Dto.Modules.Leave;
using AssetManagement.Dto.Modules.Exit;
using AssetManagement.Dto.Modules.Policies;
using AssetManagement.Dto.Models;

namespace AssetManagement.DataContext
{
    public class AppDbContext : DbContext
    {
        public override int SaveChanges()
        {
            StampConcurrencyTokens();
            return base.SaveChanges();
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            StampConcurrencyTokens();
            return base.SaveChangesAsync(cancellationToken);
        }

        /// <summary>
        /// Gives every inserted or modified concurrency-stamped entity a fresh token. EF keeps the
        /// value that was loaded as the original and puts it in the update's WHERE clause, so a
        /// second writer whose loaded token no longer matches gets zero rows and a
        /// DbUpdateConcurrencyException — which is the whole point, and which a SQLite rowversion
        /// would not deliver.
        /// </summary>
        private void StampConcurrencyTokens()
        {
            foreach (var entry in ChangeTracker.Entries<Dto.IConcurrencyStamped>())
                if (entry.State is EntityState.Added or EntityState.Modified)
                    entry.Entity.ConcurrencyToken = Guid.NewGuid();
        }

        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        // Announcements module. Owned by Server/Modules/Announcements — only its DbSets live
        // here, because the app has a single context.
        public DbSet<Announcement> Announcement { get; set; }
        public DbSet<AnnouncementAudience> AnnouncementAudience { get; set; }
        public DbSet<AnnouncementRead> AnnouncementRead { get; set; }
        public DbSet<AnnouncementAttachment> AnnouncementAttachment { get; set; }
        public DbSet<AnnouncementPollOption> AnnouncementPollOption { get; set; }
        public DbSet<AnnouncementPollVote> AnnouncementPollVote { get; set; }
        public DbSet<CelebrationWish> CelebrationWish { get; set; }
        public DbSet<CompanyEvent> CompanyEvent { get; set; }

        // Leave module. Owned by Server/Modules/Leave.
        public DbSet<LeaveType> LeaveType { get; set; }
        public DbSet<Holiday> Holiday { get; set; }
        public DbSet<WeeklyOff> WeeklyOff { get; set; }
        public DbSet<WorkingDayOverride> WorkingDayOverride { get; set; }
        public DbSet<LeaveRequest> LeaveRequest { get; set; }
        public DbSet<LeaveBalance> LeaveBalance { get; set; }
        public DbSet<CompOffCredit> CompOffCredit { get; set; }
        public DbSet<CompOffCreditUsage> CompOffCreditUsage { get; set; }

        // Attendance module. Owned by Server/Modules/Attendance.
        public DbSet<AssetManagement.Dto.Modules.Attendance.WorkLocation> WorkLocation { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.EmployeeWorkLocation> EmployeeWorkLocation { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.Shift> Shift { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.AttendanceProfile> AttendanceProfile { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.AttendanceDay> AttendanceDay { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.AttendanceEvent> AttendanceEvent { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.AttendanceRegularization> AttendanceRegularization { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.LateForgivenessRequest> LateForgivenessRequest { get; set; }

        // --- payroll ---
        public DbSet<AssetManagement.Dto.Modules.Payroll.SalaryStructure> SalaryStructure { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Payroll.PayrollRun> PayrollRun { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Payroll.PayrollLine> PayrollLine { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.AttendanceConsent> AttendanceConsent { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.AttendancePeriodLock> AttendancePeriodLock { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.EmployeeDailyMood> EmployeeDailyMood { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.AttendanceSecurityFlag> AttendanceSecurityFlag { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.AttendanceEditAudit> AttendanceEditAudit { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.ClientVisitRequest> ClientVisitRequest { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.GeofenceBlockedAttempt> GeofenceBlockedAttempt { get; set; }
        public DbSet<AssetManagement.Dto.Modules.Attendance.AttendanceSyncFailureLog> AttendanceSyncFailureLog { get; set; }

        // Performance module. Owned by Server/Modules/Performance.
        public DbSet<AssetManagement.Dto.Modules.Performance.PerformanceFeedback> PerformanceFeedback { get; set; }

        // Support Tickets module.
        public DbSet<AssetManagement.Dto.Modules.SupportTickets.SupportTicket> SupportTicket { get; set; }

        // Audit log. Written by Server/Modules/Audit/AuditTrail, read by admin.audit.
        public DbSet<AssetManagement.Dto.Modules.Audit.AuditEntry> AuditEntry { get; set; }

        // Company Policies module. Owned by Server/Modules/Policies.
        public DbSet<CompanyPolicy> CompanyPolicy { get; set; }

        // Exit & Clearance module. Owned by Server/Modules/Exit.
        public DbSet<ExitCase> ExitCase { get; set; }
        public DbSet<ExitClearanceItem> ExitClearanceItem { get; set; }
        public DbSet<ExitChecklistTemplateItem> ExitChecklistTemplateItem { get; set; }
        public DbSet<ExitCaseEvent> ExitCaseEvent { get; set; }

        public DbSet<UserProfilePicUpld> UserProfilePicUpld { get; set; }
        public DbSet<Company> Company { get; set; }
        public DbSet<ZoneArea> ZoneArea { get; set; }
        public DbSet<SubOffice> SubOffice { get; set; }
        public DbSet<Zoffice> Zoffice { get; set; }
        public DbSet<Employee> Employee { get; set; }
        public DbSet<EmployeeFilesMapping> EmployeeFilesMapping { get; set; }
        public DbSet<Asset> Asset { get; set; }
        public DbSet<AssetType> AssetType { get; set; }
        public DbSet<SubAsset> SubAsset { get; set; }
        public DbSet<Allocation> Allocation { get; set; }
        public DbSet<AllocationLog> AllocationLog { get; set; }
        public DbSet<EmployeeSkills> EmployeeSkills { get; set; }
        public DbSet<DesignationDTO> Designation { get; set; }
        public DbSet<EmployeeSkillMapping> EmployeeSkillMapping { get; set; }
        public DbSet<EmployeeOnboardingDto> EmployeeOnboarding { get; set; }
        public DbSet<Department> Department { get; set; }
        

        public DbSet<EmployeeInsurance> EmployeeInsurance { get; set; }
        public DbSet<EmployeeEducationDetail> EmployeeEducationDetail { get; set; }
        public DbSet<Notification> Notification { get; set; }
        public DbSet<CertificateGenerationRecord> CertificateGenerationRecords { get; set; }
        public DbSet<GeneratedLetter> GeneratedLetter { get; set; }
        public DbSet<GeneratedLetterVersion> GeneratedLetterVersion { get; set; }
        public DbSet<AppSetting> AppSettings { get; set; }
        public DbSet<ApiClient> ApiClients { get; set; }
        public DbSet<ExternalRefreshToken> ExternalRefreshTokens { get; set; }
        public DbSet<UserPushToken> UserPushToken { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Asset>().Ignore(o => o.EmployeeId);
            modelBuilder.Entity<Asset>().Ignore(o => o.EmployeeName);
            modelBuilder.Entity<Asset>().Ignore(o => o.EmployeeEmail);
            modelBuilder.Entity<EmployeeOnboardingDto>().Ignore(o => o.ManagerMobile);
            modelBuilder.Entity<Employee>().Ignore(o => o.YearsWorked);
            modelBuilder.Entity<GeneratedLetterVersion>().HasIndex(v => v.GeneratedLetterId);

            // Database-level guard against duplicate employee IDs within a company. IDs are also
            // generated server-side, but the unique index makes a duplicate impossible even under
            // a concurrent race.
            modelBuilder.Entity<Employee>()
                .HasIndex(e => new { e.CompanyCode, e.EmployeeId })
                .IsUnique();

            // The reporting line. Self-referencing, and deliberately not cascading: deleting a
            // manager must not delete their reports. Their ManagerId is set to null instead, which
            // says what is actually true — the reporting line is now unknown.
            modelBuilder.Entity<Employee>()
                .HasOne<Employee>()
                .WithMany()
                .HasForeignKey(e => e.ManagerId)
                .OnDelete(DeleteBehavior.SetNull);

            // "Who reports to me" is the Team-scope query and runs on every scoped read.
            modelBuilder.Entity<Employee>().HasIndex(e => e.ManagerId);

            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.AttendanceSecurityFlag>()
                .HasIndex(f => f.EmployeeId);

            // --- Announcements module ------------------------------------------------------
            // Audiences and reads only exist as part of an announcement, so they cascade with it.
            modelBuilder.Entity<Announcement>()
                .HasMany(a => a.Audiences)
                .WithOne()
                .HasForeignKey(x => x.AnnouncementId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Announcement>()
                .HasMany(a => a.Reads)
                .WithOne()
                .HasForeignKey(x => x.AnnouncementId)
                .OnDelete(DeleteBehavior.Cascade);

            // Attachments belong to their announcement the same way — the row goes when it goes.
            // The file on disk does not: nothing in the database can unlink it, so
            // AnnouncementService deletes the bytes itself before letting the cascade run.
            modelBuilder.Entity<Announcement>()
                .HasMany(a => a.Attachments)
                .WithOne()
                .HasForeignKey(x => x.AnnouncementId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Announcement>()
                .HasMany(a => a.PollOptions)
                .WithOne()
                .HasForeignKey(x => x.AnnouncementId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Announcement>()
                .HasMany(a => a.PollVotes)
                .WithOne()
                .HasForeignKey(x => x.AnnouncementId)
                .OnDelete(DeleteBehavior.Cascade);

            // Readers are listed by status and pin, and every reader's feed joins their reads.
            modelBuilder.Entity<Announcement>().HasIndex(a => a.Status);
            modelBuilder.Entity<AnnouncementAudience>().HasIndex(x => x.AnnouncementId);
            modelBuilder.Entity<AnnouncementAttachment>().HasIndex(x => x.AnnouncementId);
            modelBuilder.Entity<AnnouncementPollOption>().HasIndex(x => x.AnnouncementId);
            modelBuilder.Entity<AnnouncementPollVote>().HasIndex(x => x.AnnouncementId);
            modelBuilder.Entity<AnnouncementPollVote>().HasIndex(x => x.PollOptionId);

            // One receipt per person per announcement — marking read twice must not duplicate.
            modelBuilder.Entity<AnnouncementRead>()
                .HasIndex(x => new { x.AnnouncementId, x.UserEmail })
                .IsUnique();

            // One vote per employee per poll
            modelBuilder.Entity<AnnouncementPollVote>()
                .HasIndex(x => new { x.AnnouncementId, x.UserEmail })
                .IsUnique();

            // One colleague can wish one celebrant once per celebration per day. The unique index is
            // what actually enforces it; the service's pre-check only avoids the round-trip.
            modelBuilder.Entity<CelebrationWish>()
                .HasIndex(x => new { x.CelebrantEmployeeId, x.WisherEmail, x.Type, x.OccurredOn })
                .IsUnique();

            // --- Leave module --------------------------------------------------------------
            // Balances are decimals with a half in them; SQLite stores REAL, but be explicit so
            // the intent survives a provider change.
            modelBuilder.Entity<LeaveType>().Property(t => t.DefaultAnnualDays).HasColumnType("decimal(6,2)");
            modelBuilder.Entity<LeaveType>().Property(t => t.MaxCarryForwardDays).HasColumnType("decimal(6,2)");
            modelBuilder.Entity<LeaveRequest>().Property(r => r.TotalDays).HasColumnType("decimal(6,2)");
            modelBuilder.Entity<LeaveBalance>().Property(b => b.EntitledDays).HasColumnType("decimal(6,2)");
            modelBuilder.Entity<LeaveBalance>().Property(b => b.CarryForwardDays).HasColumnType("decimal(6,2)");

            // The feed and approvals query leave by employee and by status; the calendar queries
            // by date span.
            modelBuilder.Entity<LeaveRequest>().HasIndex(r => new { r.EmployeeId, r.Status });
            modelBuilder.Entity<LeaveRequest>().HasIndex(r => new { r.StartDate, r.EndDate });

            // One entitlement row per employee per type per year.
            modelBuilder.Entity<LeaveBalance>()
                .HasIndex(b => new { b.EmployeeId, b.LeaveTypeId, b.Year })
                .IsUnique();

            // A date is a holiday at most once per company.
            modelBuilder.Entity<Holiday>().HasIndex(h => new { h.Date, h.CompanyCode }).IsUnique();

            // A weekday is off at most once per company.
            modelBuilder.Entity<WeeklyOff>().HasIndex(w => new { w.Day, w.CompanyCode }).IsUnique();

            // Application-managed optimistic concurrency (see IConcurrencyStamped). The token is a
            // check token — included in the update's WHERE clause — and StampConcurrencyTokens
            // gives it a fresh value on every write.
            modelBuilder.Entity<LeaveRequest>().Property(r => r.ConcurrencyToken).IsConcurrencyToken();
            modelBuilder.Entity<Holiday>().Property(h => h.ConcurrencyToken).IsConcurrencyToken();

            // --- Attendance module ---------------------------------------------------------
            // One summary row per employee per day; the timeline events hang off the same key.
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.AttendanceDay>()
                .HasIndex(a => new { a.EmployeeId, a.Date }).IsUnique();
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.AttendanceEvent>()
                .HasIndex(a => new { a.EmployeeId, a.Date });
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.AttendanceProfile>()
                .HasIndex(a => a.EmployeeId).IsUnique();
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.AttendanceRegularization>()
                .HasIndex(a => new { a.EmployeeId, a.Status });
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.AttendanceConsent>()
                .HasIndex(a => a.EmployeeId).IsUnique();
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.AttendancePeriodLock>()
                .HasIndex(a => new { a.Year, a.Month }).IsUnique();

            // Attendance data — application-managed optimistic concurrency, as elsewhere.
            // (This block used to be labelled "Payroll data", which it has never been. Now that
            // payroll tables exist a few lines below, the wrong word would actively mislead.)
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.AttendanceDay>()
                .Property(a => a.ConcurrencyToken).IsConcurrencyToken();
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.AttendanceRegularization>()
                .Property(a => a.ConcurrencyToken).IsConcurrencyToken();

            // --- Payroll module ------------------------------------------------------------
            // Salary is a dated series per employee, so March can still be re-run at March's rate
            // after an April raise. Looked up as "the latest structure on or before this month".
            modelBuilder.Entity<AssetManagement.Dto.Modules.Payroll.SalaryStructure>()
                .HasIndex(s => new { s.EmployeeId, s.EffectiveFrom }).IsUnique();
            modelBuilder.Entity<AssetManagement.Dto.Modules.Payroll.SalaryStructure>()
                .Property(s => s.ConcurrencyToken).IsConcurrencyToken();

            // One run per month per company. Regenerating a draft replaces its lines rather than
            // stacking a second run beside it.
            modelBuilder.Entity<AssetManagement.Dto.Modules.Payroll.PayrollRun>()
                .HasIndex(r => new { r.Year, r.Month, r.CompanyCode }).IsUnique();
            modelBuilder.Entity<AssetManagement.Dto.Modules.Payroll.PayrollRun>()
                .Property(r => r.ConcurrencyToken).IsConcurrencyToken();

            modelBuilder.Entity<AssetManagement.Dto.Modules.Payroll.PayrollLine>()
                .HasIndex(l => new { l.PayrollRunId, l.EmployeeId }).IsUnique();

            // Money is stored to the paisa. The default mapping for decimal would silently round
            // to a scale the provider chooses, which is not a thing to leave to chance on a payslip.
            foreach (var money in new[]
                     {
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.MonthlyCtc),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.Basic),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.Hra),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.Conveyance),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.Gratuity),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.EmployeePf),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.EmployerPf),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.GrossMonthly),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.PayableDays),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.LopDays),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.EarnedBasic),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.EarnedHra),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.EarnedConveyance),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.EarnedGross),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.LopAmount),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.TotalDeductions),
                         nameof(AssetManagement.Dto.Modules.Payroll.PayrollLine.NetPay),
                     })
            {
                modelBuilder.Entity<AssetManagement.Dto.Modules.Payroll.PayrollLine>()
                    .Property(money).HasPrecision(18, 2);
            }

            foreach (var money in new[]
                     {
                         nameof(AssetManagement.Dto.Modules.Payroll.SalaryStructure.MonthlyCtc),
                         nameof(AssetManagement.Dto.Modules.Payroll.SalaryStructure.BasicOverride),
                         nameof(AssetManagement.Dto.Modules.Payroll.SalaryStructure.HraOverride),
                         nameof(AssetManagement.Dto.Modules.Payroll.SalaryStructure.ConveyanceOverride),
                         nameof(AssetManagement.Dto.Modules.Payroll.SalaryStructure.GratuityOverride),
                         nameof(AssetManagement.Dto.Modules.Payroll.SalaryStructure.EmployeePfOverride),
                         nameof(AssetManagement.Dto.Modules.Payroll.SalaryStructure.EmployerPfOverride),
                     })
            {
                modelBuilder.Entity<AssetManagement.Dto.Modules.Payroll.SalaryStructure>()
                    .Property(money).HasPrecision(18, 2);
            }

            // One mood per employee per day — the check-out survey overwrites the day's choice.
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.EmployeeDailyMood>()
                .HasIndex(m => new { m.EmployeeId, m.Date }).IsUnique();

            // --- Performance module --------------------------------------------------------
            // One rating per (employee, reviewer, month) — re-rating updates rather than stacks.
            modelBuilder.Entity<AssetManagement.Dto.Modules.Performance.PerformanceFeedback>()
                .HasIndex(f => new { f.EmployeeId, f.ReviewerEmail, f.Period }).IsUnique();

            // --- Client Visit Attendance ---
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.ClientVisitRequest>()
                .Property(c => c.ConcurrencyToken).IsConcurrencyToken();
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.ClientVisitRequest>()
                .HasIndex(c => new { c.EmployeeId, c.Date });
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.ClientVisitRequest>()
                .HasIndex(c => c.Status);

            // --- Geofence Blocked Attempts ---
            modelBuilder.Entity<AssetManagement.Dto.Modules.Attendance.GeofenceBlockedAttempt>()
                .HasIndex(g => new { g.EmployeeId, g.AttemptedAt });

            // Seed default app settings
            // The audit page lists newest first and filters by who, what and when.
            modelBuilder.Entity<AssetManagement.Dto.Modules.Audit.AuditEntry>(e =>
            {
                e.HasIndex(a => a.OccurredAt);
                e.HasIndex(a => new { a.Area, a.OccurredAt });
                e.HasIndex(a => new { a.ActorName, a.OccurredAt });
            });

            // --- Exit & Clearance module ---------------------------------------------------
            modelBuilder.Entity<ExitCase>()
                .Property(e => e.ConcurrencyToken).IsConcurrencyToken();
            modelBuilder.Entity<ExitCase>()
                .HasIndex(e => e.EmployeeId);
            modelBuilder.Entity<ExitCase>()
                .HasIndex(e => e.Status);

            modelBuilder.Entity<ExitClearanceItem>()
                .Property(c => c.ConcurrencyToken).IsConcurrencyToken();
            modelBuilder.Entity<ExitClearanceItem>()
                .Property(c => c.RecoveryAmount).HasPrecision(18, 2);
            modelBuilder.Entity<ExitClearanceItem>()
                .HasIndex(c => new { c.ExitCaseId, c.Team });
            modelBuilder.Entity<ExitClearanceItem>()
                .HasIndex(c => c.Status);

            modelBuilder.Entity<ExitChecklistTemplateItem>()
                .HasIndex(t => new { t.Team, t.IsActive });

            modelBuilder.Entity<ExitCaseEvent>()
                .HasIndex(e => new { e.ExitCaseId, e.Timestamp });

            // Company Policies module
            modelBuilder.Entity<CompanyPolicy>()
                .Property(p => p.ConcurrencyToken).IsConcurrencyToken();
            modelBuilder.Entity<CompanyPolicy>()
                .HasIndex(p => new { p.IsDeleted, p.IsActive, p.CompanyCode });

            modelBuilder.Entity<AppSetting>().HasData(
                new AppSetting
                {
                    Id = 1,
                    Key = "ProbationMonths",
                    Value = "3",
                    Description = "Auto-promote employees from Probation to Permanent after this many months from their join date"
                }
            );

            base.OnModelCreating(modelBuilder);
        }

        //protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        //{
        //    optionsBuilder.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
        //}

    }
}
