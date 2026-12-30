using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto;
using AssetManagement.Repositories;
using AssetManagement.Server;
using AssetManagement.Server.EmailService;
using AssetManagement.Server.Intrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Serilog;
using System.Configuration;
using Microsoft.OpenApi.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service;
using AssetManagement.Server.Service.ExternalApi;
using Microsoft.AspNetCore.Authentication.MicrosoftAccount;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// WebApplication.CreateBuilder already layers appsettings.json, appsettings.{Environment}.json,
// user secrets, environment variables and the command line — in that order, last one wins.
//
// The json files used to be re-added here, *after* the environment provider, which put them last
// and meant every environment variable was silently overridden by the committed file. That is why
// setting ExternalApi__Jwt__Key on a host had no effect and the CHANGE_ME placeholder stayed in
// force. Re-asserting the environment provider last restores the intended precedence, so a secret
// supplied by the deployment always beats anything checked in.
builder.Configuration.AddEnvironmentVariables();

var config = builder.Configuration;

// Secrets must come from the environment, not the repository. Refuse to start rather than run
// with a signing key an attacker can read out of source control: the external JWT is the only
// thing binding a token to a user, so a known key means anyone can mint any identity.
var externalJwtKey = config["ExternalApi:Jwt:Key"];
if (string.IsNullOrWhiteSpace(externalJwtKey)
    || externalJwtKey.StartsWith("CHANGE_ME", StringComparison.OrdinalIgnoreCase)
    || externalJwtKey.Length < 32)
{
    throw new InvalidOperationException(
        "ExternalApi:Jwt:Key is missing, still the CHANGE_ME placeholder, or shorter than 32 " +
        "characters. Set ExternalApi__Jwt__Key in the environment to a long random secret. " +
        "Refusing to start: with a guessable key, any caller can forge a token for any user.");
}

// Configure Serilog
builder.Services.AddLogging((builder) =>
{
    Serilog.Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(config)
    .CreateLogger();
    builder.AddSerilog();
});


// Configure CORS to allow multiple domains
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>();
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowSpecificOrigins", policyBuilder =>
        policyBuilder.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowCredentials()
            .AllowAnyMethod());
});

// Add controllers with OData and NewtonsoftJson support
builder.Services.AddControllers()
    .AddODataControllers()
    .AddNewtonsoftJson();

// Add background service options
builder.Services.Configure<BackgroundServiceOptions>(config.GetSection("BackgroundService"));

// Add hosted service
builder.Services.AddHostedService<TimedHostedService>();

// Add HttpContextAccessor
builder.Services.AddHttpContextAccessor();

// Configure database connections
var useSqlLite = builder.Configuration.GetValue<bool>("UseSqlLite");
var sqlLiteAssetAuthConn = builder.Configuration.GetValue<string>("SqlLiteAuthConnectionString");
var sqlLiteAssetConn = builder.Configuration.GetValue<string>("SqlLiteAssetConnectionString");

var conStringAuth = builder.Configuration.GetValue<string>("ConnectionStrings:MySqlAuthDbConnection");
var conString = builder.Configuration.GetValue<string>("ConnectionStrings:MySqlConnection");

// The audit log watches every save on both databases (Server/Modules/Audit). The interceptors are
// singletons that find the request's AuditTrail themselves.
builder.Services.AddScoped<AssetManagement.Server.Modules.Audit.AuditTrail>();
builder.Services.AddSingleton<AssetManagement.Server.Modules.Audit.AuditSaveChangesInterceptor>();
builder.Services.AddSingleton<AssetManagement.Server.Modules.Audit.AuditTransactionInterceptor>();
static Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] AuditInterceptors(IServiceProvider sp) => new Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[]
{
    sp.GetRequiredService<AssetManagement.Server.Modules.Audit.AuditSaveChangesInterceptor>(),
    sp.GetRequiredService<AssetManagement.Server.Modules.Audit.AuditTransactionInterceptor>(),
};

