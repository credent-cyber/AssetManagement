using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Audit;
using AssetManagement.Dto.Modules.Policies;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Modules.Audit;
using AssetManagement.Server.Modules.Policies;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.FileProviders;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Net.Http.Headers;
using Xunit;

namespace AssetManagement.Tests
{
    public sealed class CompanyPoliciesTests : IDisposable
    {
        private readonly SqliteConnection _appConn = new("Data Source=:memory:");
        private readonly SqliteConnection _authConn = new("Data Source=:memory:");
        private readonly string _tempRoot;
        private readonly HttpContextAccessor _httpAccessor = new();
        private readonly ServiceProvider _root;
        private readonly Company _compA;
        private readonly Company _compB;
        private readonly Employee _empA;
        private readonly Employee _empB;
        private readonly Employee _hrEmp;

        public CompanyPoliciesTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "PolicyTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);

            _appConn.Open();
            _authConn.Open();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IHttpContextAccessor>(_httpAccessor);
            services.AddScoped<AuditTrail>();
            services.AddSingleton<AuditSaveChangesInterceptor>();
            services.AddSingleton<AuditTransactionInterceptor>();

            services.AddDbContext<AppDbContext>((sp, o) => o
                .UseSqlite(_appConn)
                .AddInterceptors(
                    sp.GetRequiredService<AuditSaveChangesInterceptor>(),
                    sp.GetRequiredService<AuditTransactionInterceptor>())
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));

