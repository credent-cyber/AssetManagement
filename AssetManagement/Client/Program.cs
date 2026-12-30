using AssetManagement.Client;
using AssetManagement.Client.Client;
using AssetManagement.Client.Services.Contracts;
using AssetManagement.Client.Services.Implementations;
using Microsoft.AspNetCore.Components.Authorization;
using AssetManagement.Client.States;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Serilog;
using Blazored.LocalStorage;
using Havit.Blazor.Components.Web;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var config = (IConfiguration)builder.Configuration;
builder.Services.AddLogging((builder) =>
{
    Serilog.Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(config)
    .CreateLogger();
    builder.AddSerilog();
});
builder.Services.AddOptions();
builder.Services.AddAuthorizationCore();
builder.Services.AddScoped<IdentityAuthenticationStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(s => s.GetRequiredService<IdentityAuthenticationStateProvider>());
builder.Services.AddScoped<IAuthorizeApi, AuthorizeApi>();
builder.Services.AddScoped<IRoleService, RoleService>();
builder.Services.AddScoped<AssetManagement.Client.Services.BreadcrumbService>();
builder.Services.AddScoped<AssetManagement.Client.Services.CompanySelectionService>();

builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddHttpClient<AppClient>(client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));

// Feature modules. Each owns its own typed client rather than extending AppClient —
// see docs/Module-Convention.md.
builder.Services.AddHttpClient<AssetManagement.Client.Modules.Announcements.AnnouncementClient>(
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));

// Permission grants for the current user, plus the role editor. Registered by hand rather than
// with AddHttpClient<TClient>, which registers the typed client as *transient*: the sidebar, the
// header and every RequirePermission would each hold their own cache, so one fetch per component
// instead of one per session, and Invalidate() on sign-out would clear exactly one of them. The
// named client keeps the HttpClient configuration; the scoped registration is what makes the
// cache shared for the life of the session, as everything reading it assumes.
const string roleGrantsClientName = nameof(AssetManagement.Client.Modules.Security.RoleGrantClient);
builder.Services.AddHttpClient(roleGrantsClientName,
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));
builder.Services.AddScoped(sp => new AssetManagement.Client.Modules.Security.RoleGrantClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient(roleGrantsClientName),
    sp.GetRequiredService<ILogger<AssetManagement.Client.Modules.Security.RoleGrantClient>>()));

builder.Services.AddHttpClient<AssetManagement.Client.Modules.Leave.LeaveClient>(
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));

builder.Services.AddHttpClient<AssetManagement.Client.Modules.Audit.AuditLogClient>(
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));

builder.Services.AddHttpClient<AssetManagement.Client.Modules.Attendance.AttendanceClient>(
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));

builder.Services.AddHttpClient<AssetManagement.Client.Modules.Payroll.PayrollClient>(
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));

builder.Services.AddHttpClient<AssetManagement.Client.Modules.Security.DirectoryClient>(
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));
builder.Services.AddHttpClient<AssetManagement.Client.Modules.SupportTickets.SupportTicketClient>(
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));
builder.Services.AddHttpClient<AssetManagement.Client.Modules.Exit.ExitClient>(
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));
builder.Services.AddHttpClient<AssetManagement.Client.Modules.Policies.PolicyClient>(
    client => client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress));
builder.Services.AddHxServices();
builder.Services.AddBlazoredLocalStorage();

await builder.Build().RunAsync();