if (useSqlLite)
{
    var sqlitePragmas = new AssetManagement.Server.Infrastructure.SqlitePragmaInterceptor();

    builder.Services.AddDbContext<AuthDbContext>((sp, options) =>
        options.UseSqlite(sqlLiteAssetAuthConn)
               .AddInterceptors(sqlitePragmas)
               .AddInterceptors(AuditInterceptors(sp))
               .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));

    builder.Services.AddDbContext<AppDbContext>((sp, options) =>
       options.UseSqlite(sqlLiteAssetConn)
              .AddInterceptors(sqlitePragmas)
              .AddInterceptors(AuditInterceptors(sp))
              .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));
}
else
{
    // EF migrations are provider-specific. The set in AssetManagement.DataContext was scaffolded
    // against SQLite — "INTEGER"/"TEXT" columns plus Sqlite:Autoincrement — and cannot be replayed
    // on MySQL, so the MySQL migrations live in their own assembly. A DbContext can only carry one
    // model snapshot per assembly, which is why this is a separate project rather than a folder.
    const string mySqlMigrationsAssembly = "AssetManagement.DataContext.MySqlMigrations";

    // ServerVersion.AutoDetect opens a connection just to read the server's version — on every
    // startup, and again for every design-time `dotnet ef` command. That makes booting depend on
    // MySQL already accepting connections, which on a shared host is a restart-order race, and it
    // makes migrations impossible to scaffold without a live server. Pin it in config and keep
    // probing only as the fallback for hosts that have not set it.
    var configuredServerVersion = builder.Configuration.GetValue<string>("MySql:ServerVersion");
    ServerVersion ResolveServerVersion(string cs) =>
        string.IsNullOrWhiteSpace(configuredServerVersion)
            ? ServerVersion.AutoDetect(cs)
            : new MySqlServerVersion(Version.Parse(configuredServerVersion));

    builder.Services.AddDbContext<AuthDbContext>((sp, options) =>
    {
        options.UseMySql(conStringAuth, ResolveServerVersion(conStringAuth),
                   mySql => mySql.MigrationsAssembly(mySqlMigrationsAssembly))
               .AddInterceptors(AuditInterceptors(sp))
               .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
    });
    builder.Services.AddDbContext<AppDbContext>((sp, options) =>
    {
        options.UseMySql(conString, ResolveServerVersion(conString),
                   mySql => mySql.MigrationsAssembly(mySqlMigrationsAssembly))
               .AddInterceptors(AuditInterceptors(sp))
               .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
    });
}

// Add Identity
builder.Services.AddIdentity<ApplicationUser, ApplicationRole>()
    .AddEntityFrameworkStores<AuthDbContext>()
    .AddDefaultTokenProviders();

// Microsoft SSO policy (auto-provision, default role, domain allow-list) — read by
// ExternalLoginService. The ClientId/ClientSecret/TenantId below feed the OAuth handler itself.
//
// Reuse the credentials already in config: an SSO-specific app under Authentication:Microsoft if
// present, otherwise the existing AzureAD app. TenantId is not part of the Microsoft section, so it
// always falls back to AzureAD:TenantId — one tenant, configured once. Empty ClientId = SSO off.
string? SsoValue(string key) =>
    config[$"Authentication:Microsoft:{key}"] is { Length: > 0 } v ? v : config[$"AzureAD:{key}"];
var ssoClientId = SsoValue("ClientId");
var ssoClientSecret = SsoValue("ClientSecret");
var ssoTenantId = SsoValue("TenantId");

// Startup diagnostics for Microsoft SSO and database connection keys (key names only, never values)
if (!string.IsNullOrWhiteSpace(ssoClientId) && !string.IsNullOrWhiteSpace(ssoClientSecret))
{
    Serilog.Log.Information("[Startup Config] Microsoft SSO is enabled. Required keys present: ClientId, ClientSecret{TenantInfo}.",
        string.IsNullOrWhiteSpace(ssoTenantId) ? "" : ", TenantId");
}
else
{
    var missingSsoKeys = new List<string>();
    if (string.IsNullOrWhiteSpace(ssoClientId)) missingSsoKeys.Add("Authentication:Microsoft:ClientId / AzureAD:ClientId");
    if (string.IsNullOrWhiteSpace(ssoClientSecret)) missingSsoKeys.Add("Authentication:Microsoft:ClientSecret / AzureAD:ClientSecret");
    Serilog.Log.Warning("[Startup Warning] Microsoft SSO is NOT configured. Missing or empty key(s): {MissingKeys}. Web Microsoft sign-in button will be hidden or token exchange will fail.",
        string.Join(", ", missingSsoKeys));
}