            services.AddDbContext<AuthDbContext>((sp, o) => o
                .UseSqlite(_authConn)
                .AddInterceptors(
                    sp.GetRequiredService<AuditSaveChangesInterceptor>(),
                    sp.GetRequiredService<AuditTransactionInterceptor>())
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));

            _root = services.BuildServiceProvider();

            using var scope = _root.CreateScope();
            var appDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var authDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            appDb.Database.Migrate();
            authDb.Database.Migrate();

            _compA = new Company
            {
                CompanyCode = "CMP_A",
                Name = "Company Alpha",
                EmployeeIdPrefix = "AL",
                Address = "Addr A",
                State = "KA",
                GSTNNumber = "29ABCDE1234F1Z5"
            };
            _compB = new Company
            {
                CompanyCode = "CMP_B",
                Name = "Company Beta",
                EmployeeIdPrefix = "BT",
                Address = "Addr B",
                State = "MH",
                GSTNNumber = "27ABCDE1234F1Z5"
            };
            appDb.Company.AddRange(_compA, _compB);
            appDb.SaveChanges();

            _empA = AddEmployee(appDb, "AL001", "Alice Alpha", "alice@compa.com", _compA);
            _empB = AddEmployee(appDb, "BT001", "Bob Beta", "bob@compb.com", _compB);
            _hrEmp = AddEmployee(appDb, "AL002", "Hannah HR", "hr@compa.com", _compA);

            SeedRole(authDb, "Employee", false, Array.Empty<(string, PermissionScope)>());
            SeedRole(authDb, "HR", false, new[] { (Permissions.Policies.Manage, PermissionScope.All) });
            SeedRole(authDb, "Admin", true, Array.Empty<(string, PermissionScope)>());
        }

        public void Dispose()
        {
            _root.Dispose();
            _appConn.Dispose();
            _authConn.Dispose();
            try
            {
                if (Directory.Exists(_tempRoot))
                    Directory.Delete(_tempRoot, recursive: true);
            }
            catch { }
        }

        private static Employee AddEmployee(AppDbContext db, string code, string name, string email, Company company)
        {
            var emp = new Employee
            {
                EmployeeId = code,
                EmployeeName = name,
                EmailId = email,
                CompanyId = company.Id,
                CompanyCode = company.CompanyCode,
                Department = "General",
                Designation = "Staff",
                Status = EmployeeStatus.Permanent,
                PermanentAddress = "Addr",
                PCountry = "India",
                PState = "KA",
                PPin = "560001",
                MobileNumber = "9000000000"
            };
            db.Employee.Add(emp);
            db.SaveChanges();
            return emp;
        }

        private static ApplicationRole SeedRole(AuthDbContext authDb, string name, bool fullAccess,
            IEnumerable<(string Permission, PermissionScope Scope)> grants)
        {
            var role = new ApplicationRole
            {
                Id = Guid.NewGuid(),
                Name = name,
                NormalizedName = name.ToUpperInvariant(),
                CanView = true,
                CanEdit = true,
                HasFullAccess = fullAccess
            };
            authDb.Roles.Add(role);
            foreach (var (p, s) in grants)
            {
                authDb.RolePermissions.Add(new RolePermission
                {
                    RoleId = role.Id,
                    Permission = p,
                    Scope = s
                });
            }
            authDb.SaveChanges();
            return role;
        }

        private static ClaimsPrincipal Principal(string email, params string[] roles)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.Email, email),
                new(ClaimTypes.Name, email),
                new(ClaimTypes.NameIdentifier, email)
            };
            foreach (var r in roles) claims.Add(new(ClaimTypes.Role, r));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "Identity.Application"));
        }

        private IConfiguration Config(long maxFileBytes = PolicyLimits.DefaultMaxFileBytes) =>
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Policies:StoragePath"] = _tempRoot,
                    ["Policies:MaxFileBytes"] = maxFileBytes.ToString()
                })
                .Build();

        private (PolicyService Service, AppDbContext AppDb, AuthDbContext AuthDb, AuditTrail Trail) CreateScope(
            ClaimsPrincipal user, long maxFileBytes = PolicyLimits.DefaultMaxFileBytes)
        {
            var scope = _root.CreateScope();
            var sp = scope.ServiceProvider;
            _httpAccessor.HttpContext = new DefaultHttpContext
            {
                User = user,
                RequestServices = sp
            };

            var appDb = sp.GetRequiredService<AppDbContext>();
            var authDb = sp.GetRequiredService<AuthDbContext>();
            var trail = sp.GetRequiredService<AuditTrail>();
            var storage = new PolicyStorageService(new FakeWebHostEnvironment(_tempRoot), Config(maxFileBytes), NullLogger<PolicyStorageService>.Instance);
            var svc = new PolicyService(
                appDb,
                storage,
                new CurrentEmployeeAccessor(appDb),
                new PermissionResolver(authDb),
                NullLogger<PolicyService>.Instance);

            return (svc, appDb, authDb, trail);
        }

        private static FormFile MakePdfFormFile(string fileName, string contentType = "application/pdf", byte[]? body = null)
        {
            var bytes = body ?? Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\n%%EOF\n");
            var stream = new MemoryStream(bytes);
            return new FormFile(stream, 0, bytes.Length, "file", fileName)
            {
                Headers = new HeaderDictionary(),
                ContentType = contentType
            };
        }

        [Fact]
        public async Task Upload_RejectsNonPdfExtension_WrongSignature_WrongContentType_AndOversizedFiles()
        {
            var hr = Principal(_hrEmp.EmailId, "HR");

            // 1. Non-PDF extension
            var (svc1, _, _, _) = CreateScope(hr);
            var txtFile = MakePdfFormFile("policy.txt", "text/plain", Encoding.ASCII.GetBytes("hello"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc1.CreateAsync(hr, "Bad Ext", null, PolicyCategories.ComplianceAndEthics, "1.0", DateTime.Today, null, true, txtFile));

            // 2. .pdf extension + application/pdf content-type, but wrong magic bytes (e.g. executable / HTML)
            var fakePdf = MakePdfFormFile("malware.pdf", "application/pdf", Encoding.ASCII.GetBytes("MZ\x90\x00ThisIsAnExeNotPdf"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc1.CreateAsync(hr, "Fake PDF", null, PolicyCategories.ComplianceAndEthics, "1.0", DateTime.Today, null, true, fakePdf));

            // 3. Wrong content type on valid magic bytes
            var badMime = MakePdfFormFile("goodbytes.pdf", "text/html");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc1.CreateAsync(hr, "Bad ContentType", null, PolicyCategories.Other, "1.0", DateTime.Today, null, true, badMime));

            // 4. Oversized file rejected cleanly against configured limit
            var (svcSmallCap, _, _, _) = CreateScope(hr, maxFileBytes: 64);
            var bigBytes = new byte[128];
            Encoding.ASCII.GetBytes("%PDF-1.7\n").CopyTo(bigBytes, 0);
            var bigFile = MakePdfFormFile("big.pdf", "application/pdf", bigBytes);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svcSmallCap.CreateAsync(hr, "Too Large", null, PolicyCategories.Hr, "1.0", DateTime.Today, null, true, bigFile));
            Assert.Contains("maximum allowed size", ex.Message, StringComparison.OrdinalIgnoreCase);

            // Confirm nothing leaked onto disk in _tempRoot
            Assert.Empty(Directory.GetFiles(_tempRoot));
        }

        [Fact]
        public async Task Upload_SanitizesFileName_AndStoresWithServerGeneratedGuidOutsideWwwroot()
        {
            var hr = Principal(_hrEmp.EmailId, "HR");
            var (svc, appDb, _, _) = CreateScope(hr);

            var tricky = MakePdfFormFile("../../secret\\..\\Anti\"Bribery?.pdf", "application/pdf");
            var created = await svc.CreateAsync(
                hr,
                "Anti-Bribery and Anti-Corruption Policy",
                "Zero tolerance policy.",
                PolicyCategories.ComplianceAndEthics,
                "1.0",
                DateTime.Today,
                null,
                true,
                tricky);

            Assert.DoesNotContain("/", created.OriginalFileName);
            Assert.DoesNotContain("\\", created.OriginalFileName);
            Assert.DoesNotContain("..", created.OriginalFileName);
            Assert.EndsWith(".pdf", created.OriginalFileName, StringComparison.OrdinalIgnoreCase);

            var row = await appDb.CompanyPolicy.AsNoTracking().FirstAsync(p => p.Id == created.Id);
            Assert.NotEqual(created.OriginalFileName, row.StoredFileName);
            Assert.True(File.Exists(Path.Combine(_tempRoot, row.StoredFileName)));
        }

        [Fact]
        public async Task CompanyScoping_ActiveAndDeletedVisibility_EnforcedForEmployees()
        {
            var hr = Principal(_hrEmp.EmailId, "HR");
            var alice = Principal(_empA.EmailId, "Employee");
            var bob = Principal(_empB.EmailId, "Employee");

            var (svcHr, _, _, _) = CreateScope(hr);
            var globalPolicy = await svcHr.CreateAsync(hr, "Global ABAC", null, PolicyCategories.ComplianceAndEthics, "1.0", DateTime.Today, null, true, MakePdfFormFile("abac.pdf"));
            var compAPolicy = await svcHr.CreateAsync(hr, "Alpha Leave Handbook", null, PolicyCategories.Hr, "1.0", DateTime.Today, _compA.CompanyCode, true, MakePdfFormFile("alpha.pdf"));
            var compBPolicy = await svcHr.CreateAsync(hr, "Beta Security", null, PolicyCategories.ItAndSecurity, "1.0", DateTime.Today, _compB.CompanyCode, true, MakePdfFormFile("beta.pdf"));
            var inactivePolicy = await svcHr.CreateAsync(hr, "Draft Policy", null, PolicyCategories.Other, "0.9", DateTime.Today, null, false, MakePdfFormFile("draft.pdf"));
            var deletedPolicy = await svcHr.CreateAsync(hr, "Removed Policy", null, PolicyCategories.Other, "1.0", DateTime.Today, null, true, MakePdfFormFile("old.pdf"));
            await svcHr.SoftDeleteAsync(hr, deletedPolicy.Id);

            // Alice (Company A) sees global + Alpha only
            var (svcAlice, _, _, _) = CreateScope(alice);
            var aliceList = await svcAlice.GetActiveForUserAsync(alice);
            Assert.Equal(2, aliceList.Count);
            Assert.Contains(aliceList, p => p.Id == globalPolicy.Id);
            Assert.Contains(aliceList, p => p.Id == compAPolicy.Id);
            Assert.DoesNotContain(aliceList, p => p.Id == compBPolicy.Id);
            Assert.DoesNotContain(aliceList, p => p.Id == inactivePolicy.Id);
            Assert.DoesNotContain(aliceList, p => p.Id == deletedPolicy.Id);

            // Alice can open global + Alpha PDFs, NOT Beta, inactive, or deleted PDFs
            var openGlobal = await svcAlice.OpenFileAsync(alice, globalPolicy.Id);
            Assert.NotNull(openGlobal);
            await openGlobal!.Value.Stream.DisposeAsync();

            var openAlpha = await svcAlice.OpenFileAsync(alice, compAPolicy.Id);
            Assert.NotNull(openAlpha);
            await openAlpha!.Value.Stream.DisposeAsync();

            Assert.Null(await svcAlice.OpenFileAsync(alice, compBPolicy.Id));
            Assert.Null(await svcAlice.OpenFileAsync(alice, inactivePolicy.Id));
            Assert.Null(await svcAlice.OpenFileAsync(alice, deletedPolicy.Id));

            // Bob (Company B) sees global + Beta only
            var (svcBob, _, _, _) = CreateScope(bob);
            var bobList = await svcBob.GetActiveForUserAsync(bob);
            Assert.Equal(2, bobList.Count);
            Assert.Contains(bobList, p => p.Id == globalPolicy.Id);
            Assert.Contains(bobList, p => p.Id == compBPolicy.Id);
            Assert.Null(await svcBob.OpenFileAsync(bob, compAPolicy.Id));
        }

        [Fact]
        public async Task ReplaceFile_KeepsSameRecord_UpdatesVersion_DeletesOldFile_AndWritesAuditEntries()
        {
            var hr = Principal(_hrEmp.EmailId, "HR");

            // Request 1: Upload
            var (svc1, appDb1, _, trail1) = CreateScope(hr);
            var created = await svc1.CreateAsync(hr, "Whistleblower Policy", "Initial", PolicyCategories.ComplianceAndEthics, "1.0", DateTime.Today, null, true, MakePdfFormFile("wb_v1.pdf"));
            var firstStored = (await appDb1.CompanyPolicy.AsNoTracking().FirstAsync(p => p.Id == created.Id)).StoredFileName;
            await trail1.FlushAsync();

            // Request 2: Edit metadata + Replace file with v2.0
            var (svc2, appDb2, _, trail2) = CreateScope(hr);
            var updatedMeta = await svc2.UpdateMetadataAsync(hr, created.Id, new PolicyMetadataUpdateDto
            {
                Title = "Whistleblower Policy Updated",
                Description = "Updated description",
                Category = PolicyCategories.ComplianceAndEthics,
                Version = "1.0",
                EffectiveDate = DateTime.Today,
                CompanyCode = null,
                IsActive = true,
                ConcurrencyToken = created.ConcurrencyToken
            });

            var replaced = await svc2.ReplaceFileAsync(
                hr,
                created.Id,
                "2.0",
                DateTime.Today.AddDays(1),
                MakePdfFormFile("wb_v2.pdf", body: Encoding.ASCII.GetBytes("%PDF-1.7\n%v2\n")),
                updatedMeta.ConcurrencyToken);
            await trail2.FlushAsync();

            Assert.Equal(created.Id, replaced.Id);
            Assert.Equal("2.0", replaced.Version);
            Assert.Equal("wb_v2.pdf", replaced.OriginalFileName);

            var secondStored = (await appDb2.CompanyPolicy.AsNoTracking().FirstAsync(p => p.Id == created.Id)).StoredFileName;
            Assert.NotEqual(firstStored, secondStored);
            Assert.False(File.Exists(Path.Combine(_tempRoot, firstStored)));
            Assert.True(File.Exists(Path.Combine(_tempRoot, secondStored)));

            // Request 3: Soft delete
            var (svc3, appDb3, _, trail3) = CreateScope(hr);
            await svc3.SoftDeleteAsync(hr, created.Id);
            await trail3.FlushAsync();

            var auditRows = await appDb3.AuditEntry.AsNoTracking()
                .Where(a => a.Area == "Company policy")
                .OrderBy(a => a.Id)
                .ToListAsync();

            Assert.True(auditRows.Count >= 3);
            Assert.Contains(auditRows, a => a.Action == AuditAction.Created && a.ActorLogin == _hrEmp.EmailId);
            Assert.Contains(auditRows, a => a.Action == AuditAction.Updated && (a.Changes ?? "").Contains("Version"));
            Assert.Contains(auditRows, a => a.Action == AuditAction.Updated && (a.Changes ?? "").Contains("Is deleted"));
        }

        [Fact]
        public void ControllerAuthorization_RequiresLoginOnAllEndpoints_AndPoliciesManageForMutations()
        {
            var ctrlType = typeof(PoliciesController);

            var classAuth = Assert.Single(ctrlType.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true));
            Assert.NotNull(classAuth);

            foreach (var actionName in new[] { nameof(PoliciesController.ManageList), nameof(PoliciesController.Upload), nameof(PoliciesController.UpdateMetadata), nameof(PoliciesController.ReplaceFile), nameof(PoliciesController.SoftDelete) })
            {
                var method = ctrlType.GetMethod(actionName)!;
                var reqPerm = Assert.Single(method.GetCustomAttributes(typeof(RequiresPermissionAttribute), inherit: true)) as RequiresPermissionAttribute;
                Assert.NotNull(reqPerm);
                Assert.Equal(PermissionPolicy.Name(Permissions.Policies.Manage, PermissionScope.Self), reqPerm!.Policy);
            }
        }

        [Fact]
        public async Task Controller_OpenFile_SetsInlineCacheControlAndNosniff_AndBlocksPathTricks()
        {
            var hr = Principal(_hrEmp.EmailId, "HR");
            var (svc, _, _, _) = CreateScope(hr);
            var created = await svc.CreateAsync(hr, "InfoSec Policy", null, PolicyCategories.ItAndSecurity, "1.0", DateTime.Today, null, true, MakePdfFormFile("infosec.pdf"));

            var ctrl = new PoliciesController(svc)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = Principal(_empA.EmailId, "Employee") }
                }
            };

            var okRes = await ctrl.OpenFile(created.Id, download: false);
            var fileResult = Assert.IsType<FileStreamResult>(okRes);
            Assert.Equal("application/pdf", fileResult.ContentType);
            Assert.Equal("private, no-store, max-age=0", ctrl.Response.Headers[HeaderNames.CacheControl].ToString());
            Assert.Equal("nosniff", ctrl.Response.Headers["X-Content-Type-Options"].ToString());
            Assert.StartsWith("inline", ctrl.Response.Headers[HeaderNames.ContentDisposition].ToString(), StringComparison.OrdinalIgnoreCase);
            await fileResult.FileStream.DisposeAsync();

            // Storage service rejects path traversal names
            var storage = new PolicyStorageService(new FakeWebHostEnvironment(_tempRoot), Config(), NullLogger<PolicyStorageService>.Instance);
            Assert.Null(storage.Open("..\\escape.pdf"));
            Assert.Null(storage.Open("sub/escape.pdf"));
            Assert.Null(storage.Open("notpdf.txt"));
        }

        [Fact]
        public async Task ExistingDbUpgrade_GrantsPoliciesManageToHrIdempotently_NeverTouchesCustomRoles()
        {
            using var conn = new SqliteConnection("Data Source=:memory:");
            conn.Open();
            using var auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(conn).Options);
            auth.Database.Migrate();

            using var appConn = new SqliteConnection("Data Source=:memory:");
            appConn.Open();
            using var appDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(appConn)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
                .Options);
            appDb.Database.Migrate();

            // Existing DB: HR role without policies.manage, plus an existing Employees.View grant and a custom role
            var hrRole = SeedRole(auth, "HR", false, new[] { (Permissions.Employees.View, PermissionScope.All) });
            var customRole = SeedRole(auth, "CustomAuditor", false, new[] { (Permissions.Reports.View, PermissionScope.Company) });

            await RolePermissionSeeder.EnsurePoliciesManageUpgradeAsync(auth, appDb, NullLogger.Instance);

            var hrGrants = await auth.RolePermissions.Where(g => g.RoleId == hrRole.Id).ToListAsync();
            Assert.Equal(2, hrGrants.Count);
            Assert.Contains(hrGrants, g => g.Permission == Permissions.Policies.Manage && g.Scope == PermissionScope.All);
            Assert.Contains(hrGrants, g => g.Permission == Permissions.Employees.View && g.Scope == PermissionScope.All);

            var customGrants = await auth.RolePermissions.Where(g => g.RoleId == customRole.Id).ToListAsync();
            var singleCustom = Assert.Single(customGrants);
            Assert.Equal(Permissions.Reports.View, singleCustom.Permission);

            // Simulate admin revoking policies.manage later; re-running startup upgrade does NOT resurrect it
            var policyGrant = hrGrants.First(g => g.Permission == Permissions.Policies.Manage);
            auth.RolePermissions.Remove(policyGrant);
            await auth.SaveChangesAsync();

            await RolePermissionSeeder.EnsurePoliciesManageUpgradeAsync(auth, appDb, NullLogger.Instance);
            Assert.False(await auth.RolePermissions.AnyAsync(g => g.RoleId == hrRole.Id && g.Permission == Permissions.Policies.Manage));
        }

        [Fact]
        public void SidebarAndNavRegistry_RenameHelpToSupportAndPolicies_WithoutAddingSidebarEntry()
        {
            // No new "Company Policies" entry in NavRegistry sidebar groups or entries
            Assert.DoesNotContain(AssetManagement.Client.Modules.Security.NavRegistry.Groups,
                g => string.Equals(g.Key, "policies", StringComparison.OrdinalIgnoreCase)
                  || g.Label.Contains("Policies", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(AssetManagement.Client.Modules.Security.NavRegistry.All,
                e => string.Equals(e.Route, "policies", StringComparison.OrdinalIgnoreCase));
            Assert.Null(AssetManagement.Client.Modules.Security.NavRegistry.EntryForPath("help"));

            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
            var sidebar = File.ReadAllText(Path.Combine(repoRoot, "AssetManagement", "Client", "Shared", "Sidebar.razor"));
            var header = File.ReadAllText(Path.Combine(repoRoot, "AssetManagement", "Client", "Shared", "Header.razor"));

            Assert.DoesNotContain("Help &amp; Support", sidebar);
            Assert.DoesNotContain("Help & Support", sidebar);
            Assert.Contains("href=\"help\"", sidebar);
            Assert.Contains("title=\"Support &amp; Policies\"", sidebar);
            Assert.Contains("<span class=\"lbl\">Support &amp; Policies</span>", sidebar);
            Assert.Contains("/assets/img/nav3d/help.svg", sidebar);

            Assert.DoesNotContain("Help &amp; Support", header);
            Assert.DoesNotContain("Help & Support", header);
            Assert.Contains("Support & Policies", header);
        }

        [Fact]
        public void HelpPage_PreservesOldRouteAndSupportContent_AndSupportsPoliciesDeepLinkTab()
        {
            var helpType = typeof(AssetManagement.Client.Pages.Help);
            var route = Assert.Single(helpType.GetCustomAttributes(typeof(Microsoft.AspNetCore.Components.RouteAttribute), inherit: false))
                as Microsoft.AspNetCore.Components.RouteAttribute;
            Assert.Equal("/help", route?.Template);
            Assert.NotEmpty(helpType.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true));

            var tabProp = helpType.GetProperty(nameof(AssetManagement.Client.Pages.Help.Tab));
            Assert.NotNull(tabProp);
            var queryAttr = Assert.Single(tabProp!.GetCustomAttributes(typeof(Microsoft.AspNetCore.Components.SupplyParameterFromQueryAttribute), inherit: false))
                as Microsoft.AspNetCore.Components.SupplyParameterFromQueryAttribute;
            Assert.Equal("tab", queryAttr?.Name);

            Assert.False(AssetManagement.Client.Pages.Help.IsPoliciesTabSelected(null));
            Assert.False(AssetManagement.Client.Pages.Help.IsPoliciesTabSelected("support"));
            Assert.True(AssetManagement.Client.Pages.Help.IsPoliciesTabSelected("policies"));
            Assert.True(AssetManagement.Client.Pages.Help.IsPoliciesTabSelected(" Policies "));

            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
            var helpRazor = File.ReadAllText(Path.Combine(repoRoot, "AssetManagement", "Client", "Pages", "Help.razor"));
            Assert.Contains("Support & Policies", helpRazor);
            Assert.DoesNotContain("Help &amp; Support", helpRazor);
            Assert.DoesNotContain("Help & Support", helpRazor);
            Assert.Contains("<PoliciesTabContent />", helpRazor);
            Assert.Contains("<h4>Application Guide</h4>", helpRazor);
            Assert.Contains("Modules</div>", helpRazor);
            Assert.Contains("Integrations &amp; Mobile</div>", helpRazor);
            Assert.Contains("Still need help?", helpRazor);
        }

        [Fact]
        public void AnonymousRequests_ToPolicyEndpoints_AreRejected_WithNoAllowAnonymous()
        {
            var ctrlType = typeof(PoliciesController);
            Assert.Empty(ctrlType.GetCustomAttributes(typeof(AllowAnonymousAttribute), inherit: true));
            foreach (var action in new[] { nameof(PoliciesController.List), nameof(PoliciesController.OpenFile) })
            {
                var method = ctrlType.GetMethod(action)!;
                Assert.Empty(method.GetCustomAttributes(typeof(AllowAnonymousAttribute), inherit: true));
            }
        }

        private sealed class FakeWebHostEnvironment : IWebHostEnvironment
        {
            public FakeWebHostEnvironment(string root)
            {
                ContentRootPath = root;
                WebRootPath = Path.Combine(root, "wwwroot");
                ContentRootFileProvider = new NullFileProvider();
                WebRootFileProvider = new NullFileProvider();
            }

            public string ApplicationName { get; set; } = "AssetManagement.Server";
            public IFileProvider ContentRootFileProvider { get; set; }
            public string ContentRootPath { get; set; }
            public string EnvironmentName { get; set; } = "Development";
            public IFileProvider WebRootFileProvider { get; set; }
            public string WebRootPath { get; set; }
        }
    }
}
