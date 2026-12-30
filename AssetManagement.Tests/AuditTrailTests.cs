using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Audit;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Audit;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// The audit log, wired the way Program.cs wires it: both databases carry the interceptors, each
    /// "request" gets its own scope and HttpContext, and the trail is flushed when the request ends,
    /// as UseAuditTrail does.
    /// </summary>
    public class AuditTrailTests : IDisposable
    {
        private readonly SqliteConnection _appConnection = new("Data Source=:memory:");
        private readonly SqliteConnection _authConnection = new("Data Source=:memory:");
        private readonly HttpContextAccessor _http = new();
        private readonly ServiceProvider _root;
        private readonly int _companyId;

        private static readonly ClaimsPrincipal Hr = new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, "hr@x.com"),
            new Claim(ClaimTypes.NameIdentifier, "11111111-1111-1111-1111-111111111111"),
        }, "Identity.Application"));

        public AuditTrailTests()
        {
            _appConnection.Open();
            _authConnection.Open();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IHttpContextAccessor>(_http);
            services.AddScoped<AuditTrail>();
            services.AddSingleton<AuditSaveChangesInterceptor>();
            services.AddSingleton<AuditTransactionInterceptor>();
            services.AddDbContext<AppDbContext>((sp, o) => o
                .UseSqlite(_appConnection)
                .AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>(), sp.GetRequiredService<AuditTransactionInterceptor>())
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));
            services.AddDbContext<AuthDbContext>((sp, o) => o
                .UseSqlite(_authConnection)
                .AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>(), sp.GetRequiredService<AuditTransactionInterceptor>())
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));
            _root = services.BuildServiceProvider();

            // Setup runs outside any request, which is also what shows background work is not logged.
            using var scope = _root.CreateScope();
            var app = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            app.Database.Migrate();
            scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.Migrate();

            var company = Filled(new Company { CompanyCode = "CIS", Name = "Credent", EmployeeIdPrefix = "CIS" });
            app.Company.Add(company);
            app.SaveChanges();
            _companyId = company.Id;
            app.Employee.Add(Filled(new Employee
            {
                CompanyId = company.Id, CompanyCode = "CIS", EmployeeId = "CIS0001",
                EmployeeName = "HR Person", EmailId = "hr@x.com", Status = EmployeeStatus.Permanent,
                AadhaarNumber = "1234 5678 9012",
            }));
            app.SaveChanges();
        }

        public void Dispose()
        {
            _root.Dispose();
            _appConnection.Dispose();
            _authConnection.Dispose();
        }

        /// <summary>Required string columns get "" so a bare entity can be saved.</summary>
        private static T Filled<T>(T entity)
        {
            foreach (var p in typeof(T).GetProperties())
                if (p.PropertyType == typeof(string) && p.CanWrite && p.GetValue(entity) is null)
                    p.SetValue(entity, string.Empty);
            return entity;
        }

        private async Task Request(ClaimsPrincipal? user, Func<IServiceProvider, Task> work, Action<HttpContext>? setup = null)
        {
            await using var scope = _root.CreateAsyncScope();
            var context = new DefaultHttpContext
            {
                RequestServices = scope.ServiceProvider,
                User = user ?? new ClaimsPrincipal(new ClaimsIdentity()),
            };
            context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.5");
            setup?.Invoke(context);
            _http.HttpContext = context;
            try
            {
                await work(scope.ServiceProvider);
            }
            finally
            {
                await scope.ServiceProvider.GetRequiredService<AuditTrail>().FlushAsync();
                _http.HttpContext = null;
            }
        }

        private List<AuditEntry> Log()
        {
            using var scope = _root.CreateScope();
            return scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEntry.AsNoTracking().OrderBy(e => e.Id).ToList();
        }

        private static List<AuditChange> ChangesOf(AuditEntry e) =>
            JsonSerializer.Deserialize<List<AuditChange>>(e.Changes ?? "[]")!;

        private async Task<int> AddCompany(string name = "Acme", string code = "ACM")
        {
            var id = 0;
            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var c = Filled(new Company { CompanyCode = code, Name = name, EmployeeIdPrefix = code });
                db.Company.Add(c);
                await db.SaveChangesAsync();
                id = c.Id;
            });
            return id;
        }

        [Fact]
        public async Task An_addition_records_who_what_and_where_from()
        {
            var id = await AddCompany();

            var e = Assert.Single(Log());
            Assert.Equal(AuditAction.Created, e.Action);
            Assert.Equal("Company", e.Area);
            Assert.Equal(id.ToString(), e.RecordId);
            Assert.Equal("Acme (ACM)", e.RecordLabel);
            Assert.Equal("HR Person", e.ActorName);
            Assert.Equal("hr@x.com", e.ActorLogin);
            Assert.Equal("Web", e.Channel);
            Assert.Equal("10.0.0.5", e.IpAddress);
        }

        [Fact]
        public async Task An_edit_records_each_field_from_and_to()
        {
            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var c = await db.Company.SingleAsync(x => x.Id == _companyId);
                c.Name = "Credent Infotech";
                await db.SaveChangesAsync();
            });

            var e = Assert.Single(Log());
            Assert.Equal(AuditAction.Updated, e.Action);
            Assert.Equal(new AuditChange("Name", "Credent", "Credent Infotech"), Assert.Single(ChangesOf(e)));
        }

        /// <summary>
        /// Most repositories here save a posted form with Update(), which marks every column as
        /// modified and holds no old values. The log reads them back from the database, and lists
        /// only what actually differs.
        /// </summary>
        [Fact]
        public async Task An_edit_saved_with_Update_still_shows_only_what_changed()
        {
            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var posted = await db.Company.AsNoTracking().SingleAsync(x => x.Id == _companyId);
                posted.Name = "Credent Infotech";
                db.Company.Update(posted);
                await db.SaveChangesAsync();
            });

            var e = Assert.Single(Log());
            Assert.Equal(new AuditChange("Name", "Credent", "Credent Infotech"), Assert.Single(ChangesOf(e)));
        }

        [Fact]
        public async Task A_save_that_changes_nothing_is_not_an_edit()
        {
            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var posted = await db.Company.AsNoTracking().SingleAsync(x => x.Id == _companyId);
                db.Company.Update(posted);
                await db.SaveChangesAsync();
            });

            Assert.Empty(Log());
        }

        [Fact]
        public async Task Identity_numbers_are_recorded_as_changed_but_never_shown()
        {
            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var emp = await db.Employee.SingleAsync(x => x.EmployeeId == "CIS0001");
                emp.AadhaarNumber = "9999 8888 7777";
                await db.SaveChangesAsync();
            });

            var e = Assert.Single(Log());
            Assert.Equal("HR Person (CIS0001)", e.RecordLabel);
            var change = Assert.Single(ChangesOf(e));
            Assert.Equal(AuditDescriber.Hidden, change.From);
            Assert.Equal(AuditDescriber.Hidden, change.To);
            Assert.DoesNotContain("9999", e.Changes);
            Assert.DoesNotContain("1234", e.Changes);
        }

        [Fact]
        public async Task A_removal_records_what_was_removed()
        {
            var id = await AddCompany();

            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                db.Company.Remove(await db.Company.SingleAsync(x => x.Id == id));
                await db.SaveChangesAsync();
            });

            var e = Log().Last();
            Assert.Equal(AuditAction.Deleted, e.Action);
            Assert.Equal(id.ToString(), e.RecordId);
            Assert.Equal("Acme (ACM)", e.RecordLabel);
        }

        [Fact]
        public async Task A_change_rolled_back_is_not_logged_and_a_committed_one_is()
        {
            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                await using (var tx = await db.Database.BeginTransactionAsync())
                {
                    db.Company.Add(Filled(new Company { CompanyCode = "RB", Name = "Rolled back", EmployeeIdPrefix = "RB" }));
                    await db.SaveChangesAsync();
                    await tx.RollbackAsync();
                }
                db.ChangeTracker.Clear();
                await using (var tx = await db.Database.BeginTransactionAsync())
                {
                    db.Company.Add(Filled(new Company { CompanyCode = "OK", Name = "Committed", EmployeeIdPrefix = "OK" }));
                    await db.SaveChangesAsync();
                    await tx.CommitAsync();
                }
            });

            var e = Assert.Single(Log());
            Assert.Equal("Committed (OK)", e.RecordLabel);
        }

        [Fact]
        public async Task Work_outside_a_request_is_not_logged()
        {
            using var scope = _root.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Company.Add(Filled(new Company { CompanyCode = "BG", Name = "Background job", EmployeeIdPrefix = "BG" }));
            await db.SaveChangesAsync();

            Assert.Empty(Log());
        }

        [Fact]
        public async Task Bookkeeping_rows_are_not_logged()
        {
            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                db.Notification.Add(new Notification { Message = "hello", SenderName = "System" });
                await db.SaveChangesAsync();
            });

            Assert.Empty(Log());
        }

        /// <summary>
        /// ApiKeyService stamps LastUsedOn on every mobile call; each stamp used to become an
        /// "Updated · Api client" row, burying the real activity. Revoking the key still shows.
        /// </summary>
        [Fact]
        public async Task A_key_being_used_is_not_logged_but_a_change_to_it_is()
        {
            int id = 0;
            using (var scope = _root.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var key = new ApiClient { Name = "Mobile", KeyHash = "h", KeyPrefix = "am_", Last4 = "abcd" };
                db.ApiClients.Add(key);
                await db.SaveChangesAsync();
                id = key.Id;
            }

            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                (await db.ApiClients.SingleAsync(c => c.Id == id)).LastUsedOn = new DateTime(2026, 9, 25, 10, 0, 0);
                await db.SaveChangesAsync();
            });
            Assert.Empty(Log());

            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var key = await db.ApiClients.SingleAsync(c => c.Id == id);
                key.LastUsedOn = new DateTime(2026, 9, 25, 11, 0, 0);
                key.IsActive = false;
                await db.SaveChangesAsync();
            });
            var e = Assert.Single(Log());
            Assert.Equal(new AuditChange("Is active", "Yes", "No"), Assert.Single(ChangesOf(e)));
        }

        /// <summary>
        /// People sign in on the web with their email, but an account's user name can be anything —
        /// one set up by hand was called "DefaultUser", and every change its owner made was logged
        /// under that instead of their name.
        /// </summary>
        [Theory]
        [InlineData("hr@x.com", "HR Person")]                                   // an employee's email: their name
        [InlineData("it-admin@x.com", "DefaultUser (it-admin@x.com)")]         // no employee: both, so it can be traced
        public async Task Someone_is_named_by_their_email_when_their_user_name_says_nothing(string email, string expected)
        {
            var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, "DefaultUser"),
                new Claim(ClaimTypes.Email, email),
                new Claim(ClaimTypes.NameIdentifier, "22222222-2222-2222-2222-222222222222"),
            }, "Identity.Application"));

            await Request(user, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                (await db.Company.SingleAsync(x => x.Id == _companyId)).Name = "Renamed";
                await db.SaveChangesAsync();
            });

            var e = Assert.Single(Log());
            Assert.Equal(expected, e.ActorName);
            Assert.Equal("DefaultUser", e.ActorLogin);
        }

        [Fact]
        public async Task Someone_not_signed_in_is_recorded_as_such()
        {
            await Request(null, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                db.Company.Add(Filled(new Company { CompanyCode = "AN", Name = "Anon", EmployeeIdPrefix = "AN" }));
                await db.SaveChangesAsync();
            });

            var e = Assert.Single(Log());
            Assert.Equal("Not signed in", e.ActorName);
            Assert.Null(e.ActorLogin);
            Assert.Equal("Public link", e.Channel);
        }

        /// <summary>The mobile app authenticates with a JWT; the web with the Identity cookie.</summary>
        private static readonly ClaimsPrincipal HrOnPhone = new(new ClaimsIdentity(Hr.Claims, "AuthenticationTypes.Federation"));

        [Fact]
        public async Task The_mobile_app_is_told_apart_from_the_web()
        {
            await Request(HrOnPhone, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                db.Company.Add(Filled(new Company { CompanyCode = "MB", Name = "From phone", EmployeeIdPrefix = "MB" }));
                await db.SaveChangesAsync();
            }, c => c.Request.Headers.Authorization = "Bearer token");

            Assert.Equal("Mobile app", Assert.Single(Log()).Channel);
        }

        [Fact]
        public async Task A_stray_Bearer_header_on_a_web_request_is_still_the_web()
        {
            // The employee page leaves a vendor API token on its HttpClient; the app still
            // authenticates those calls by the cookie.
            await Request(Hr, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                db.Company.Add(Filled(new Company { CompanyCode = "WB", Name = "From web", EmployeeIdPrefix = "WB" }));
                await db.SaveChangesAsync();
            }, c => c.Request.Headers.Authorization = "Bearer vendor-token");

            Assert.Equal("Web", Assert.Single(Log()).Channel);
        }

        [Fact]
        public async Task A_refused_sign_in_keeps_the_address_that_was_tried()
        {
            await Request(null, sp =>
            {
                sp.GetRequiredService<AuditTrail>().SignIn(AuditAction.SignInFailed, "nobody@x.com", detail: "No account with this email");
                return Task.CompletedTask;
            });

            var e = Assert.Single(Log());
            Assert.Equal(AuditAction.SignInFailed, e.Action);
            Assert.Equal("Sign-in", e.Area);
            Assert.Equal("nobody@x.com", e.ActorName);
            Assert.Equal("No account with this email", e.Detail);
            Assert.Equal("Web", e.Channel);
        }

        [Fact]
        public async Task A_successful_sign_in_names_the_person()
        {
            await Request(null, sp =>
            {
                sp.GetRequiredService<AuditTrail>().SignIn(AuditAction.SignedIn, "hr@x.com", Guid.NewGuid(), "Password");
                return Task.CompletedTask;
            });

            var e = Assert.Single(Log());
            Assert.Equal("HR Person", e.ActorName);
            Assert.Equal("hr@x.com", e.ActorLogin);
        }

        [Fact]
        public async Task A_permission_granted_to_a_role_names_the_role()
        {
            var roleId = Guid.NewGuid();
            using (var setup = _root.CreateScope())
            {
                var auth = setup.ServiceProvider.GetRequiredService<AuthDbContext>();
                auth.Roles.Add(new ApplicationRole { Id = roleId, Name = "Manager", NormalizedName = "MANAGER" });
                auth.SaveChanges();
            }

            await Request(Hr, async sp =>
            {
                var auth = sp.GetRequiredService<AuthDbContext>();
                auth.RolePermissions.Add(new RolePermission { RoleId = roleId, Permission = Permissions.Employees.View, Scope = PermissionScope.All });
                await auth.SaveChangesAsync();
            });

            var e = Assert.Single(Log());
            Assert.Equal(AuditAction.Updated, e.Action);
            Assert.Equal("Role", e.Area);
            Assert.Equal("Manager", e.RecordLabel);
            Assert.Equal(new AuditChange(Describe(Permissions.Employees.View), "Not granted", "All"), Assert.Single(ChangesOf(e)));
        }

        private static string Describe(string permission) => Permissions.All.Single(d => d.Name == permission).Description;

        private Guid AddRole(string name, params (string Permission, PermissionScope Scope)[] grants)
        {
            var roleId = Guid.NewGuid();
            using var setup = _root.CreateScope();
            var auth = setup.ServiceProvider.GetRequiredService<AuthDbContext>();
            auth.Roles.Add(new ApplicationRole { Id = roleId, Name = name, NormalizedName = name.ToUpperInvariant() });
            foreach (var (permission, scope) in grants)
                auth.RolePermissions.Add(new RolePermission { RoleId = roleId, Permission = permission, Scope = scope });
            auth.SaveChanges();
            return roleId;
        }

        /// <summary>
        /// The role editor saves the whole role. It used to delete every grant and add the set back,
        /// and each row was logged on its own — one edit read as the administrator deleting every
        /// permission the role held. Now it is one entry saying what actually changed.
        /// </summary>
        [Fact]
        public async Task Saving_a_role_is_one_entry_listing_only_what_changed()
        {
            var roleId = AddRole("HR",
                (Permissions.Employees.View, PermissionScope.All),
                (Permissions.Leave.View, PermissionScope.All),
                (Permissions.Payroll.View, PermissionScope.All));

            await Request(Hr, async sp =>
            {
                var service = new RoleGrantService(sp.GetRequiredService<AuthDbContext>(),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<RoleGrantService>.Instance);
                await service.SetGrantsAsync(roleId, new List<RolePermission>
                {
                    new() { Permission = Permissions.Employees.View, Scope = PermissionScope.All },   // unchanged
                    new() { Permission = Permissions.Leave.View, Scope = PermissionScope.Team },     // narrowed
                    new() { Permission = Permissions.Letters.View, Scope = PermissionScope.All },    // added
                    // payroll.view left out: removed
                }, "hr@x.com");
            });

            var e = Assert.Single(Log());
            Assert.Equal(AuditAction.Updated, e.Action);
            Assert.Equal("Role", e.Area);
            Assert.Equal("HR", e.RecordLabel);
            Assert.Equal(roleId.ToString(), e.RecordId);
            var changes = ChangesOf(e);
            Assert.Equal(3, changes.Count);
            Assert.Contains(new AuditChange(Describe(Permissions.Leave.View), "All", "Team"), changes);
            Assert.Contains(new AuditChange(Describe(Permissions.Letters.View), "Not granted", "All"), changes);
            Assert.Contains(new AuditChange(Describe(Permissions.Payroll.View), "All", "Not granted"), changes);
        }

        [Fact]
        public async Task Saving_a_role_unchanged_is_not_logged()
        {
            var roleId = AddRole("Manager", (Permissions.Leave.View, PermissionScope.Team));

            await Request(Hr, async sp =>
            {
                // The old delete-everything-and-add-back shape, which must also read as nothing.
                var auth = sp.GetRequiredService<AuthDbContext>();
                auth.RolePermissions.RemoveRange(auth.RolePermissions.Where(g => g.RoleId == roleId));
                auth.RolePermissions.Add(new RolePermission { RoleId = roleId, Permission = Permissions.Leave.View, Scope = PermissionScope.Team });
                await auth.SaveChangesAsync();
            });

            Assert.Empty(Log());
        }

        /// <summary>
        /// The Users page changes someone's role by removing the old one and adding the new one, in
        /// two saves. That is one change to the person, not a deletion and a creation.
        /// </summary>
        [Fact]
        public async Task Changing_someones_role_reads_as_from_and_to()
        {
            var hr = AddRole("HR");
            var admin = AddRole("Admin");
            var userId = Guid.NewGuid();
            using (var setup = _root.CreateScope())
            {
                var auth = setup.ServiceProvider.GetRequiredService<AuthDbContext>();
                auth.Users.Add(Filled(new ApplicationUser { Id = userId, UserName = "chhagan@x.com", Email = "chhagan@x.com" }));
                auth.UserRoles.Add(new IdentityUserRole<Guid> { UserId = userId, RoleId = hr });
                auth.SaveChanges();
            }

            await Request(Hr, async sp =>
            {
                var auth = sp.GetRequiredService<AuthDbContext>();
                auth.UserRoles.Remove(await auth.UserRoles.SingleAsync(r => r.UserId == userId));
                await auth.SaveChangesAsync();
                auth.UserRoles.Add(new IdentityUserRole<Guid> { UserId = userId, RoleId = admin });
                await auth.SaveChangesAsync();
            });

            var e = Assert.Single(Log());
            Assert.Equal(AuditAction.Updated, e.Action);
            Assert.Equal("User account", e.Area);
            Assert.Equal("chhagan@x.com", e.RecordLabel);
            Assert.Equal(new AuditChange("Role", "HR", "Admin"), Assert.Single(ChangesOf(e)));
        }

        [Fact]
        public async Task The_log_page_filters_searches_and_pages_on_the_server()
        {
            await AddCompany("Acme", "ACM");
            await AddCompany("Beta", "BET");
            await Request(null, sp =>
            {
                sp.GetRequiredService<AuditTrail>().SignIn(AuditAction.SignInFailed, "nobody@x.com", detail: "Wrong password");
                return Task.CompletedTask;
            });

            using var scope = _root.CreateScope();
            var controller = new AuditLogController(scope.ServiceProvider.GetRequiredService<AppDbContext>());

            var created = await controller.List(action: AuditAction.Created);
            Assert.Equal(2, created.Total);
            Assert.Equal("Beta (BET)", created.Items[0].RecordLabel);   // newest first

            var search = await controller.List(q: "BETA");               // case does not matter
            Assert.Equal("Beta (BET)", Assert.Single(search.Items).RecordLabel);

            var signIns = await controller.List(area: "Sign-in");
            Assert.Equal("Wrong password", Assert.Single(signIns.Items).Detail);

            var paged = await controller.List(page: 2, pageSize: 2);
            Assert.Equal(3, paged.Total);
            Assert.Single(paged.Items);

            var tomorrow = await controller.List(from: DateTime.Today.AddDays(2));
            Assert.Equal(0, tomorrow.Total);

            Assert.Equal(new[] { "Company", "Sign-in" }, await controller.Areas(default));

            Assert.Equal(2, (await controller.List(kind: "changes")).Total);
            Assert.Equal(0, (await controller.List(kind: "signins")).Total);
            Assert.Equal("nobody@x.com", Assert.Single((await controller.List(kind: "failed")).Items).ActorLogin);

            var summary = await controller.Summary(default);
            Assert.Equal(2, summary.ChangesToday);
            Assert.Equal(0, summary.SignInsToday);
            Assert.Equal(1, summary.FailedSignIns24h);
            Assert.Equal(1, summary.ActivePeopleToday);   // hr@x.com; the refused address is not someone active
        }
    }
}