var isSqlite = config.GetValue<bool>("UseSqlLite");
if (!isSqlite)
{
    var mySqlApp = config.GetConnectionString("MySqlConnection");
    var mySqlAuth = config.GetConnectionString("MySqlAuthDbConnection");
    var missingDbKeys = new List<string>();
    if (string.IsNullOrWhiteSpace(mySqlApp) || mySqlApp.Contains("CHANGE_ME", StringComparison.OrdinalIgnoreCase))
        missingDbKeys.Add("ConnectionStrings:MySqlConnection");
    if (string.IsNullOrWhiteSpace(mySqlAuth) || mySqlAuth.Contains("CHANGE_ME", StringComparison.OrdinalIgnoreCase))
        missingDbKeys.Add("ConnectionStrings:MySqlAuthDbConnection");

    if (missingDbKeys.Count > 0)
    {
        Serilog.Log.Error("[Startup Error] Production MySQL connection setting(s) missing or containing placeholder: {MissingKeys}. Verify /etc/credent/credenthr.env.",
            string.Join(", ", missingDbKeys));
    }
    else
    {
        Serilog.Log.Information("[Startup Config] Production MySQL connection keys present: ConnectionStrings:MySqlConnection, ConnectionStrings:MySqlAuthDbConnection.");
    }
}

builder.Services.Configure<AssetManagement.Server.Auth.ExternalAuthOptions>(
    config.GetSection(AssetManagement.Server.Auth.ExternalAuthOptions.Section));
// Backfill the resolved credentials so IsConfigured (and the login button) see the fallback too.
builder.Services.PostConfigure<AssetManagement.Server.Auth.ExternalAuthOptions>(o =>
{
    o.ClientId = ssoClientId;
    o.ClientSecret = ssoClientSecret;
    o.TenantId = ssoTenantId;
});
builder.Services.AddScoped<AssetManagement.Server.Auth.IExternalLoginService,
    AssetManagement.Server.Auth.ExternalLoginService>();
// Validates mobile-supplied Microsoft id tokens. Singleton so the tenant's signing keys are fetched
// once and cached (with automatic refresh) rather than per request.
builder.Services.AddSingleton<AssetManagement.Server.Auth.MicrosoftTokenValidator>();

// Add Microsoft authentication for SSO
// Also register a SEPARATE, NON-DEFAULT JWT bearer scheme ("ExternalJwt") used
// exclusively by the external (partner/mobile) public API. The internal web app
// keeps its cookie scheme untouched — this scheme never becomes the default.
// Azure app registration: add the redirect URI  https://<host>/signin-microsoft
// (the AddMicrosoftAccount default callback path).
var authBuilder = builder.Services.AddAuthentication();

// Only register the Microsoft handler when it is actually configured.
//
// RemoteAuthenticationOptions.Validate rejects an empty ClientId or ClientSecret, and it runs the
// first time the handler is initialised — which is on the first request through
// AuthenticationMiddleware, not at startup. Registering it with blanks therefore turns every page
// into a 500 with a stack trace that names options validation rather than the missing secret.
//
// That was survivable only while the secret sat in appsettings.json. Now that it comes from the
// environment, "SSO not configured" is an ordinary state — a developer machine, a fresh server
// before its environment file is written — and it has to degrade to the sign-in button being
// hidden (AuthorizeController.SsoEnabled already reports this) rather than to the site being down.
if (!string.IsNullOrWhiteSpace(ssoClientId) && !string.IsNullOrWhiteSpace(ssoClientSecret))
{
    authBuilder.AddMicrosoftAccount(options =>
    {
        options.ClientId = ssoClientId;
        options.ClientSecret = ssoClientSecret;
        options.SaveTokens = true;

        // Point at the specific tenant when we have one, so a single-tenant app registration works.
        // Without this the handler uses the multi-tenant /common endpoint, which a single-tenant app
        // rejects (AADSTS50194). Falls back to /common only if no tenant is configured anywhere.
        if (!string.IsNullOrWhiteSpace(ssoTenantId))
        {
            options.AuthorizationEndpoint = $"https://login.microsoftonline.com/{ssoTenantId}/oauth2/v2.0/authorize";
            options.TokenEndpoint = $"https://login.microsoftonline.com/{ssoTenantId}/oauth2/v2.0/token";
        }

        options.Events.OnRemoteFailure = context =>
        {
            var traceId = System.Diagnostics.Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
            var ex = context.Failure;
            var (category, safeDetail) = AssetManagement.Server.Auth.ExternalAuthFailureHandler.Categorize(ex);

            var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>();
            logger.LogError(ex, "Microsoft SSO remote failure [TraceId={TraceId}]: {Category}. Detail: {SafeDetail}",
                traceId, category, safeDetail);

            var targetUrl = $"/SignInFailed?category={Uri.EscapeDataString(category)}&traceId={Uri.EscapeDataString(traceId)}";
            context.Response.Redirect(targetUrl);
            context.HandleResponse();
            return Task.CompletedTask;
        };
    });
}

