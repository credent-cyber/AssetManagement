using System;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto;
using AssetManagement.Dto.Models;
using AssetManagement.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Who may write an onboarding form. The endpoint is anonymous so a candidate can reach it, and
    /// it used to trust whatever arrived: anyone could start an onboarding (which mails the
    /// "candidate" from the company) or overwrite any form by its sequential id. Staff now start
    /// them and are recorded as who initiated it; a candidate can only update the form their link
    /// opens.
    /// </summary>
    public class OnboardingWriteTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;

        private static readonly OnboardingWriter Hr = new(true, "Priya Sharma");

        public OnboardingWriteTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }

        private EmployeeOnboardingRepository Repo => new(NullLogger<EmployeeOnboardingRepository>.Instance, _db);

        private static EmployeeOnboardingDto Form(string email = "candidate@x.com") => new()
        {
            Name = "Candidate",
            CompanyCode = "CIS",
            ExternalEmailId = email,
        };

        private EmployeeOnboardingDto Stored(int id)
        {
            _db.ChangeTracker.Clear();
            return _db.EmployeeOnboarding.AsNoTracking().Single(o => o.Id == id);
        }

        private async Task<EmployeeOnboardingDto> StartedByHr()
        {
            var result = await Repo.UpsertEmployeeOnboarding(Form(), Hr);
            Assert.True(result.IsSuccess, result.Message);
            return Stored(result.Result.Id);
        }

        [Fact]
        public async Task Staff_starting_an_onboarding_are_recorded_as_its_initiator()
        {
            var stored = await StartedByHr();

            Assert.Equal("Priya Sharma", stored.CreatedBy);
            Assert.False(string.IsNullOrEmpty(stored.SecurityStamp));
        }

        [Fact]
        public async Task Nobody_but_staff_can_start_one()
        {
            var result = await Repo.UpsertEmployeeOnboarding(Form(), OnboardingWriter.Candidate);

            Assert.False(result.IsSuccess);
            Assert.Empty(_db.EmployeeOnboarding.AsNoTracking());
        }

        [Fact]
        public async Task A_candidate_without_the_key_cannot_overwrite_a_form()
        {
            var stored = await StartedByHr();
            var forged = Stored(stored.Id);
            forged.Name = "Overwritten";
            forged.SecurityStamp = "guessed";

            var result = await Repo.UpsertEmployeeOnboarding(forged, OnboardingWriter.Candidate);

            Assert.False(result.IsSuccess);
            Assert.Equal("Candidate", Stored(stored.Id).Name);
        }

        [Fact]
        public async Task A_candidate_with_the_key_can_fill_it_in_but_not_rewrite_what_the_server_set()
        {
            var stored = await StartedByHr();
            var submitted = Stored(stored.Id);
            submitted.Name = "Candidate Filled In";
            submitted.CreatedBy = "Someone Else";
            submitted.ReturnUrl = "https://evil.example/";
            submitted.Date = new DateTime(2000, 1, 1);

            var result = await Repo.UpsertEmployeeOnboarding(submitted, OnboardingWriter.Candidate);

            Assert.True(result.IsSuccess, result.Message);
            var after = Stored(stored.Id);
            Assert.Equal("Candidate Filled In", after.Name);
            Assert.True(after.IsReplied);
            Assert.Equal("Priya Sharma", after.CreatedBy);
            Assert.Equal(stored.ReturnUrl, after.ReturnUrl);
            Assert.Equal(stored.SecurityStamp, after.SecurityStamp);
            Assert.Equal(stored.Date, after.Date);
        }

        /// <summary>
        /// The joining confirmation is anonymous too. It used to find the form by its sequential Id
        /// and send the whole record back — identity numbers, bank details and the link key — so
        /// anyone could read every candidate and then use the key to rewrite their form.
        /// </summary>
        [Fact]
        public async Task The_joining_confirmation_needs_the_link_key_not_the_id()
        {
            var stored = await StartedByHr();

            Assert.Null(await Repo.UpsertConfirmOnboardingAsync(new OnBoardingConfirmationDto { Id = stored.Id, JoinStatus = "Joining" }));
            Assert.Null(await Repo.UpsertConfirmOnboardingAsync(new OnBoardingConfirmationDto { Id = stored.Id, Key = "guessed", JoinStatus = "Joining" }));
            Assert.Null(Stored(stored.Id).Joinstatus);

            Assert.NotNull(await Repo.UpsertConfirmOnboardingAsync(new OnBoardingConfirmationDto { Key = stored.SecurityStamp, JoinStatus = "Joining" }));
            Assert.Equal("Joining", Stored(stored.Id).Joinstatus);
        }

        [Fact]
        public async Task Staff_can_edit_a_form_without_its_key()
        {
            var stored = await StartedByHr();
            var edited = Stored(stored.Id);
            edited.Name = "Corrected by HR";
            edited.SecurityStamp = "";

            var result = await Repo.UpsertEmployeeOnboarding(edited, Hr);

            Assert.True(result.IsSuccess, result.Message);
            Assert.Equal("Corrected by HR", Stored(stored.Id).Name);
            Assert.Equal(stored.SecurityStamp, Stored(stored.Id).SecurityStamp);
        }
    }
}
