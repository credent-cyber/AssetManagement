using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto;
using AssetManagement.Dto.Enum;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Exit;
using AssetManagement.Dto.RBAC;
using AssetManagement.Repositories;
using AssetManagement.Server.Hubs;
using AssetManagement.Server.Modules.Exit;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    public class ExitWorkflowTests : IDisposable
    {
        private readonly SqliteConnection _appConnection;
        private readonly SqliteConnection _authConnection;
        private readonly AppDbContext _appDb;
        private readonly AuthDbContext _authDb;
        private readonly TestAllocationRepository _allocRepo;
        private readonly ExitService _service;

        private readonly Company _company;
        private readonly Employee _manager;
        private readonly Employee _leaver;
        private readonly Employee _directReport;

        public ExitWorkflowTests()
        {
            _appConnection = new SqliteConnection("Data Source=:memory:");
            _appConnection.Open();
            _appDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_appConnection)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            _appDb.Database.Migrate();

            _authConnection = new SqliteConnection("Data Source=:memory:");
            _authConnection.Open();
            _authDb = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_authConnection)
                .Options);
            _authDb.Database.Migrate();

            _company = new Company
            {
                CompanyCode = "CIS",
                Name = "Credent InfoTech",
                EmployeeIdPrefix = "CIS",
                Address = "Bangalore",
                State = "KA",
                GSTNNumber = "29ABCDE1234F1Z5"
            };
            _appDb.Company.Add(_company);
            _appDb.SaveChanges();

            _manager = new Employee
            {
                Id = 1,
                EmployeeId = "CIS001",
                EmployeeName = "Alice Manager",
                EmailId = "alice@company.com",
                CompanyId = _company.Id,
                CompanyCode = _company.CompanyCode,
                Department = "Engineering",
                Designation = "Engineering Manager",
                Status = EmployeeStatus.Permanent,
                PermanentAddress = "123 Main St",
                PCountry = "India",
                PState = "KA",
                PPin = "560001",
                MobileNumber = "9988776655"
            };

            _leaver = new Employee
            {
                Id = 2,
                EmployeeId = "CIS002",
                EmployeeName = "Bob Leaver",
                EmailId = "bob@company.com",
                ReportingTo = "CIS001",
                ManagerId = 1,
                CompanyId = _company.Id,
                CompanyCode = _company.CompanyCode,
                Department = "Engineering",
                Designation = "Software Engineer",
                Status = EmployeeStatus.Permanent,
                PermanentAddress = "456 Oak St",
                PCountry = "India",
                PState = "KA",
                PPin = "560002",
                MobileNumber = "9988776644"
            };

            _directReport = new Employee
            {
                Id = 3,
                EmployeeId = "CIS003",
                EmployeeName = "Charlie Subordinate",
                EmailId = "charlie@company.com",
                ReportingTo = "CIS002",
                ManagerId = 2,
                CompanyId = _company.Id,
                CompanyCode = _company.CompanyCode,
                Department = "Engineering",
                Designation = "Junior Engineer",
                Status = EmployeeStatus.Permanent,
                PermanentAddress = "789 Pine St",
                PCountry = "India",
                PState = "KA",
                PPin = "560003",
                MobileNumber = "9988776633"
            };

            _appDb.Employee.AddRange(_manager, _leaver, _directReport);
            _appDb.SaveChanges();

            _allocRepo = new TestAllocationRepository();
            _service = CreateService();
        }

        private ExitService CreateService()
        {
            var reportingLines = TestReportingLines.For(_appDb);
            var currentEmployee = new CurrentEmployeeAccessor(_appDb);
            var resolver = new PermissionResolver(_authDb);
            var scopedQuery = new ScopedQuery(_appDb, resolver, currentEmployee, reportingLines);
            var hub = new NoOpHubContext<NotificationHub>();

            return new ExitService(
                _appDb,
                _allocRepo,
                reportingLines,
                scopedQuery,
                resolver,
                currentEmployee,
                hub,
                NullLogger<ExitService>.Instance);
        }

        public void Dispose()
        {
            _appDb.Dispose();
            _authDb.Dispose();
            _appConnection.Dispose();
            _authConnection.Dispose();
        }

        private static ClaimsPrincipal Principal(string email, params string[] roles)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.Name, email),
                new(ClaimTypes.Email, email),
                new(ClaimTypes.NameIdentifier, email)
            };
            foreach (var r in roles) claims.Add(new(ClaimTypes.Role, r));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
        }

        [Fact]
        public async Task InitiateExit_CreatesCaseInSubmittedStatus_AndLogsEvent()
        {
            var hrUser = Principal("hr@company.com", "Admin");
            var request = new InitiateExitRequest
            {
                EmployeeId = _leaver.Id,
                Type = ExitType.Resignation,
                ReasonCategory = "Career Growth",
                Reason = "Accepted another offer",
                NoticeDays = 30,
                RequestedLwd = DateTime.Today.AddDays(30)
            };

            var exitCase = await _service.InitiateExitAsync(hrUser, request);

            Assert.NotNull(exitCase);
            Assert.Equal(ExitStatus.Submitted, exitCase.Status);
            Assert.Equal(_leaver.Id, exitCase.EmployeeId);
            Assert.Equal(30, exitCase.NoticeDays);
            Assert.Equal(DateTime.Today.AddDays(30), exitCase.RequestedLwd?.Date);

            // Verify event logged
            var events = await _appDb.ExitCaseEvent.Where(e => e.ExitCaseId == exitCase.Id).ToListAsync();
            Assert.Single(events);
            Assert.Equal("Initiated", events[0].EventType);
        }

        [Fact]
        public async Task InitiateExit_ThrowsIfActiveExitAlreadyExists()
        {
            var hrUser = Principal("hr@company.com", "Admin");
            var request = new InitiateExitRequest
            {
                EmployeeId = _leaver.Id,
                Type = ExitType.Resignation,
                NoticeDays = 30
            };

            await _service.InitiateExitAsync(hrUser, request);

            // Attempting to initiate again for same employee
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.InitiateExitAsync(hrUser, request));
        }

        [Fact]
        public async Task AcceptExit_TransitionsToInClearance_AndSpawnsChecklistAndAssetItems()
        {
            // Allocate a laptop to Bob
            var asset = new Asset
            {
                CompanyId = _company.Id,
                CompanyCode = _company.CompanyCode,
                AssetTypeId = 1,
                AssetType = "Laptop",
                Brand = "Dell",
                Model = "Latitude 7420",
                Description = "Workstation",
                SerialNumber = "DELL-12345",
                AcquireDate = DateTime.Today.AddYears(-1)
            };
            _appDb.Asset.Add(asset);
            _appDb.SaveChanges();

            var alloc = new Allocation
            {
                CompanyId = _company.Id,
                CompanyCode = _company.CompanyCode,
                AssetId = asset.Id,
                AssetType = asset.AssetType,
                EmployeeId = _leaver.Id,
                IssueDate = DateTime.Today.AddMonths(-6),
                AllocationType = AllocationType.Permanent
            };
            _appDb.Allocation.Add(alloc);
            _appDb.SaveChanges();

            var hrUser = Principal("hr@company.com", "Admin");
            var initiated = await _service.InitiateExitAsync(hrUser, new InitiateExitRequest
            {
                EmployeeId = _leaver.Id,
                Type = ExitType.Resignation,
                NoticeDays = 30
            });

            var acceptRequest = new AcceptExitRequest
            {
                ApprovedLwd = DateTime.Today.AddDays(30),
                ConcurrencyToken = initiated.ConcurrencyToken
            };

            var accepted = await _service.AcceptExitAsync(hrUser, initiated.Id, acceptRequest);

            Assert.Equal(ExitStatus.InClearance, accepted.Status);
            Assert.Equal(_manager.Id, accepted.ManagerEmployeeId);

            // Clearance items generated: seeded templates + the allocated laptop
            var items = await _appDb.ExitClearanceItem.Where(i => i.ExitCaseId == initiated.Id).ToListAsync();
            Assert.True(items.Count >= 4, "Should have seeded templates");
            var assetItem = items.FirstOrDefault(i => i.AllocationId == alloc.Id);
            Assert.NotNull(assetItem);
            Assert.Equal(ClearanceTeam.IT, assetItem!.Team);
            Assert.Equal(ClearanceItemSource.Asset, assetItem.Source);

            // Direct reports item is pending because Bob has Charlie reporting to him
            var directReportsItem = items.FirstOrDefault(i => i.Team == ClearanceTeam.Manager && i.Title.Contains("Reassign direct reports"));
            Assert.NotNull(directReportsItem);
            Assert.Equal(ClearanceItemStatus.Pending, directReportsItem!.Status);
        }

        [Fact]
        public async Task ClearItem_SelfClearanceProhibited()
        {
            var hrUser = Principal("hr@company.com", "Admin");
            var initiated = await _service.InitiateExitAsync(hrUser, new InitiateExitRequest
            {
                EmployeeId = _leaver.Id,
                Type = ExitType.Resignation,
                NoticeDays = 30
            });

            await _service.AcceptExitAsync(hrUser, initiated.Id, new AcceptExitRequest
            {
                ApprovedLwd = DateTime.Today.AddDays(30),
                ConcurrencyToken = initiated.ConcurrencyToken
            });

            var item = await _appDb.ExitClearanceItem.FirstAsync(i => i.ExitCaseId == initiated.Id);

            // Logged in as Bob himself (the leaver)
            var bobUser = Principal(_leaver.EmailId);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                _service.ClearItemAsync(bobUser, item.Id, new ClearItemRequest
                {
                    Status = ClearanceItemStatus.Cleared,
                    Remark = "Trying to clear my own item",
                    ConcurrencyToken = item.ConcurrencyToken
                }));
        }

        [Fact]
        public async Task ClearItem_AssetItem_InvokesUnallocation_AndCreatesFinanceRecoveryIfDamaged()
        {
            var asset = new Asset
            {
                CompanyId = _company.Id,
                CompanyCode = _company.CompanyCode,
                AssetTypeId = 1,
                AssetType = "Laptop",
                Brand = "Apple",
                Model = "MacBook Pro",
                Description = "Dev Laptop",
                SerialNumber = "MBP-9999",
                AcquireDate = DateTime.Today.AddYears(-1)
            };
            _appDb.Asset.Add(asset);
            _appDb.SaveChanges();

            var alloc = new Allocation
            {
                CompanyId = _company.Id,
                CompanyCode = _company.CompanyCode,
                AssetId = asset.Id,
                AssetType = asset.AssetType,
                EmployeeId = _leaver.Id,
                IssueDate = DateTime.Today.AddMonths(-6),
                AllocationType = AllocationType.Permanent
            };
            _appDb.Allocation.Add(alloc);
            _appDb.SaveChanges();

            var hrUser = Principal("hr@company.com", "Admin");
            var initiated = await _service.InitiateExitAsync(hrUser, new InitiateExitRequest
            {
                EmployeeId = _leaver.Id,
                Type = ExitType.Resignation,
                NoticeDays = 30
            });

            await _service.AcceptExitAsync(hrUser, initiated.Id, new AcceptExitRequest
            {
                ApprovedLwd = DateTime.Today.AddDays(30),
                ConcurrencyToken = initiated.ConcurrencyToken
            });

            var assetItem = await _appDb.ExitClearanceItem.FirstAsync(i => i.ExitCaseId == initiated.Id && i.AllocationId == alloc.Id);

            // IT officer marks item cleared but Damaged with recovery amount of 5000
            var itUser = Principal("it-lead@company.com", "Admin");
            var result = await _service.ClearItemAsync(itUser, assetItem.Id, new ClearItemRequest
            {
                Status = ClearanceItemStatus.Cleared,
                Condition = AssetCondition.Damaged,
                RecoveryAmount = 5000,
                Remark = "Screen cracked, recovery required",
                ConcurrencyToken = assetItem.ConcurrencyToken
            });

            // Allocation repo UnAllocation was called
            Assert.Contains(alloc.Id, _allocRepo.UnAllocatedIds);

            // Finance team auto-recovery item should have been generated
            var recoveryItem = await _appDb.ExitClearanceItem.FirstOrDefaultAsync(i =>
                i.ExitCaseId == initiated.Id &&
                i.Team == ClearanceTeam.Finance &&
                i.RecoveryAmount == 5000);

            Assert.NotNull(recoveryItem);
            Assert.Equal(5000, recoveryItem!.RecoveryAmount);
            Assert.Contains("Screen cracked", recoveryItem.Description);
        }

        [Fact]
        public async Task ClearItem_OptimisticConcurrency_ThrowsWhenTokenMismatches()
        {
            var hrUser = Principal("hr@company.com", "Admin");
            var initiated = await _service.InitiateExitAsync(hrUser, new InitiateExitRequest
            {
                EmployeeId = _leaver.Id,
                Type = ExitType.Resignation,
                NoticeDays = 30
            });

            await _service.AcceptExitAsync(hrUser, initiated.Id, new AcceptExitRequest
            {
                ApprovedLwd = DateTime.Today.AddDays(30),
                ConcurrencyToken = initiated.ConcurrencyToken
            });

            var item = await _appDb.ExitClearanceItem.FirstAsync(i => i.ExitCaseId == initiated.Id);

            var managerUser = Principal(_manager.EmailId, "Admin");

            // Pass stale token
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
                _service.ClearItemAsync(managerUser, item.Id, new ClearItemRequest
                {
                    Status = ClearanceItemStatus.Cleared,
                    Remark = "Sign off",
                    ConcurrencyToken = Guid.NewGuid() // Stale/wrong token
                }));
        }

        [Fact]
        public async Task UpdateLwd_UpdatesOpenItemDueDates_AndLogsTimelineEvent()
        {
            var hrUser = Principal("hr@company.com", "Admin");
            var initiated = await _service.InitiateExitAsync(hrUser, new InitiateExitRequest
            {
                EmployeeId = _leaver.Id,
                Type = ExitType.Resignation,
                NoticeDays = 30
            });

            await _service.AcceptExitAsync(hrUser, initiated.Id, new AcceptExitRequest
            {
                ApprovedLwd = DateTime.Today.AddDays(30),
                ConcurrencyToken = initiated.ConcurrencyToken
            });

            var newLwd = DateTime.Today.AddDays(45);
            var updated = await _service.UpdateLwdAsync(hrUser, initiated.Id, new UpdateLwdRequest
            {
                ApprovedLwd = newLwd,
                Reason = "Handover extension requested by manager",
                ConcurrencyToken = (await _service.GetExitCaseDetailAsync(hrUser, initiated.Id))!.ConcurrencyToken
            });

            Assert.Equal(newLwd.Date, updated.ApprovedLwd?.Date);

            // Open items should have updated due date
            var openItems = await _appDb.ExitClearanceItem
                .Where(i => i.ExitCaseId == initiated.Id && i.Status == ClearanceItemStatus.Pending)
                .ToListAsync();
            Assert.All(openItems, i => Assert.Equal(newLwd.Date, i.DueDate?.Date));

            // Audit timeline contains LwdUpdated event
            var events = await _appDb.ExitCaseEvent
                .Where(e => e.ExitCaseId == initiated.Id && e.EventType == "LwdUpdated")
                .ToListAsync();
            Assert.Single(events);
            Assert.Contains("Handover extension", events[0].Note);
        }

        [Fact]
        public async Task FullWorkflow_AllItemsCleared_TransitionsCaseToCleared_AndRelieve()
        {
            var hrUser = Principal("hr@company.com", "Admin");
            var initiated = await _service.InitiateExitAsync(hrUser, new InitiateExitRequest
            {
                EmployeeId = _leaver.Id,
                Type = ExitType.Resignation,
                NoticeDays = 15
            });

            await _service.AcceptExitAsync(hrUser, initiated.Id, new AcceptExitRequest
            {
                ApprovedLwd = DateTime.Today.AddDays(15),
                ConcurrencyToken = initiated.ConcurrencyToken
            });

            var items = await _appDb.ExitClearanceItem.Where(i => i.ExitCaseId == initiated.Id).ToListAsync();
            foreach (var item in items)
            {
                await _service.ClearItemAsync(hrUser, item.Id, new ClearItemRequest
                {
                    Status = ClearanceItemStatus.Cleared,
                    Remark = "Approved",
                    ConcurrencyToken = item.ConcurrencyToken
                });
            }

            var caseAfterClear = await _service.GetExitCaseDetailAsync(hrUser, initiated.Id);
            Assert.Equal(ExitStatus.Cleared, caseAfterClear!.Status);

            // Now complete and relieve the employee
            var relieved = await _service.CompleteExitAsync(hrUser, initiated.Id, "All obligations fulfilled. Relieved.", caseAfterClear.ConcurrencyToken);
            Assert.Equal(ExitStatus.Relieved, relieved.Status);
            Assert.NotNull(relieved.CompletedAt);
        }

        // --- Phase 2: Employee Self-Service & Manager Approvals Tests ---

        [Fact]
        public async Task SubmitResignation_Success_CreatesCaseInSubmittedStatus()
        {
            var leaverUser = Principal("bob@company.com");
            var lwd = DateTime.Today.AddDays(30);

            var result = await _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
            {
                ReasonCategory = "Career Growth",
                Reason = "Accepted an offer with another organization.",
                RequestedLwd = lwd,
                PersonalEmail = "bob.personal@gmail.com",
                PersonalPhone = "9876543210"
            });

            Assert.NotNull(result);
            Assert.Equal(_leaver.Id, result.EmployeeId);
            Assert.Equal(ExitStatus.Submitted, result.Status);
            Assert.Equal("Career Growth", result.ReasonCategory);
            Assert.Equal(lwd.Date, result.RequestedLwd?.Date);
            Assert.Equal(_manager.Id, result.ManagerEmployeeId);

            var myExit = await _service.GetMyExitCaseAsync(leaverUser);
            Assert.True(myExit.HasActiveCase);
            Assert.Equal(ExitStatus.Submitted, myExit.CaseDetail?.Status);
            Assert.True(myExit.CanWithdraw);
            Assert.True(myExit.DaysRemainingToLwd >= 29);
        }

        [Fact]
        public async Task SubmitResignation_DuplicateActiveCase_ThrowsException()
        {
            var leaverUser = Principal("bob@company.com");
            await _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
            {
                ReasonCategory = "Personal / Health",
                Reason = "Need time off for family reasons.",
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
                {
                    ReasonCategory = "Other",
                    Reason = "Submitting another resignation.",
                    RequestedLwd = DateTime.Today.AddDays(30)
                }));
        }

        [Fact]
        public async Task SubmitResignation_PastLwd_ThrowsException()
        {
            var leaverUser = Principal("bob@company.com");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
                {
                    ReasonCategory = "Relocation",
                    Reason = "Moving abroad tomorrow.",
                    RequestedLwd = DateTime.Today.AddDays(-1)
                }));
        }

        [Fact]
        public async Task WithdrawResignation_SelfService_Success()
        {
            var leaverUser = Principal("bob@company.com");
            var submitted = await _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
            {
                ReasonCategory = "Higher Studies",
                Reason = "Pursuing higher education.",
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            var withdrawn = await _service.WithdrawResignationAsync(leaverUser, submitted.Id, new WithdrawResignationDto
            {
                Reason = "Decision revised after discussion with leadership."
            });

            Assert.Equal(ExitStatus.Withdrawn, withdrawn.Status);

            var dbCase = await _appDb.ExitCase.FindAsync(submitted.Id);
            Assert.Equal(ExitStatus.Withdrawn, dbCase!.Status);
        }

        [Fact]
        public async Task WithdrawResignation_OtherEmployee_ThrowsUnauthorized()
        {
            var leaverUser = Principal("bob@company.com");
            var otherUser = Principal("charlie@company.com");

            var submitted = await _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
            {
                ReasonCategory = "Career Growth",
                Reason = "Opportunity elsewhere.",
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                _service.WithdrawResignationAsync(otherUser, submitted.Id, new WithdrawResignationDto
                {
                    Reason = "Malicious withdrawal attempt."
                }));
        }

        [Fact]
        public async Task WithdrawResignation_AlreadyAccepted_ThrowsInvalidOperation()
        {
            var leaverUser = Principal("bob@company.com");
            var managerUser = Principal("alice@company.com");

            var submitted = await _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
            {
                ReasonCategory = "Compensation",
                Reason = "Better compensation package.",
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            // Manager accepts
            await _service.DecideResignationAsync(managerUser, submitted.Id, new DecideResignationDto
            {
                Approve = true,
                Remarks = "Accepted.",
                ConcurrencyToken = submitted.ConcurrencyToken
            });

            // Withdrawal now forbidden
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.WithdrawResignationAsync(leaverUser, submitted.Id, new WithdrawResignationDto
                {
                    Reason = "Attempt to withdraw after approval."
                }));
        }

        [Fact]
        public async Task GetTeamExitCases_ManagerSeesReportee_UnrelatedUserDoesNot()
        {
            var leaverUser = Principal("bob@company.com");
            var managerUser = Principal("alice@company.com");
            var otherUser = Principal("charlie@company.com");

            await _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
            {
                ReasonCategory = "Career Growth",
                Reason = "New job offer.",
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            var managerCases = await _service.GetTeamExitCasesAsync(managerUser);
            Assert.Contains(managerCases, c => c.EmployeeId == _leaver.Id);

            var otherCases = await _service.GetTeamExitCasesAsync(otherUser);
            Assert.DoesNotContain(otherCases, c => c.EmployeeId == _leaver.Id);
        }

        [Fact]
        public async Task DecideResignation_ManagerApprove_GeneratesChecklistAndTransitionsToInClearance()
        {
            var leaverUser = Principal("bob@company.com");
            var managerUser = Principal("alice@company.com");

            var submitted = await _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
            {
                ReasonCategory = "Relocation",
                Reason = "Relocating to another state.",
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            var approvedLwd = DateTime.Today.AddDays(25);
            var decided = await _service.DecideResignationAsync(managerUser, submitted.Id, new DecideResignationDto
            {
                Approve = true,
                ApprovedLwd = approvedLwd,
                NoticePeriodBuyoutDays = 5,
                Remarks = "Approved with 5 days buyout.",
                ConcurrencyToken = submitted.ConcurrencyToken
            });

            Assert.Equal(ExitStatus.InClearance, decided.Status);
            Assert.Equal(approvedLwd.Date, decided.ApprovedLwd?.Date);
            Assert.NotEmpty(decided.Items);

            // Verify manager events logged
            var events = await _appDb.ExitCaseEvent
                .Where(e => e.ExitCaseId == submitted.Id && e.EventType == "ManagerApproved")
                .ToListAsync();
            Assert.Single(events);
            Assert.Contains("5 days", events[0].Summary);
        }

        [Fact]
        public async Task DecideResignation_ManagerReject_SetsStatusToRejected()
        {
            var leaverUser = Principal("bob@company.com");
            var managerUser = Principal("alice@company.com");

            var submitted = await _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
            {
                ReasonCategory = "Other",
                Reason = "Feeling overwhelmed.",
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            var decided = await _service.DecideResignationAsync(managerUser, submitted.Id, new DecideResignationDto
            {
                Approve = false,
                Remarks = "Discussed concerns and offered internal role change.",
                ConcurrencyToken = submitted.ConcurrencyToken
            });

            Assert.Equal(ExitStatus.Rejected, decided.Status);

            var dbCase = await _appDb.ExitCase.FindAsync(submitted.Id);
            Assert.Equal(ExitStatus.Rejected, dbCase!.Status);
        }

        [Fact]
        public async Task DecideResignation_NonManager_ThrowsUnauthorized()
        {
            var leaverUser = Principal("bob@company.com");
            var otherUser = Principal("charlie@company.com");

            var submitted = await _service.SubmitResignationAsync(leaverUser, new SubmitResignationDto
            {
                ReasonCategory = "Career Growth",
                Reason = "New opportunities.",
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                _service.DecideResignationAsync(otherUser, submitted.Id, new DecideResignationDto
                {
                    Approve = true,
                    ConcurrencyToken = submitted.ConcurrencyToken
                }));
        }

        [Fact]
        public async Task GetExitAnalytics_AggregatesKpis_Correctly()
        {
            var adminUser = Principal("admin@company.com", "SuperAdmin");

            var initiated = await _service.InitiateExitAsync(adminUser, new InitiateExitRequest
            {
                EmployeeId = _leaver.Id,
                Type = ExitType.Resignation,
                ReasonCategory = "Better Opportunity",
                Reason = "Moving to new role.",
                NoticeDays = 30,
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            var accepted = await _service.AcceptExitAsync(adminUser, initiated.Id, new AcceptExitRequest
            {
                ApprovedLwd = DateTime.Today.AddDays(30),
                HrNote = "Standard exit agreed.",
                ConcurrencyToken = initiated.ConcurrencyToken
            });

            var item = await _service.AddCustomItemAsync(adminUser, accepted.Id, new AddCustomItemRequest
            {
                Team = ClearanceTeam.IT,
                Title = "Missing Monitor Cable",
                Mandatory = true
            });

            await _service.ClearItemAsync(adminUser, item.Id, new ClearItemRequest
            {
                Status = ClearanceItemStatus.Cleared,
                RecoveryAmount = 450.00m,
                Remark = "Cable missing, fee assessed.",
                ConcurrencyToken = item.ConcurrencyToken
            });

            var analytics = await _service.GetExitAnalyticsAsync(adminUser);

            Assert.NotNull(analytics);
            Assert.True(analytics.TotalExitsCount >= 1);
            Assert.True(analytics.ActiveInClearanceCount >= 1);
            Assert.True(analytics.TotalRecoveryDuesAmount >= 450.00m);
            Assert.Contains(analytics.ReasonDistribution, r => r.ReasonCategory == "Better Opportunity");
            Assert.Contains(analytics.DepartmentAttrition, d => d.Name == "Engineering");
            Assert.True(analytics.MonthlyTrends.Count == 6);
        }

        [Fact]
        public async Task GenerateExitReportExcel_ProducesValidNonEmptyBytes()
        {
            var adminUser = Principal("admin@company.com", "SuperAdmin");

            await _service.InitiateExitAsync(adminUser, new InitiateExitRequest
            {
                EmployeeId = _leaver.Id,
                Type = ExitType.Resignation,
                ReasonCategory = "Higher Studies",
                Reason = "Pursuing Master's degree.",
                NoticeDays = 15,
                RequestedLwd = DateTime.Today.AddDays(15)
            });

            var bytes = await _service.GenerateExitReportExcelAsync(adminUser);

            Assert.NotNull(bytes);
            Assert.True(bytes.Length > 0);
            Assert.Equal(0x50, bytes[0]);
            Assert.Equal(0x4B, bytes[1]);
        }

        // --- Batch 1 Hardening & Authorization Tests ---

        private void GrantRole(string roleName, params (string Permission, PermissionScope Scope)[] grants)
        {
            var existing = _authDb.Roles.FirstOrDefault(r => r.Name == roleName);
            if (existing == null)
            {
                existing = new ApplicationRole
                {
                    Id = Guid.NewGuid(),
                    Name = roleName,
                    NormalizedName = roleName.ToUpperInvariant(),
                    CanView = true,
                    CanEdit = true
                };
                _authDb.Roles.Add(existing);
                _authDb.SaveChanges();
            }

            foreach (var (perm, scope) in grants)
            {
                _authDb.RolePermissions.Add(new RolePermission
                {
                    RoleId = existing.Id,
                    Permission = perm,
                    Scope = scope
                });
            }
            _authDb.SaveChanges();
        }

        private Company AddOtherCompany()
        {
            var c = new Company
            {
                CompanyCode = "OTH",
                Name = "Other Subsidiary",
                EmployeeIdPrefix = "OTH",
                Address = "Mumbai",
                State = "MH",
                GSTNNumber = "27ABCDE1234F1Z5"
            };
            _appDb.Company.Add(c);
            _appDb.SaveChanges();
            return c;
        }

        private Employee AddEmployee(string code, string name, string email, Company company, int? managerId = null)
        {
            var emp = new Employee
            {
                EmployeeId = code,
                EmployeeName = name,
                EmailId = email,
                CompanyId = company.Id,
                CompanyCode = company.CompanyCode,
                ManagerId = managerId,
                Department = "Operations",
                Designation = "Specialist",
                Status = EmployeeStatus.Permanent,
                PermanentAddress = "Addr",
                PCountry = "India",
                PState = "KA",
                PPin = "560001",
                MobileNumber = "9000000001"
            };
            _appDb.Employee.Add(emp);
            _appDb.SaveChanges();
            return emp;
        }

        private async Task<ExitCaseDetailDto> CreateInClearanceCaseAsync(int employeeId)
        {
            var admin = Principal("super@company.com", "Admin");
            var svc = CreateService();
            var initiated = await svc.InitiateExitAsync(admin, new InitiateExitRequest
            {
                EmployeeId = employeeId,
                Type = ExitType.Resignation,
                NoticeDays = 30,
                RequestedLwd = DateTime.Today.AddDays(30)
            });
            return await CreateService().AcceptExitAsync(admin, initiated.Id, new AcceptExitRequest
            {
                ApprovedLwd = DateTime.Today.AddDays(30),
                ConcurrencyToken = initiated.ConcurrencyToken
            });
        }

        [Fact]
        public async Task ClearItem_PermissionsAndScopeEnforced_StrictlyPerTeamAndManagerHierarchy()
        {
            GrantRole("ITDesk", (Permissions.Exit.ClearIt, PermissionScope.Company));
            GrantRole("HrExitManager", (Permissions.Exit.Manage, PermissionScope.Company));

            var itOfficer = AddEmployee("CIS010", "Ian IT", "ian.it@company.com", _company);
            var hrOfficer = AddEmployee("CIS011", "Hannah HR", "hannah.hr@company.com", _company);
            var peerEmployee = _directReport; // Charlie, no Exit grants

            var otherCo = AddOtherCompany();
            var otherCoEmp = AddEmployee("OTH001", "Oliver Other", "oliver@other.com", otherCo);

            var leaverCase = await CreateInClearanceCaseAsync(_leaver.Id);
            var otherCoCase = await CreateInClearanceCaseAsync(otherCoEmp.Id);
            var itSelfCase = await CreateInClearanceCaseAsync(itOfficer.Id);

            var itItem = leaverCase.Items.First(i => i.Team == ClearanceTeam.IT);
            var finItem = leaverCase.Items.First(i => i.Team == ClearanceTeam.Finance);
            var hrItem = leaverCase.Items.First(i => i.Team == ClearanceTeam.HR);
            var mgrItem = leaverCase.Items.First(i => i.Team == ClearanceTeam.Manager);
            var otherItItem = otherCoCase.Items.First(i => i.Team == ClearanceTeam.IT);
            var itOwnItem = itSelfCase.Items.First(i => i.Team == ClearanceTeam.IT);

            var peerPrincipal = Principal(peerEmployee.EmailId);
            var itPrincipal = Principal(itOfficer.EmailId, "ITDesk");
            var hrManagePrincipal = Principal(hrOfficer.EmailId, "HrExitManager");
            var managerPrincipal = Principal(_manager.EmailId); // No Exit grants, reporting manager of _leaver

            // 1. Ordinary employee cannot clear another employee's IT, Finance, or HR items
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().ClearItemAsync(peerPrincipal, itItem.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = itItem.ConcurrencyToken }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().ClearItemAsync(peerPrincipal, finItem.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = finItem.ConcurrencyToken }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().ClearItemAsync(peerPrincipal, hrItem.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = hrItem.ConcurrencyToken }));

            // 2. IT holder can clear IT item in scope, cannot clear Finance/HR items, cannot clear own item, cannot clear out-of-scope company item
            var afterItClear = await CreateService().ClearItemAsync(itPrincipal, itItem.Id, new ClearItemRequest
            {
                Status = ClearanceItemStatus.Cleared,
                Remark = "Laptop collected",
                ConcurrencyToken = itItem.ConcurrencyToken
            });
            Assert.Equal(ClearanceItemStatus.Cleared, afterItClear.Items.First(i => i.Id == itItem.Id).Status);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().ClearItemAsync(itPrincipal, finItem.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = finItem.ConcurrencyToken }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().ClearItemAsync(itPrincipal, hrItem.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = hrItem.ConcurrencyToken }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().ClearItemAsync(itPrincipal, itOwnItem.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = itOwnItem.ConcurrencyToken }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().ClearItemAsync(itPrincipal, otherItItem.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = otherItItem.ConcurrencyToken }));

            // 3. Reporting manager (no Exit grants) can act ONLY on Manager-team items of own subtree
            var afterMgrClear = await CreateService().ClearItemAsync(managerPrincipal, mgrItem.Id, new ClearItemRequest
            {
                Status = ClearanceItemStatus.Cleared,
                Remark = "KT complete",
                ConcurrencyToken = mgrItem.ConcurrencyToken
            });
            Assert.Equal(ClearanceItemStatus.Cleared, afterMgrClear.Items.First(i => i.Id == mgrItem.Id).Status);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().ClearItemAsync(managerPrincipal, finItem.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = finItem.ConcurrencyToken }));

            // 4. Exit.Manage overrides team permissions for in-scope employee, but blocked out-of-scope
            var afterHrOverride = await CreateService().ClearItemAsync(hrManagePrincipal, finItem.Id, new ClearItemRequest
            {
                Status = ClearanceItemStatus.Cleared,
                Remark = "HR override",
                ConcurrencyToken = finItem.ConcurrencyToken
            });
            Assert.Equal(ClearanceItemStatus.Cleared, afterHrOverride.Items.First(i => i.Id == finItem.Id).Status);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().ClearItemAsync(hrManagePrincipal, otherItItem.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = otherItItem.ConcurrencyToken }));
        }

        [Fact]
        public async Task GetDeskItems_FilteredByTeamScopeAndReportingHierarchy()
        {
            GrantRole("ITCompanyDesk", (Permissions.Exit.ClearIt, PermissionScope.Company));

            var itOfficer = AddEmployee("CIS020", "IT Desk", "itdesk@company.com", _company);
            var otherCo = AddOtherCompany();
            var otherCoEmp = AddEmployee("OTH002", "Other Co Emp", "other2@other.com", otherCo);

            var c1 = await CreateInClearanceCaseAsync(_leaver.Id);
            var c2 = await CreateInClearanceCaseAsync(otherCoEmp.Id);
            var cOwnIt = await CreateInClearanceCaseAsync(itOfficer.Id);

            var itPrincipal = Principal(itOfficer.EmailId, "ITCompanyDesk");
            var mgrPrincipal = Principal(_manager.EmailId);
            var ordinaryPrincipal = Principal(_directReport.EmailId);

            var itDeskForIt = await CreateService().GetDeskItemsAsync(itPrincipal, ClearanceTeam.IT);
            Assert.NotEmpty(itDeskForIt);
            Assert.All(itDeskForIt, i => Assert.Equal(c1.Id, i.ExitCaseId)); // only same company & excludes own case cOwnIt & otherCo c2

            // IT user cannot see Finance, HR, or Manager desk
            Assert.Empty(await CreateService().GetDeskItemsAsync(itPrincipal, ClearanceTeam.Finance));
            Assert.Empty(await CreateService().GetDeskItemsAsync(itPrincipal, ClearanceTeam.HR));
            Assert.Empty(await CreateService().GetDeskItemsAsync(itPrincipal, ClearanceTeam.Manager));

            // Manager sees only Manager desk for own subtree
            var mgrDesk = await CreateService().GetDeskItemsAsync(mgrPrincipal, ClearanceTeam.Manager);
            Assert.NotEmpty(mgrDesk);
            Assert.All(mgrDesk, i => Assert.Equal(c1.Id, i.ExitCaseId));
            Assert.Empty(await CreateService().GetDeskItemsAsync(mgrPrincipal, ClearanceTeam.IT));

            // Ordinary employee sees nothing on any desk
            Assert.Empty(await CreateService().GetDeskItemsAsync(ordinaryPrincipal, ClearanceTeam.IT));
            Assert.Empty(await CreateService().GetDeskItemsAsync(ordinaryPrincipal, ClearanceTeam.Manager));
        }

        [Fact]
        public async Task DecideResignation_UsesPermissionResolver_AndBlocksSelfAndUnauthorized()
        {
            GrantRole("HR", (Permissions.Exit.Manage, PermissionScope.All));
            var hrEmp = AddEmployee("CIS030", "HR User", "hr.role@company.com", _company);
            var adminEmp = AddEmployee("CIS031", "Admin Emp", "admin.emp@company.com", _company);

            // HR can approve Bob's resignation (no "Permission" claim, resolved via RolePermissions)
            var bobSub = await CreateService().SubmitResignationAsync(Principal(_leaver.EmailId), new SubmitResignationDto
            {
                ReasonCategory = "Career Growth",
                Reason = "Moving on",
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            var ordinaryUser = Principal(_directReport.EmailId);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().DecideResignationAsync(ordinaryUser, bobSub.Id, new DecideResignationDto
                {
                    Approve = true,
                    ConcurrencyToken = bobSub.ConcurrencyToken
                }));

            var hrPrincipal = Principal(hrEmp.EmailId, "HR");
            var decidedByHr = await CreateService().DecideResignationAsync(hrPrincipal, bobSub.Id, new DecideResignationDto
            {
                Approve = true,
                ApprovedLwd = DateTime.Today.AddDays(30),
                ConcurrencyToken = bobSub.ConcurrencyToken
            });
            Assert.Equal(ExitStatus.InClearance, decidedByHr.Status);

            // HR user cannot decide their OWN resignation
            var hrOwnSub = await CreateService().SubmitResignationAsync(hrPrincipal, new SubmitResignationDto
            {
                ReasonCategory = "Other",
                Reason = "Leaving",
                RequestedLwd = DateTime.Today.AddDays(30)
            });
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().DecideResignationAsync(hrPrincipal, hrOwnSub.Id, new DecideResignationDto
                {
                    Approve = true,
                    ConcurrencyToken = hrOwnSub.ConcurrencyToken
                }));

            // Even Admin cannot decide their OWN resignation
            var adminPrincipal = Principal(adminEmp.EmailId, "Admin");
            var adminOwnSub = await CreateService().SubmitResignationAsync(adminPrincipal, new SubmitResignationDto
            {
                ReasonCategory = "Other",
                Reason = "Admin leaving",
                RequestedLwd = DateTime.Today.AddDays(30)
            });
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().DecideResignationAsync(adminPrincipal, adminOwnSub.Id, new DecideResignationDto
                {
                    Approve = true,
                    ConcurrencyToken = adminOwnSub.ConcurrencyToken
                }));
        }

        [Fact]
        public async Task WriteMethods_EnforceManageScope_AndKeepAdminUnrestricted()
        {
            GrantRole("CompanyExitHR", (Permissions.Exit.Manage, PermissionScope.Company));
            var hrEmp = AddEmployee("CIS040", "Local HR", "localhr@company.com", _company);
            var scopedHr = Principal(hrEmp.EmailId, "CompanyExitHR");
            var admin = Principal("super@company.com", "Admin");

            var otherCo = AddOtherCompany();
            var otherEmp = AddEmployee("OTH003", "Other Emp", "other3@other.com", otherCo);

            // Initiate out-of-scope blocked
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().InitiateExitAsync(scopedHr, new InitiateExitRequest { EmployeeId = otherEmp.Id, Type = ExitType.Resignation, NoticeDays = 30 }));

            // Initiate in-scope allowed
            var inScopeSubmitted = await CreateService().InitiateExitAsync(scopedHr, new InitiateExitRequest { EmployeeId = _leaver.Id, Type = ExitType.Resignation, NoticeDays = 30 });
            Assert.Equal(ExitStatus.Submitted, inScopeSubmitted.Status);

            // Admin creates out-of-scope case
            var otherSubmitted = await CreateService().InitiateExitAsync(admin, new InitiateExitRequest { EmployeeId = otherEmp.Id, Type = ExitType.Resignation, NoticeDays = 30 });

            // Scoped HR blocked from Accept, UpdateLwd, AddCustomItem, Complete, Cancel on out-of-scope case
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().AcceptExitAsync(scopedHr, otherSubmitted.Id, new AcceptExitRequest { ApprovedLwd = DateTime.Today.AddDays(30), ConcurrencyToken = otherSubmitted.ConcurrencyToken }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().UpdateLwdAsync(scopedHr, otherSubmitted.Id, new UpdateLwdRequest { ApprovedLwd = DateTime.Today.AddDays(40), Reason = "Test", ConcurrencyToken = otherSubmitted.ConcurrencyToken }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().AddCustomItemAsync(scopedHr, otherSubmitted.Id, new AddCustomItemRequest { Team = ClearanceTeam.IT, Title = "Test" }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().CompleteExitAsync(scopedHr, otherSubmitted.Id, "Note", otherSubmitted.ConcurrencyToken));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().CancelExitAsync(scopedHr, otherSubmitted.Id, "Reason", otherSubmitted.ConcurrencyToken));

            // Clear all items of out-of-scope case as Admin and ensure Scoped HR still blocked from CompleteExitAsync
            var otherAccepted = await CreateService().AcceptExitAsync(admin, otherSubmitted.Id, new AcceptExitRequest { ApprovedLwd = DateTime.Today.AddDays(30), ConcurrencyToken = otherSubmitted.ConcurrencyToken });
            foreach (var it in otherAccepted.Items)
            {
                await CreateService().ClearItemAsync(admin, it.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = it.ConcurrencyToken });
            }
            var otherCleared = await CreateService().GetExitCaseDetailAsync(admin, otherAccepted.Id);
            Assert.Equal(ExitStatus.Cleared, otherCleared!.Status);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                CreateService().CompleteExitAsync(scopedHr, otherCleared.Id, "Trying out of scope", otherCleared.ConcurrencyToken));
        }

        [Fact]
        public async Task CompleteExit_RequiresClearedStatus_AndTerminalCasesRefuseItemMutations()
        {
            var admin = Principal("super@company.com", "Admin");

            // 1. Submitted cannot complete
            var s1 = await _service.InitiateExitAsync(admin, new InitiateExitRequest { EmployeeId = _leaver.Id, Type = ExitType.Resignation, NoticeDays = 30 });
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteExitAsync(admin, s1.Id, null, s1.ConcurrencyToken));

            // 2. InClearance (open mandatory items) cannot complete
            var inClearance = await _service.AcceptExitAsync(admin, s1.Id, new AcceptExitRequest { ApprovedLwd = DateTime.Today.AddDays(30), ConcurrencyToken = s1.ConcurrencyToken });
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteExitAsync(admin, inClearance.Id, null, inClearance.ConcurrencyToken));

            // Clear all mandatory items -> Cleared
            foreach (var it in inClearance.Items)
            {
                await _service.ClearItemAsync(admin, it.Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = it.ConcurrencyToken });
            }
            var cleared = await _service.GetExitCaseDetailAsync(admin, inClearance.Id);
            Assert.Equal(ExitStatus.Cleared, cleared!.Status);

            // 3. Complete from Cleared -> Relieved
            var relieved = await _service.CompleteExitAsync(admin, cleared.Id, "Done", cleared.ConcurrencyToken);
            Assert.Equal(ExitStatus.Relieved, relieved.Status);

            // Cannot complete again from Relieved
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteExitAsync(admin, relieved.Id, null, relieved.ConcurrencyToken));

            // Terminal Relieved refuses item modifications & AddCustomItem
            var anyRelievedItem = relieved.Items.First();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.ClearItemAsync(admin, anyRelievedItem.Id, new ClearItemRequest { Status = ClearanceItemStatus.Pending, ConcurrencyToken = anyRelievedItem.ConcurrencyToken }));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.AddCustomItemAsync(admin, relieved.Id, new AddCustomItemRequest { Team = ClearanceTeam.IT, Title = "Late item" }));

            // 4. Cancelled case cannot complete or mutate items
            var emp2 = AddEmployee("CIS050", "Emp Two", "emp2@company.com", _company);
            var s2 = await _service.InitiateExitAsync(admin, new InitiateExitRequest { EmployeeId = emp2.Id, Type = ExitType.Resignation, NoticeDays = 30 });
            var c2 = await _service.AcceptExitAsync(admin, s2.Id, new AcceptExitRequest { ApprovedLwd = DateTime.Today.AddDays(30), ConcurrencyToken = s2.ConcurrencyToken });
            var cancelled = await _service.CancelExitAsync(admin, c2.Id, "Retained", c2.ConcurrencyToken);
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteExitAsync(admin, cancelled.Id, null, cancelled.ConcurrencyToken));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.ClearItemAsync(admin, cancelled.Items.First().Id, new ClearItemRequest { Status = ClearanceItemStatus.Cleared, ConcurrencyToken = cancelled.Items.First().ConcurrencyToken }));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.AddCustomItemAsync(admin, cancelled.Id, new AddCustomItemRequest { Team = ClearanceTeam.HR, Title = "Blocked" }));

            // 5. Rejected and Withdrawn cases cannot complete
            var emp3 = AddEmployee("CIS051", "Emp Three", "emp3@company.com", _company);
            var emp3Sub = await _service.SubmitResignationAsync(Principal(emp3.EmailId), new SubmitResignationDto { ReasonCategory = "Other", Reason = "R1", RequestedLwd = DateTime.Today.AddDays(30) });
            var rejected = await _service.DecideResignationAsync(admin, emp3Sub.Id, new DecideResignationDto { Approve = false, Remarks = "No", ConcurrencyToken = emp3Sub.ConcurrencyToken });
            Assert.Equal(ExitStatus.Rejected, rejected.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteExitAsync(admin, rejected.Id, null, rejected.ConcurrencyToken));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.AddCustomItemAsync(admin, rejected.Id, new AddCustomItemRequest { Team = ClearanceTeam.HR, Title = "Late" }));

            var emp3Withdrawable = await _service.SubmitResignationAsync(Principal(emp3.EmailId), new SubmitResignationDto { ReasonCategory = "Other", Reason = "R2", RequestedLwd = DateTime.Today.AddDays(30) });
            var withdrawn = await _service.WithdrawResignationAsync(Principal(emp3.EmailId), emp3Withdrawable.Id, new WithdrawResignationDto { Reason = "Stay" });
            Assert.Equal(ExitStatus.Withdrawn, withdrawn.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CompleteExitAsync(admin, withdrawn.Id, null, withdrawn.ConcurrencyToken));
        }

        [Fact]
        public async Task GetExitCaseDetail_SkipLevelManagerCanOpenDetail()
        {
            // Hierarchy: _manager (Alice) -> _leaver (Bob) -> _directReport (Charlie)
            var charlieUser = Principal(_directReport.EmailId);
            var aliceUser = Principal(_manager.EmailId); // skip-level manager, no Exit grants

            var submitted = await _service.SubmitResignationAsync(charlieUser, new SubmitResignationDto
            {
                ReasonCategory = "Relocation",
                Reason = "Moving home",
                RequestedLwd = DateTime.Today.AddDays(30)
            });

            var teamList = await _service.GetTeamExitCasesAsync(aliceUser);
            Assert.Contains(teamList, t => t.Id == submitted.Id);

            var detail = await _service.GetExitCaseDetailAsync(aliceUser, submitted.Id);
            Assert.NotNull(detail);
            Assert.Equal(_directReport.Id, detail!.EmployeeId);
        }

        [Fact]
        public async Task ExitController_Returns403WithMessage_WhenServiceThrowsUnauthorized()
        {
            var leaverCase = await CreateInClearanceCaseAsync(_leaver.Id);
            var itItem = leaverCase.Items.First(i => i.Team == ClearanceTeam.IT);

            var controller = new ExitController(_service, NullLogger<ExitController>.Instance)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = Principal(_directReport.EmailId)
                    }
                }
            };

            var actionResult = await controller.ClearItem(itItem.Id, new ClearItemRequest
            {
                Status = ClearanceItemStatus.Cleared,
                ConcurrencyToken = itItem.ConcurrencyToken
            });

            var objectResult = Assert.IsType<ObjectResult>(actionResult.Result);
            Assert.Equal(StatusCodes.Status403Forbidden, objectResult.StatusCode);
            Assert.NotNull(objectResult.Value);
        }

        // Test Allocation Repository stub
        private sealed class TestAllocationRepository : IAllocationRepository
        {
            public List<int> UnAllocatedIds { get; } = new();

            public Task<bool> UnAllocation(int id, DateTime? returnDate = null)
            {
                UnAllocatedIds.Add(id);
                return Task.FromResult(true);
            }

            public Task<Allocation> GetAllocationById(int id) => throw new NotImplementedException();
            public Task<Allocation> GetAllocationByAssetId(int id) => throw new NotImplementedException();
            public Task<IEnumerable<Allocation>> GetAllAllocation() => throw new NotImplementedException();
            public Task<ApiResponse<Allocation>> UpsertAllocationAsync(Allocation data) => throw new NotImplementedException();
            public Task<ApiResponse<Allocation>> EmployeeAllocationDetails(string key) => throw new NotImplementedException();
            public Task<ApiResponse<Allocation>> EmployeeAllocationResponce(Allocation data) => throw new NotImplementedException();
            public Task<Allocation> ShareAllocationDetailsToEmployeeViaEmail(int id) => throw new NotImplementedException();
            public Task<string> ReadAllocationCommentById(int id) => throw new NotImplementedException();
        }

        private sealed class NoOpHubContext<THub> : IHubContext<THub> where THub : Hub
        {
            public IHubClients Clients => new NoOpClients();
            public IGroupManager Groups => new NoOpGroups();

            private sealed class NoOpClients : IHubClients
            {
                public IClientProxy All => new NoOpProxy();
                public IClientProxy AllExcept(IReadOnlyList<string> e) => new NoOpProxy();
                public IClientProxy Client(string c) => new NoOpProxy();
                public IClientProxy Clients(IReadOnlyList<string> c) => new NoOpProxy();
                public IClientProxy Group(string g) => new NoOpProxy();
                public IClientProxy GroupExcept(string g, IReadOnlyList<string> e) => new NoOpProxy();
                public IClientProxy Groups(IReadOnlyList<string> g) => new NoOpProxy();
                public IClientProxy User(string u) => new NoOpProxy();
                public IClientProxy Users(IReadOnlyList<string> u) => new NoOpProxy();
            }

            private sealed class NoOpProxy : IClientProxy
            {
                public Task SendCoreAsync(string method, object?[] args, CancellationToken token = default) =>
                    Task.CompletedTask;
            }

            private sealed class NoOpGroups : IGroupManager
            {
                public Task AddToGroupAsync(string c, string g, CancellationToken t = default) => Task.CompletedTask;
                public Task RemoveFromGroupAsync(string c, string g, CancellationToken t = default) => Task.CompletedTask;
            }
        }
    }
}