authBuilder
    .AddJwtBearer(ExternalApiConstants.JwtScheme, options =>
    {
        var jwtKey = config["ExternalApi:Jwt:Key"] ?? string.Empty;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = config["ExternalApi:Jwt:Issuer"] ?? "AssetManagement",
            ValidateAudience = true,
            ValidAudience = config["ExternalApi:Jwt:Audience"] ?? "AssetManagement.External",
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        };
        // A valid signature is not enough: the account behind the token may have been deactivated
        // or had its roles changed since sign-in. See JwtSessionValidator.
        options.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
        {
            OnTokenValidated = ctx => ctx.HttpContext.RequestServices.GetRequiredService<JwtSessionValidator>().ValidateAsync(ctx)
        };
    });

// External public-API services (isolated from internal app auth).
builder.Services.AddScoped<JwtTokenService>();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<JwtSessionValidator>();
builder.Services.AddScoped<ApiKeyService>();
builder.Services.AddScoped<RefreshTokenService>();
builder.Services.AddScoped<ExternalProfileService>();
builder.Services.AddSingleton<DocumentTicketStore>();

// Integration services: central Graph config (DB-first, appsettings fallback) +
// SharePoint-backed leave management. All Graph consumers resolve creds from here.
builder.Services.AddScoped<AssetManagement.Server.Service.Integration.GraphConfigService>();
builder.Services.AddScoped<AssetManagement.Server.Service.Integration.LeaveManagementService>();
builder.Services.AddScoped<AssetManagement.Server.Service.Integration.GraphDirectoryService>();
builder.Services.AddScoped<AssetManagement.Server.Service.Integration.GraphChatService>();

// Feature modules. Each owns its own data access under Server/Modules/<Name>; see
// docs/Module-Convention.md.
builder.Services.AddScoped<AssetManagement.Server.Modules.Announcements.AnnouncementService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Announcements.AnnouncementAttachmentService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Announcements.GreetingContentService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Announcements.IAnnouncementNotifier,
    AssetManagement.Server.Modules.Announcements.AnnouncementNotifier>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Leave.HolidayService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Leave.CompOffService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Leave.LeaveService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Leave.LeaveCalendarService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Leave.LeaveAttachmentService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Leave.ILeaveNotifier,
    AssetManagement.Server.Modules.Leave.LeaveNotifier>();
builder.Services.AddSingleton<AssetManagement.Server.Modules.Attendance.AttendanceClock>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Attendance.AttendancePhotoService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Events.EventPhotoService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Attendance.IAttendanceNotifier,
    AssetManagement.Server.Modules.Attendance.AttendanceNotifier>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Attendance.AttendanceService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Payroll.PayrollConfigService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Payroll.PayrollService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Attendance.AttendanceReminderService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Attendance.AttendanceCorrectionEscalationService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Attendance.MoodService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Performance.PerformanceService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Attendance.LeadershipInsightsService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.SupportTickets.SupportTicketService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.SupportTickets.SupportTicketAttachmentService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Exit.IExitNotifier,
    AssetManagement.Server.Modules.Exit.ExitNotifier>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Exit.IExitService,
    AssetManagement.Server.Modules.Exit.ExitService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Policies.PolicyStorageService>();
