using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Server;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The reporting line is the org chart the mobile app draws and the edge every Team-scoped
    /// query walks. Two fields describe it — the free-text "Reporting To" the SharePoint employee
    /// list feeds, and the ManagerId the application owns — and the whole point of this service is
    /// that they cannot disagree about who somebody reports to.
    ///
    /// What is worth protecting: that the text is read in every shape it actually occurs in, that
    /// a shape carrying no evidence resolves to nobody rather than to a guess, and that writing a
    /// line can never close a loop.
    /// </summary>
    public class ReportingLineServiceTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;
        private readonly ReportingLineService _service;
        private readonly Dictionary<string, int> _companies = new(StringComparer.OrdinalIgnoreCase);

        public ReportingLineServiceTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _db.Database.Migrate();

            // No Graph credentials, so the SharePoint half reports "skipped" instead of reaching
            // the network. These tests are about what the application stores.
            var config = new ConfigurationBuilder().Build();
            var sharePoint = new SharePointService(config, new GraphConfigService(_db, config));

            _service = new ReportingLineService(
                _db,
                new EmployeeHierarchy(_db),
                sharePoint,
                config,
                NullLogger<ReportingLineService>.Instance);
        }

        /// <summary>Employee has a required FK to Company, so companies have to exist first.</summary>
        private int CompanyId(string code)
        {
            if (_companies.TryGetValue(code, out var id)) return id;

            var company = new Company { CompanyCode = code, Name = code, EmployeeIdPrefix = code };
            foreach (var property in typeof(Company).GetProperties())
                if (property.PropertyType == typeof(string)
                    && property.CanWrite
                    && property.GetValue(company) is null)
                    property.SetValue(company, string.Empty);

            _db.Company.Add(company);
            _db.SaveChanges();
            return _companies[code] = company.Id;
        }

        private Employee Add(string company, string code, string name, string reportsTo = "", int? managerId = null)
        {
            var employee = new Employee
            {
                CompanyId = CompanyId(company),
                CompanyCode = company,
                EmployeeId = code,
                EmployeeName = name,
                EmailId = $"{code}@example.com".ToLowerInvariant(),
                ReportingTo = reportsTo,
                ManagerId = managerId,
                Designation = "Staff",
                fatherName = "n/a"
            };
            _db.Employee.Add(employee);
            _db.SaveChanges();
            return employee;
        }

        private Employee Reload(int id) => _db.Employee.AsNoTracking().First(e => e.Id == id);

        // ------------------------------------------------------------------ resolution

        [Fact]
        public async Task An_employee_code_in_the_reporting_field_resolves_to_that_manager()
        {
            var boss = Add("CIS", "CIS001", "Pradeep Sharma");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "CIS001");

            var (manager, source) = await _service.ResolveManagerAsync(report);

            Assert.Equal(boss.Id, manager?.Id);
            Assert.Equal(ReportingLineService.Source.Code, source);
        }

        [Fact]
        public async Task An_email_in_the_reporting_field_resolves_to_that_manager()
        {
            // The employee screen stores a code, but onboarding and the leave integration both
            // wrote an email here. Both shapes are in the data, so both have to read.
            var boss = Add("CIS", "CIS001", "Pradeep Sharma");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: boss.EmailId);

            var (manager, source) = await _service.ResolveManagerAsync(report);

            Assert.Equal(boss.Id, manager?.Id);
            Assert.Equal(ReportingLineService.Source.Email, source);
        }

        [Fact]
        public async Task A_name_matching_exactly_one_employee_resolves()
        {
            var boss = Add("CIS", "CIS001", "Pradeep Sharma");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "Pradeep Sharma");

            var (manager, source) = await _service.ResolveManagerAsync(report);

            Assert.Equal(boss.Id, manager?.Id);
            Assert.Equal(ReportingLineService.Source.Name, source);
        }

        [Fact]
        public async Task A_name_two_people_answer_to_resolves_to_nobody()
        {
            // Guessing between them would invent a reporting line, and an invented line decides
            // who may approve whose leave.
            Add("CIS", "CIS001", "Pradeep Sharma");
            Add("STN", "STN001", "Pradeep Sharma");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "Pradeep Sharma");

            var (manager, source) = await _service.ResolveManagerAsync(report);

            Assert.Null(manager);
            Assert.Equal(ReportingLineService.Source.Unresolved, source);
        }

        [Fact]
        public async Task The_stored_link_wins_over_the_free_text()
        {
            // Somebody chose this manager in the app. Re-deriving it from a stale import would
            // undo that choice.
            var chosen = Add("CIS", "CIS001", "Chosen Manager");
            var stale = Add("CIS", "CIS009", "Stale Manager");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: stale.EmployeeId, managerId: chosen.Id);

            var (manager, source) = await _service.ResolveManagerAsync(report);

            Assert.Equal(chosen.Id, manager?.Id);
            Assert.Equal(ReportingLineService.Source.Link, source);
        }

        [Fact]
        public async Task The_employees_own_company_wins_when_a_code_is_shared()
        {
            var here = Add("CIS", "M1", "Manager Here");
            Add("STN", "M1", "Manager There");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "M1");

            var (manager, _) = await _service.ResolveManagerAsync(report);

            Assert.Equal(here.Id, manager?.Id);
        }

        [Fact]
        public async Task A_batch_resolves_the_same_way_as_one_at_a_time()
        {
            var boss = Add("CIS", "CIS001", "Pradeep Sharma");
            var byCode = Add("CIS", "CIS002", "By Code", reportsTo: "CIS001");
            var byEmail = Add("CIS", "CIS003", "By Email", reportsTo: boss.EmailId);
            var byName = Add("CIS", "CIS004", "By Name", reportsTo: "Pradeep Sharma");
            var byNothing = Add("CIS", "CIS005", "By Nothing");

            var batch = await _service.ResolveManagersAsync(new[] { byCode, byEmail, byName, byNothing });

            Assert.Equal(boss.Id, batch[byCode.Id].Manager?.Id);
            Assert.Equal(ReportingLineService.Source.Code, batch[byCode.Id].Source);
            Assert.Equal(boss.Id, batch[byEmail.Id].Manager?.Id);
            Assert.Equal(ReportingLineService.Source.Email, batch[byEmail.Id].Source);
            Assert.Equal(boss.Id, batch[byName.Id].Manager?.Id);
            Assert.Null(batch[byNothing.Id].Manager);
            Assert.Equal(ReportingLineService.Source.None, batch[byNothing.Id].Source);
        }

        // ------------------------------------------------------------------ the tree

        [Fact]
        public async Task Direct_reports_include_lines_that_were_never_linked()
        {
            // The import fills in the text and nothing else. A manager opening the app before any
            // linking has happened must still see their team.
            var boss = Add("CIS", "CIS001", "Pradeep Sharma");
            var linked = Add("CIS", "CIS002", "Linked Report", managerId: boss.Id);
            var textOnly = Add("CIS", "CIS003", "Text Only Report", reportsTo: "CIS001");
            Add("CIS", "CIS004", "Not On This Team");

            var reports = await _service.DirectReportsAsync(boss);

            Assert.Equal(2, reports.Count);
            Assert.Contains(reports, r => r.Id == linked.Id);
            Assert.Contains(reports, r => r.Id == textOnly.Id);
        }

        [Fact]
        public async Task Reading_the_tree_links_a_line_resolved_from_an_identifier()
        {
            var boss = Add("CIS", "CIS001", "Pradeep Sharma");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "CIS001");

            await _service.BuildAsync(report, canEditOwnManager: true, canEditOthers: false);

            Assert.Equal(boss.Id, Reload(report.Id).ManagerId);
        }

        [Fact]
        public async Task Reading_the_tree_leaves_a_name_only_match_unlinked()
        {
            // A unique name is enough to show a manager on screen. It is not enough to record as
            // fact — nobody confirmed that these two strings are the same person.
            Add("CIS", "CIS001", "Pradeep Sharma");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "Pradeep Sharma");

            var tree = await _service.BuildAsync(report, canEditOwnManager: true, canEditOthers: false);

            Assert.NotNull(tree.Manager);
            Assert.Null(Reload(report.Id).ManagerId);
        }

        [Fact]
        public async Task The_tree_reports_a_reporting_line_that_matches_nobody()
        {
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "Somebody Who Left");

            var tree = await _service.BuildAsync(report, canEditOwnManager: true, canEditOthers: false);

            Assert.Null(tree.Manager);
            Assert.Equal(ReportingLineService.Source.Unresolved, tree.ManagerSource);
            Assert.Equal("Somebody Who Left", tree.UnresolvedReportingTo);
        }

        [Fact]
        public async Task The_tree_carries_two_levels_up_and_one_down()
        {
            var director = Add("CIS", "CIS001", "Director");
            var manager = Add("CIS", "CIS002", "Manager", managerId: director.Id);
            var me = Add("CIS", "CIS003", "Me", managerId: manager.Id);
            var peer = Add("CIS", "CIS004", "Peer", managerId: manager.Id);
            var report = Add("CIS", "CIS005", "My Report", managerId: me.Id);

            var tree = await _service.BuildAsync(me, canEditOwnManager: true, canEditOthers: false);

            Assert.Equal(director.Id, tree.SkipLevelManager?.EmployeeId);
            Assert.Equal(manager.Id, tree.Manager?.EmployeeId);
            Assert.Equal(me.Id, tree.Self.EmployeeId);
            Assert.Single(tree.Peers);
            Assert.Equal(peer.Id, tree.Peers[0].EmployeeId);
            Assert.Single(tree.DirectReports);
            Assert.Equal(report.Id, tree.DirectReports[0].EmployeeId);
        }

        [Fact]
        public async Task Team_size_counts_everyone_below_at_any_depth()
        {
            var me = Add("CIS", "CIS001", "Me");
            var lead = Add("CIS", "CIS002", "Lead", managerId: me.Id);
            Add("CIS", "CIS003", "Junior", managerId: lead.Id);

            var tree = await _service.BuildAsync(me, canEditOwnManager: true, canEditOthers: false);

            Assert.Equal(2, tree.TotalTeamSize);
        }

        // ------------------------------------------------------------------ writing

        [Fact]
        public async Task Setting_a_manager_writes_both_the_link_and_the_text()
        {
            // Both, because SharePoint's column reads the text and every Team-scoped query reads
            // the link. One without the other is how the two stores drift apart.
            var boss = Add("CIS", "CIS001", "Pradeep Sharma");
            var report = Add("CIS", "CIS002", "Someone");

            var result = await _service.SetManagerAsync(report, boss.Id, clear: false);

            Assert.True(result.IsSuccess);
            var saved = Reload(report.Id);
            Assert.Equal(boss.Id, saved.ManagerId);
            Assert.Equal("CIS001", saved.ReportingTo);
        }

        [Fact]
        public async Task Clearing_a_manager_empties_both_fields()
        {
            var boss = Add("CIS", "CIS001", "Pradeep Sharma");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "CIS001", managerId: boss.Id);

            var result = await _service.SetManagerAsync(report, null, clear: true);

            Assert.True(result.IsSuccess);
            var saved = Reload(report.Id);
            Assert.Null(saved.ManagerId);
            Assert.Equal(string.Empty, saved.ReportingTo);
        }

        [Fact]
        public async Task An_employee_cannot_report_to_themself()
        {
            var employee = Add("CIS", "CIS001", "Someone");

            var result = await _service.SetManagerAsync(employee, employee.Id, clear: false);

            Assert.False(result.IsSuccess);
            Assert.Null(Reload(employee.Id).ManagerId);
        }

        [Fact]
        public async Task A_change_that_would_close_a_loop_is_refused()
        {
            // Boss -> manager -> report. Pointing the boss at the report would make a ring, and a
            // ring makes "everyone below me" mean everyone.
            var boss = Add("CIS", "CIS001", "Boss");
            var manager = Add("CIS", "CIS002", "Manager", managerId: boss.Id);
            var report = Add("CIS", "CIS003", "Report", managerId: manager.Id);

            var result = await _service.SetManagerAsync(boss, report.Id, clear: false);

            Assert.False(result.IsSuccess);
            Assert.Null(Reload(boss.Id).ManagerId);
        }

        [Fact]
        public async Task A_resigned_employee_cannot_be_made_a_manager()
        {
            var leaver = Add("CIS", "CIS001", "Leaver");
            leaver.Status = EmployeeStatus.Resigned;
            _db.SaveChanges();
            var report = Add("CIS", "CIS002", "Someone");

            var result = await _service.SetManagerAsync(report, leaver.Id, clear: false);

            Assert.False(result.IsSuccess);
            Assert.Null(Reload(report.Id).ManagerId);
        }

        [Fact]
        public async Task The_manager_picker_leaves_out_the_person_and_their_own_reports()
        {
            var me = Add("CIS", "CIS001", "Me");
            var myReport = Add("CIS", "CIS002", "My Report", managerId: me.Id);
            var theirReport = Add("CIS", "CIS003", "Their Report", managerId: myReport.Id);
            var eligible = Add("CIS", "CIS004", "Somebody Else");

            var options = await _service.ManagerOptionsAsync(me, search: null);

            Assert.Contains(options, o => o.EmployeeId == eligible.Id);
            Assert.DoesNotContain(options, o => o.EmployeeId == me.Id);
            Assert.DoesNotContain(options, o => o.EmployeeId == myReport.Id);
            Assert.DoesNotContain(options, o => o.EmployeeId == theirReport.Id);
        }

        // ------------------------------------------------------------------ counting the team
        //
        // Every one of these fails if the walk follows Employee.ManagerId alone. Mid-changeover most
        // reporting lines are still free text, which is exactly when these numbers are read.

        [Fact]
        public async Task Team_size_counts_depth_reached_only_through_text_lines()
        {
            // boss <- lead (text) <- junior (text). A link-only walk stops at boss and reports 0.
            var boss = Add("CIS", "CIS001", "Boss");
            var lead = Add("CIS", "CIS002", "Lead", reportsTo: "CIS001");
            var junior = Add("CIS", "CIS003", "Junior", reportsTo: "CIS002");

            var subtree = await _service.EffectiveSubtreeAsync(boss.Id);

            Assert.Equal(new[] { lead.Id, junior.Id }.OrderBy(x => x), subtree.OrderBy(x => x));
        }

        [Fact]
        public async Task Team_size_counts_a_mix_of_linked_and_text_lines()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var linked = Add("CIS", "CIS002", "Linked", managerId: boss.Id);
            var byText = Add("CIS", "CIS003", "ByText", reportsTo: "CIS001");
            var deeper = Add("CIS", "CIS004", "Deeper", reportsTo: "CIS003");

            var subtree = await _service.EffectiveSubtreeAsync(boss.Id);

            Assert.Equal(3, subtree.Count);
            Assert.Contains(linked.Id, subtree);
            Assert.Contains(byText.Id, subtree);
            Assert.Contains(deeper.Id, subtree);
        }

        [Fact]
        public async Task The_team_excludes_the_person_it_is_counted_for()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            Add("CIS", "CIS002", "Report", reportsTo: "CIS001");

            Assert.DoesNotContain(boss.Id, await _service.EffectiveSubtreeAsync(boss.Id));
        }

        [Fact]
        public async Task An_ambiguous_text_line_is_counted_under_nobody()
        {
            // Two people answer to "Pradeep", so the text names no one — and a guess here would
            // silently put somebody in the wrong team's headcount.
            var firstPradeep = Add("CIS", "CIS001", "Pradeep");
            var secondPradeep = Add("CIS", "CIS002", "Pradeep");
            var reporter = Add("CIS", "CIS003", "Reporter", reportsTo: "Pradeep");

            Assert.DoesNotContain(reporter.Id, await _service.EffectiveSubtreeAsync(firstPradeep.Id));
            Assert.DoesNotContain(reporter.Id, await _service.EffectiveSubtreeAsync(secondPradeep.Id));
        }

        [Fact]
        public async Task A_loop_in_the_data_does_not_hang_the_count()
        {
            var a = Add("CIS", "CIS001", "A", reportsTo: "CIS002");
            var b = Add("CIS", "CIS002", "B", reportsTo: "CIS001");

            var subtree = await _service.EffectiveSubtreeAsync(a.Id);

            Assert.Contains(b.Id, subtree);
            Assert.DoesNotContain(a.Id, subtree);
        }

        [Fact]
        public async Task Resigned_employees_are_not_counted_in_the_team()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var active = Add("CIS", "CIS002", "Active", reportsTo: "CIS001");
            var gone = Add("CIS", "CIS003", "Gone", reportsTo: "CIS001");
            gone.Status = EmployeeStatus.Resigned;
            _db.SaveChanges();

            var subtree = await _service.EffectiveSubtreeAsync(boss.Id);

            Assert.Contains(active.Id, subtree);
            Assert.DoesNotContain(gone.Id, subtree);
        }

        [Fact]
        public async Task The_cycle_guard_sees_a_chain_made_of_text_lines()
        {
            // junior -> lead -> boss, all by text. Making boss report to junior closes the loop,
            // and a link-only guard cannot see the chain that proves it.
            var boss = Add("CIS", "CIS001", "Boss");
            var lead = Add("CIS", "CIS002", "Lead", reportsTo: "CIS001");
            var junior = Add("CIS", "CIS003", "Junior", reportsTo: "CIS002");

            Assert.True(await _service.WouldCreateCycleAsync(boss.Id, junior.Id));
        }

        [Fact]
        public async Task The_manager_picker_does_not_offer_somebody_below_by_text_only()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var lead = Add("CIS", "CIS002", "Lead", reportsTo: "CIS001");
            var junior = Add("CIS", "CIS003", "Junior", reportsTo: "CIS002");
            var outsider = Add("CIS", "CIS004", "Outsider");

            var options = await _service.ManagerOptionsAsync(boss, search: null);
            var offered = options.Select(o => o.EmployeeId).ToList();

            Assert.Contains(outsider.Id, offered);
            Assert.DoesNotContain(lead.Id, offered);
            Assert.DoesNotContain(junior.Id, offered);
            Assert.DoesNotContain(boss.Id, offered);
        }

        // ------------------------------------------------------------------ linking from the text

        [Fact]
        public async Task Saving_a_new_reporting_code_relinks_away_from_the_old_manager()
        {
            // The employee screen edits the text. If the link kept pointing at the previous
            // manager, the person would stay in the wrong team for every scoped query.
            var oldBoss = Add("CIS", "CIS001", "Old Boss");
            var newBoss = Add("CIS", "CIS009", "New Boss");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "CIS001", managerId: oldBoss.Id);

            report.ReportingTo = "CIS009";
            _db.SaveChanges();

            await _service.LinkFromReportingToAsync(report);

            Assert.Equal(newBoss.Id, Reload(report.Id).ManagerId);
        }

        [Fact]
        public async Task Linking_from_the_text_never_rewrites_the_text()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "CIS001");

            await _service.LinkFromReportingToAsync(report);

            Assert.Equal("CIS001", Reload(report.Id).ReportingTo);
        }

        [Fact]
        public async Task Clearing_the_reporting_text_clears_the_link()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "CIS001", managerId: boss.Id);

            report.ReportingTo = string.Empty;
            _db.SaveChanges();

            await _service.LinkFromReportingToAsync(report);

            Assert.Null(Reload(report.Id).ManagerId);
        }

        [Fact]
        public async Task A_name_in_the_text_does_not_overwrite_a_chosen_link()
        {
            // "Pradeep" is not evidence about which Pradeep, and somebody already chose one.
            var chosen = Add("CIS", "CIS001", "Pradeep Sharma");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "Pradeep Sharma", managerId: chosen.Id);

            await _service.LinkFromReportingToAsync(report);

            Assert.Equal(chosen.Id, Reload(report.Id).ManagerId);
        }

        [Fact]
        public async Task Text_naming_a_loop_leaves_the_link_alone()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var report = Add("CIS", "CIS002", "Report", managerId: boss.Id);

            // Somebody typed the report's code into their own manager's Reporting To.
            boss.ReportingTo = "CIS002";
            _db.SaveChanges();

            await _service.LinkFromReportingToAsync(boss);

            Assert.Null(Reload(boss.Id).ManagerId);
        }

        [Fact]
        public async Task Setting_a_manager_populates_audit_fields()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var report = Add("CIS", "CIS002", "Someone");

            var before = DateTime.UtcNow.AddSeconds(-1);
            var result = await _service.SetManagerAsync(report, boss.Id, clear: false, changedBy: "admin@example.com");

            Assert.True(result.IsSuccess);
            var reloaded = Reload(report.Id);
            Assert.Equal(boss.Id, reloaded.ManagerId);
            Assert.NotNull(reloaded.LastManagerChangeAt);
            Assert.True(reloaded.LastManagerChangeAt >= before);
            Assert.Equal("admin@example.com", reloaded.LastManagerChangedBy);
        }

        [Fact]
        public async Task Linking_from_reporting_to_populates_audit_fields()
        {
            var boss = Add("CIS", "CIS001", "Boss");
            var report = Add("CIS", "CIS002", "Someone", reportsTo: "CIS001");

            var before = DateTime.UtcNow.AddSeconds(-1);
            await _service.LinkFromReportingToAsync(report, changedBy: "ImportTest");

            var reloaded = Reload(report.Id);
            Assert.Equal(boss.Id, reloaded.ManagerId);
            Assert.NotNull(reloaded.LastManagerChangeAt);
            Assert.True(reloaded.LastManagerChangeAt >= before);
            Assert.Equal("ImportTest", reloaded.LastManagerChangedBy);
        }

        // ------------------------------------- one-shot legacy corrections

        /// <summary>
        /// The correction list names real employee codes, so the fixture has to use the same ones.
        /// CISLL0001 -> CISLL0002 is the entry that overwrites an existing manager rather than
        /// filling a blank, which makes it the one worth testing.
        /// </summary>
        private (Employee Report, Employee Ceo, Employee Other) SeedCorrectionSubjects()
        {
            var ceo = Add("CISLL", "CISLL0002", "Sunil Kumar");
            var other = Add("CISLL", "CISLL0009", "Somebody Else");
            var report = Add("CISLL", "CISLL0001", "Pavaneesh Kumar",
                reportsTo: "CISLL0009", managerId: other.Id);
            return (report, ceo, other);
        }

        [Fact]
        public async Task Legacy_manager_corrections_apply_on_the_first_run()
        {
            var (report, ceo, _) = SeedCorrectionSubjects();

            await ReportingLineBackfill.ApplyKnownLegacyManagerCorrectionsAsync(_db, NullLogger.Instance);

            var reloaded = Reload(report.Id);
            Assert.Equal(ceo.Id, reloaded.ManagerId);
            Assert.Equal("LegacyNameCorrection", reloaded.LastManagerChangedBy);
        }

        [Fact]
        public async Task A_manager_changed_after_the_corrections_ran_is_not_reverted_by_a_later_start()
        {
            var (report, ceo, other) = SeedCorrectionSubjects();

            // First start: the correction applies.
            await ReportingLineBackfill.ApplyKnownLegacyManagerCorrectionsAsync(_db, NullLogger.Instance);
            Assert.Equal(ceo.Id, Reload(report.Id).ManagerId);

            // An admin then reassigns this person in the UI.
            var edited = _db.Employee.First(e => e.Id == report.Id);
            edited.ManagerId = other.Id;
            edited.LastManagerChangedBy = "admin@example.com";
            await _db.SaveChangesAsync();

            // Every subsequent start must leave that alone. This is the whole point of the marker:
            // the backfill used to reapply on every boot and silently undo the edit, and because
            // Team scoping walks ManagerId, that changed who could see whose data.
            await ReportingLineBackfill.ApplyKnownLegacyManagerCorrectionsAsync(_db, NullLogger.Instance);
            await ReportingLineBackfill.ApplyKnownLegacyManagerCorrectionsAsync(_db, NullLogger.Instance);

            var reloaded = Reload(report.Id);
            Assert.Equal(other.Id, reloaded.ManagerId);
            Assert.Equal("admin@example.com", reloaded.LastManagerChangedBy);
        }

        [Fact]
        public async Task An_unresolvable_entry_still_records_the_set_as_applied()
        {
            // CISLL0002 exists but CISLL0004 and CISLL0033 do not, so several entries cannot
            // resolve. The set is still recorded: withholding the marker would re-apply the entries
            // that DID resolve on every start, which is the reversion the marker exists to prevent.
            // A bad code is a mistake in the list, and wants a person, not a silent retry.
            var ceo = Add("CISLL", "CISLL0002", "Sunil Kumar");
            var report = Add("CISLL", "CISLL0001", "Pavaneesh Kumar");

            await ReportingLineBackfill.ApplyKnownLegacyManagerCorrectionsAsync(_db, NullLogger.Instance);

            Assert.Equal(ceo.Id, Reload(report.Id).ManagerId);
            var marker = _db.AppSettings.AsNoTracking()
                .FirstOrDefault(x => x.Key == "Backfill:LegacyManagerCorrections");
            Assert.NotNull(marker);
        }

        [Fact]
        public async Task A_fully_resolved_run_records_the_marker_so_it_does_not_run_again()
        {
            SeedCorrectionSubjects();
            // Every other code the list names, so nothing is left unresolved.
            Add("CISLL", "CISLL0004", "Chhitij Kumar");
            Add("CISLL", "CISLL0033", "Pradeep Kumar Sharma");
            Add("CISLL", "CISLL059", "Humendra Kumar Sahu");
            Add("IPAI", "IPAI0009", "Humendra Kumar Sahu");
            Add("CISLL", "CISLL0032", "Shreya Singh");
            Add("IPAI", "IPAI0008", "Avinash Singh");
            Add("CISLL", "CISLL0036", "Gaurav Dhingra");
            Add("CISLL", "CISLL0017", "Shrikant Golatkar");

            await ReportingLineBackfill.ApplyKnownLegacyManagerCorrectionsAsync(_db, NullLogger.Instance);

            var marker = _db.AppSettings.AsNoTracking()
                .FirstOrDefault(x => x.Key == "Backfill:LegacyManagerCorrections");
            Assert.NotNull(marker);
            Assert.False(string.IsNullOrWhiteSpace(marker!.Value));
        }

        [Fact]
        public async Task A_correction_that_would_close_a_reporting_loop_is_refused()
        {
            // Reproduces what actually happened in production. CISLL0002 (the CEO) already reported
            // up a chain that ends at CISLL0001, so pointing CISLL0001 at CISLL0002 closes the loop
            // CISLL0001 -> CISLL0002 -> director -> developer -> CISLL0001. The correction wrote
            // ManagerId directly and had no cycle check, so it created exactly this, and every query
            // that walks the line upward then ran until it hit a depth cap.
            var pavaneesh = Add("CISLL", "CISLL0001", "Pavaneesh Kumar");
            var developer = Add("CISLL", "CISLL0090", "A Developer", managerId: pavaneesh.Id);
            var director = Add("CISLL", "CISLL0091", "A Director", managerId: developer.Id);
            var ceo = Add("CISLL", "CISLL0002", "Sunil Kumar", managerId: director.Id);

            await ReportingLineBackfill.ApplyKnownLegacyManagerCorrectionsAsync(_db, NullLogger.Instance);

            // The correction is skipped; the employee keeps the line they had.
            Assert.Null(Reload(pavaneesh.Id).ManagerId);

            // And nobody can be reached from themselves by walking up.
            foreach (var start in new[] { pavaneesh.Id, developer.Id, director.Id, ceo.Id })
            {
                var seen = new HashSet<int>();
                int? cursor = Reload(start).ManagerId;
                while (cursor is int id)
                {
                    Assert.NotEqual(start, id);
                    if (!seen.Add(id)) break;
                    cursor = Reload(id).ManagerId;
                }
            }
        }

        [Fact]
        public async Task A_correction_that_does_not_close_a_loop_still_applies()
        {
            // The guard has to refuse loops without refusing ordinary corrections.
            var ceo = Add("CISLL", "CISLL0002", "Sunil Kumar");
            var pavaneesh = Add("CISLL", "CISLL0001", "Pavaneesh Kumar");

            await ReportingLineBackfill.ApplyKnownLegacyManagerCorrectionsAsync(_db, NullLogger.Instance);

            Assert.Equal(ceo.Id, Reload(pavaneesh.Id).ManagerId);
        }

        public void Dispose()
        {
            _db.Dispose();
            _connection.Dispose();
        }
    }
}