builder.Services.AddScoped<AssetManagement.Server.Modules.Policies.PolicyService>();
// WhatsApp gateway sender (WAHA sendText) — typed client so it gets a pooled HttpMessageHandler.
builder.Services.AddHttpClient<
    AssetManagement.Server.Service.Integration.IWhatsAppSender,
    AssetManagement.Server.Service.Integration.WahaWhatsAppSender>();
builder.Services.AddHttpClient<AssetManagement.Server.Service.Integration.PushNotificationService>();

// Reused by every module that answers "me as an employee" or scopes rows to a viewer.
builder.Services.AddScoped<AssetManagement.Server.Security.CurrentEmployeeAccessor>();
builder.Services.AddScoped<AssetManagement.Server.Security.SelfServiceStamp>();
// Resolves the Employee.ManagerId reporting tree behind PermissionScope.Team.
builder.Services.AddScoped<AssetManagement.Server.Security.EmployeeHierarchy>();
// Reads, repairs and writes reporting lines — the app's ManagerId and SharePoint's column together.
builder.Services.AddScoped<AssetManagement.Server.Security.ReportingLineService>();

// Deny by default. An endpoint that declares no authorization now requires a login instead of
// being silently public — the omission that left file upload and most of the onboarding API open
// to anyone. Anything genuinely public must say so with [AllowAnonymous]; the partner API says so
// with [ApiKey], which authorizes the calling machine rather than a user.
// AuthorizationMatrixTests enforces that every endpoint states its intent.
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

// Permission-based authorization. [RequiresPermission("attendance.approve", Scope.Team)] resolves
// through a policy built on demand — see Security/PermissionPolicy.cs. Roles are bundles of
// grants that an administrator edits at runtime; the permission names themselves live in code
// because code is what checks them.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionHandler>();
builder.Services.AddScoped<PermissionResolver>();
builder.Services.AddScoped<RoleGrantService>();
// The row half of the same model: turns a granted scope into the employees it reaches, so an
// endpoint filters its data by the caller's scope instead of only checking they hold something.
builder.Services.AddScoped<AssetManagement.Server.Security.ScopedQuery>();

// Signs URLs for files in the private wwwroot zones. Singleton: it only wraps the Data
// Protection provider, whose key ring lives in shared/ and so outlives a release — a
// signature minted by one release still validates under the next.
builder.Services.AddSingleton<AssetManagement.Server.Security.PrivateFileUrl>();

// Configure Identity options
builder.Services.Configure<IdentityOptions>(options =>
{
    // Password settings
    options.Password.RequireDigit = true;
    options.Password.RequiredLength = 6;
    options.Password.RequireNonAlphanumeric = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireLowercase = false;

    // Lockout settings
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(30);
    options.Lockout.MaxFailedAccessAttempts = 10;
    options.Lockout.AllowedForNewUsers = true;

    // User settings
    options.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 -._@+";
    options.User.RequireUniqueEmail = true;
});

// How often a signed-in session is re-checked against the database. Each check rebuilds the cookie's
// principal from the user's current roles, and PermissionResolver reads roles from that principal —
// so this is how long a role change or a deactivation takes to reach someone already signed in.
// Identity's default is 30 minutes: an administrator moved someone into a role, the user was still
// refused, and a deactivated account kept working. One indexed lookup per user per minute.
builder.Services.Configure<SecurityStampValidatorOptions>(options =>
    options.ValidationInterval = TimeSpan.FromMinutes(1));

// Configure application cookie
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always; // <-- important for HTTPS
    options.Cookie.SameSite = SameSiteMode.None;
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = 401;
        return Task.CompletedTask;
    };
    // The same treatment for authorization failures. Without it a role check that fails redirects
    // to an access-denied page, so an API caller sees a 302 to HTML instead of a 403 and cannot
    // tell "you may not do this" from anything else.
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = 403;
        return Task.CompletedTask;
    };
});

// Add logging
builder.Services.AddLogging();
builder.Services.AddScoped<BaseRepository>();
builder.Services.AddScoped<IAppRepository, AppRepository>();
builder.Services.AddScoped<IDataRepository, DataRepository>();
builder.Services.AddScoped<IEmployeeRepository, EmployeeRepository>();
builder.Services.AddScoped<IEmployeeOnboardingRepository, EmployeeOnboardingRepository>();
builder.Services.AddScoped<ICompanyRepository, CompanyRepository>();
builder.Services.AddScoped<IAssetRepository, AssetRepository>();
builder.Services.AddScoped<IAllocationRepository, AllocationRepository>();
builder.Services.AddScoped<IReportRepository, ReportRepository>();
builder.Services.AddScoped<ICertificateRepository, CertificateRepository>();
builder.Services.AddScoped<ILetterRepository, LetterRepository>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, AssetManagement.Server.Hubs.EmailBasedUserIdProvider>();

builder.Services.AddSingleton(builder.Configuration.GetSection("MailSettings").Get<MailSettings>());
builder.Services.AddScoped<IMailService, MailService>();
builder.Services.AddScoped<SharePointService>();
builder.Services.AddScoped<OnboardingConfirmation>();
builder.Services.AddScoped<ReferenceMailScheduler>();
builder.Services.AddHostedService<ReferenceMailBackgroundService>();
builder.Services.AddHostedService<AssetManagement.Server.Service.GraphSubscriptionBackgroundService>();
builder.Services.AddHostedService<AssetManagement.Server.Modules.Attendance.AttendanceReminderBackgroundService>();
builder.Services.AddHostedService<AssetManagement.Server.Modules.Attendance.AttendanceCorrectionEscalationWorker>();
builder.Services.AddHostedService<AssetManagement.Server.Modules.Exit.ExitReminderBackgroundService>();
// Add controllers and Razor Pages
builder.Services.AddControllers();
builder.Services.AddRazorPages();

// this section is for swagger
builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Asset Management API",
        Version = "v1",
        Description = "Asset Management Backend API"
    });

    options.CustomSchemaIds(type => type.FullName!.Replace("+", "."));
});

// Add logging
builder.Logging.AddDebug();
builder.Logging.AddConsole();

// Data Protection keyring. With no explicit path ASP.NET writes it inside the application
// directory, which under the release-per-deploy layout is a new directory every deploy — so every
// auth cookie and antiforgery token issued by the previous release becomes unreadable and everyone
// is logged out. The systemd sandbox also mounts that directory read-only, so key generation would
// fail outright. Point it at the shared tree, which survives deploys and is writable.
//
// Unset (developer machines) keeps the framework default, so local runs are unaffected.
var keyPath = builder.Configuration["DataProtection:KeyPath"];
if (!string.IsNullOrWhiteSpace(keyPath))
{
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(keyPath))
        // Must differ per application: two apps sharing a name and a key path would accept each
        // other's authentication cookies.
        .SetApplicationName(builder.Configuration["DataProtection:ApplicationName"] ?? "credenthr");
}

var app = builder.Build();
var logger = app.Services.GetRequiredService<ILogger<Program>>();

var scopeFactory = app.Services.GetRequiredService<IServiceScopeFactory>();
using (var scope = scopeFactory.CreateScope())
{
    var services = scope.ServiceProvider;

    var authDb = services.GetRequiredService<AuthDbContext>();
    DatabaseProvisioner.Provision(authDb, "AspNetUsers", logger);
    await RolePermissionSeeder.SeedAsync(authDb, logger);
    // Starter roles (Employee / Manager / HR / Asset Manager / Admin) so a fresh deployment has
    // something to assign. Create-only: an existing role is never touched. Runs before the
    // full-access top-up so a newly seeded Admin picks up the whole catalogue in the same startup.
    await SystemRoleSeeder.SeedAsync(
        services.GetRequiredService<RoleManager<ApplicationRole>>(), authDb, logger);
    await RolePermissionSeeder.EnsureFullAccessGrantsAsync(authDb, logger);

    var appDb = services.GetRequiredService<AppDbContext>();
    DatabaseProvisioner.Provision(appDb, "Employee", logger);
    await RolePermissionSeeder.EnsurePoliciesManageUpgradeAsync(authDb, appDb, logger);
    DatabaseProvisioner.SeedAppSettings(appDb, logger);
    await ReportingLineBackfill.RunAsync(appDb, logger);
    await ReportingLineBackfill.ApplyKnownLegacyManagerCorrectionsAsync(appDb, logger);
    await AssetManagement.Server.Modules.Leave.LeaveDefaultsSeeder.SeedAsync(appDb, logger);
    var holidays = services.GetRequiredService<AssetManagement.Server.Modules.Leave.HolidayService>();
    await AssetManagement.Server.Modules.Leave.CompOffBackfill.RunAsync(appDb, holidays, logger);
    await AssetManagement.Server.Service.ExternalApi.ApiKeySeeder.SeedAsync(appDb, config, logger);
}
// Configure the HTTP request pipeline.
//if (app.Environment.IsDevelopment())
//{
//    app.UseWebAssemblyDebugging();
//}
//else
//{
//    app.UseExceptionHandler("/Error");
//    app.UseHsts();
//}
// Behind nginx/Apache, TLS is terminated at the proxy and the request reaches Kestrel over plain
// HTTP. Without this the app sees http://, UseHttpsRedirection issues a 301 to https://, the proxy
// forwards the retry over HTTP again, and the browser stops at ERR_TOO_MANY_REDIRECTS. It also
// makes every client address in the logs 127.0.0.1, which quietly breaks rate limiting and audit.
//
// Must run before UseHsts, UseHttpsRedirection and UseAuthentication — anything that inspects the
// request scheme has to see the corrected one.
var forwarded = new ForwardedHeadersOptions
{

    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
// The proxy runs on this host. Clearing the defaults and trusting only loopback stops a client
// spoofing X-Forwarded-For to forge its own source address.
forwarded.KnownNetworks.Clear();
forwarded.KnownProxies.Clear();
forwarded.KnownProxies.Add(System.Net.IPAddress.Loopback);
forwarded.KnownProxies.Add(System.Net.IPAddress.IPv6Loopback);
app.UseForwardedHeaders(forwarded);


// with swagger
if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();

    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}


app.UseBlazorFrameworkFiles();

// Uploads live under wwwroot, so UseStaticFiles would hand out every Aadhaar card, offer letter
// and relieving certificate to anyone who asked. This guard has to sit in front of it — and it
// authenticates the request itself, because UseAuthentication below has not run yet.
app.UsePrivateZoneGuard();
var staticFileOptions = new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        if (ctx.File.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers.Append("Cache-Control", "no-cache, no-store, must-revalidate");
            ctx.Context.Response.Headers.Append("Pragma", "no-cache");
            ctx.Context.Response.Headers.Append("Expires", "0");
        }
    }
};
app.UseStaticFiles(staticFileOptions);
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
app.UseRouting();
app.UseCors("AllowSpecificOrigins");

// Ensure all HTML responses (including SPA fallback index.html) are not cached by browsers
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        if (context.Response.ContentType != null &&
            context.Response.ContentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Headers.Append("Cache-Control", "no-cache, no-store, must-revalidate");
            context.Response.Headers.Append("Pragma", "no-cache");
            context.Response.Headers.Append("Expires", "0");
        }
        return Task.CompletedTask;
    });
    await next();
});

app.UseAuthentication();
app.UseAuthorization();
// After authorization so every save it records knows who made it; it writes once the request ends.
AssetManagement.Server.Modules.Audit.AuditTrailMiddleware.UseAuditTrail(app);

// The fallback policy above applies to every endpoint that declares nothing of its own, which
// includes these. They must opt out explicitly or the app locks itself out: the SPA host page
// carries the login screen, so requiring a login to fetch it means nobody can ever sign in.
app.MapRazorPages().AllowAnonymous();          // /Error
app.MapControllers();

// Left anonymous to preserve existing behaviour: the anonymous key-gated pages render the shared
// Header, whose hubConnection.StartAsync() is not guarded, so gating this would throw on those
// pages. The hub broadcasts every notification to all connected clients — worth closing when
// notifications are reworked, but that is a behaviour change, not a default-policy fix.
app.MapHub<AssetManagement.Server.Hubs.NotificationHub>("/notificationHub").AllowAnonymous();
app.MapHub<AssetManagement.Server.Hubs.TeamsChatHub>("/teamsChatHub").AllowAnonymous();

app.MapFallbackToFile("/asset/{*path:nonfile}", "index.html").AllowAnonymous();
app.MapFallbackToFile("index.html").AllowAnonymous();

app.Run();
