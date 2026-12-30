using System.Net.Http.Json;
using AssetManagement.Dto.Modules.Exit;
using AssetManagement.Dto.RBAC;

namespace AssetManagement.Client.Modules.Security
{
    public class RoleGrantClient
    {
        private readonly HttpClient _http;
        private readonly ILogger<RoleGrantClient> _logger;

        // In WebAssembly a scoped service lives for the whole session, so the signed-in user's own
        // permissions are fetched once and shared by the sidebar and every page that gates on them
        // — rather than a request per component. Caching the Task also collapses concurrent first
        // callers into a single fetch.
        private Task<Dictionary<string, PermissionScope>>? _mine;
        private Task<TeamExitAccessDto>? _teamExitAccess;

        // The same grants once they have arrived, so a check can be a plain method call. Razor's
        // @if cannot await, and with only an async accessor every consumer had to project the
        // dictionary into a pile of bools in OnInitializedAsync — which is how the sidebar ended up
        // testing for a key's presence and ignoring the scope stored under it.
        private Dictionary<string, PermissionScope> _resolved = new();

        public bool HasReportees { get; private set; }
        public bool IsAdminContext { get; private set; }

        // Permissions whose descriptor says scope is meaningless. "Publish an announcement" is
        // company-wide by nature, so holding it at all is the whole answer and comparing scopes
        // against it would refuse grants that are perfectly valid.
        private static readonly HashSet<string> Unscoped =
            Permissions.All.Where(d => !d.Scoped).Select(d => d.Name).ToHashSet(StringComparer.Ordinal);

        /// <summary>
        /// Raised when grants arrive, or arrive again after <see cref="Invalidate"/>. Components
        /// that gate on <see cref="Has"/> subscribe and re-render, because their first render can
        /// happen before the fetch has completed.
        /// </summary>
        public event Action? PermissionsLoaded;

        public RoleGrantClient(HttpClient http, ILogger<RoleGrantClient> logger)
        {
            _http = http;
            _logger = logger;
        }

        /// <summary>The signed-in user's effective permissions.</summary>
        public Task<Dictionary<string, PermissionScope>> MineAsync(bool refresh = false)
        {
            if (refresh) Invalidate();
            return _mine ??= LoadMineAsync();
        }

        private async Task<Dictionary<string, PermissionScope>> LoadMineAsync()
        {
            try
            {
                var mine = await _http.GetFromJsonAsync<Dictionary<string, PermissionScope>>("api/RoleGrants/mine")
                           ?? new();
                _resolved = mine;
                PermissionsLoaded?.Invoke();
                return mine;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not load permissions for the current user.");
                _mine = null;   // don't cache a failure
                return new();
            }
        }

        /// <summary>
        /// Clears the cache without refetching, which is what sign-out wants — the session is over
        /// and the credentials are about to stop working. Anywhere the user stays signed in and
        /// their grants have merely changed, call <see cref="MineAsync"/> with refresh instead, or
        /// the components that recompute from <see cref="Has"/> sit on an empty dictionary that
        /// nothing refills.
        /// </summary>
        public void Invalidate()
        {
            _mine = null;
            _teamExitAccess = null;
            // Drop the resolved copy too, or Has() keeps answering for the previous user until the
            // next fetch lands.
            _resolved = new();
            HasReportees = false;
            IsAdminContext = false;
        }

        public Task<TeamExitAccessDto> TeamExitAccessAsync(bool refresh = false)
        {
            if (refresh)
            {
                _teamExitAccess = null;
                HasReportees = false;
                IsAdminContext = false;
            }
            return _teamExitAccess ??= LoadTeamExitAccessAsync();
        }

        private async Task<TeamExitAccessDto> LoadTeamExitAccessAsync()
        {
            try
            {
                var access = await _http.GetFromJsonAsync<TeamExitAccessDto>("api/Exit/team-access")
                             ?? new TeamExitAccessDto();
                HasReportees = access.HasReportees;
                IsAdminContext = access.IsAdmin;
                PermissionsLoaded?.Invoke();
                return access;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not load team exit access context.");
                _teamExitAccess = null;
                return new TeamExitAccessDto();
            }
        }

        public async Task EnsureContextAsync(bool refresh = false) =>
            await Task.WhenAll(MineAsync(refresh), TeamExitAccessAsync(refresh));

        /// <summary>The granted scope for <paramref name="permission"/>, or <see cref="PermissionScope.None"/>.</summary>
        public PermissionScope ScopeOf(string permission)
        {
            if (string.IsNullOrEmpty(permission)) return PermissionScope.None;
            if (!_resolved.TryGetValue(permission, out var granted)) return PermissionScope.None;
            if (granted <= PermissionScope.None) return PermissionScope.None;
            return Unscoped.Contains(permission) ? PermissionScope.All : granted;
        }

        /// <summary>
        /// True when the signed-in user can view assets only at Self scope and holds no asset
        /// management or transfer permissions — so the menu and page present them as "My Assets".
        /// </summary>
        public bool IsAssetSelfOnlyView() =>
            Has(Permissions.Assets.View)
            && ScopeOf(Permissions.Assets.View) == PermissionScope.Self
            && !Has(Permissions.Assets.Manage)
            && !Has(Permissions.Assets.Transfer);

        /// <summary>
        /// Menu &amp; page gate for New Allocation (/allocation-config): requires managing allocations
        /// as well as viewing the reference lists (Assets, Employees) that the form loads.
        /// </summary>
        public bool CanOpenAllocationForm() =>
            Has(Permissions.Allocations.Manage)
            && Has(Permissions.Assets.View)
            && Has(Permissions.Employees.View);

        /// <summary>
        /// Gate for Team Exits (/exit/team): true for anyone with at least one direct/indirect reportee,
        /// HR/Exit permissions, or Admin.
        /// </summary>
        public bool CanAccessTeamExits() =>
            HasReportees
            || IsAdminContext
            || Has(Permissions.Exit.View)
            || Has(Permissions.Exit.Manage)
            || Has(Permissions.Employees.Manage);

        public async Task<bool> CanOpenAllocationFormAsync()
        {
            await MineAsync();
            if (CanOpenAllocationForm()) return true;
            _mine = null;
            await MineAsync();
            return CanOpenAllocationForm();
        }

        public async Task<bool> CanAccessTeamExitsAsync()
        {
            await EnsureContextAsync();
            if (CanAccessTeamExits()) return true;
            await EnsureContextAsync(refresh: true);
            return CanAccessTeamExits();
        }

        public async Task<bool> CanOpenEntryAsync(NavEntry entry)
        {
            if (entry.RequiresTeamContext)
                await EnsureContextAsync();
            else
                await MineAsync();

            if (entry.IsAllowedBy(this)) return true;

            if (entry.RequiresTeamContext)
                await EnsureContextAsync(refresh: true);
            else
            {
                _mine = null;
                await MineAsync();
            }

            return entry.IsAllowedBy(this);
        }

        /// <summary>
        /// Whether the user holds <paramref name="permission"/> at <paramref name="atLeast"/> or
        /// wider, answered from the grants already in memory so markup can call it.
        ///
        /// It answers false until <see cref="MineAsync"/> has completed. Await that once during
        /// initialisation, or subscribe to <see cref="PermissionsLoaded"/>, before treating a false
        /// as a refusal rather than "not known yet".
        /// </summary>
        public bool Has(string permission, PermissionScope atLeast = PermissionScope.Self)
        {
            if (string.IsNullOrEmpty(permission)) return false;
            if (!_resolved.TryGetValue(permission, out var granted)) return false;

            // A grant stored at None is a refusal written down, and it has to be read as one before
            // the unscoped short-circuit below — the server's PermissionHandler requires
            // "granted > None" for every permission, scoped or not, and the two must agree.
            if (granted <= PermissionScope.None) return false;

            if (Unscoped.Contains(permission)) return true;

            // Asking for None is asking whether the user has no access, which is not a question a
            // gate should be able to answer yes to.
            return atLeast > PermissionScope.None && granted >= atLeast;
        }

        public async Task<bool> HasAsync(string permission, PermissionScope atLeast = PermissionScope.Self)
        {
            await MineAsync();
            return Has(permission, atLeast);
        }

        /// <summary>
        /// The check a page makes about itself before it loads anything. Like <see cref="HasAsync"/>,
        /// except that a refusal is asked again against a fresh fetch before it is believed.
        ///
        /// Grants are cached for the life of the tab, so without this a permission granted after the
        /// user signed in stays refused until a full reload — the administrator grants it, the user
        /// clicks through, and is told the page is not available to them. A refusal is rare, so the
        /// extra request costs nothing on the pages people are actually allowed to open.
        /// </summary>
        public async Task<bool> CanOpenAsync(string permission, PermissionScope atLeast = PermissionScope.Self)
        {
            if (await HasAsync(permission, atLeast)) return true;

            // Dropping only the pending fetch, not _resolved as Invalidate() does: the user is still
            // signed in, and if the refetch fails the sidebar should keep what it already knew
            // rather than collapse to nothing.
            _mine = null;
            await MineAsync();
            return Has(permission, atLeast);
        }

        /// <summary>The built-in roles' recommended grants, keyed by role name.</summary>
        public async Task<Dictionary<string, List<GrantDto>>> RecommendedAsync() =>
            await _http.GetFromJsonAsync<Dictionary<string, List<GrantDto>>>("api/RoleGrants/recommended") ?? new();

        public async Task<List<PermissionDescriptor>> CatalogueAsync() =>
            await _http.GetFromJsonAsync<List<PermissionDescriptor>>("api/RoleGrants/catalogue") ?? new();

        public async Task<List<RoleGrantsDto>> AllRolesAsync() =>
            await _http.GetFromJsonAsync<List<RoleGrantsDto>>("api/RoleGrants") ?? new();

        /// <returns>null on success, otherwise the server's reason for refusing.</returns>
        public async Task<string?> ReplaceAsync(Guid roleId, List<GrantDto> grants)
        {
            var response = await _http.PutAsJsonAsync($"api/RoleGrants/{roleId}", grants);
            if (response.IsSuccessStatusCode)
            {
                // The caller may have just changed their own access, so refetch rather than only
                // dropping the cache: the sidebar and the header palette recompute from Has() and
                // would otherwise collapse to their permission-free entries — and stay that way,
                // since nothing raises PermissionsLoaded again until a full reload.
                await MineAsync(refresh: true);
                return null;
            }

            var body = await response.Content.ReadAsStringAsync();
            return string.IsNullOrWhiteSpace(body) ? $"The server returned {(int)response.StatusCode}." : body;
        }

        /// <returns>null on success, otherwise the server's reason for refusing.</returns>
        /// <summary>Renames a role. Returns the server's refusal, or null when it worked.</summary>
        public async Task<string?> RenameRoleAsync(Guid roleId, string name)
        {
            var res = await _http.PutAsJsonAsync($"api/RoleGrants/{roleId}/name", new { name });
            return res.IsSuccessStatusCode ? null : await MessageAsync(res);
        }

        /// <summary>Deletes a role. The server refuses protected, held, own and last-admin roles,
        /// and its wording explains which — so it is shown rather than replaced.</summary>
        public async Task<string?> DeleteRoleAsync(Guid roleId)
        {
            var res = await _http.DeleteAsync($"api/RoleGrants/{roleId}");
            return res.IsSuccessStatusCode ? null : await MessageAsync(res);
        }

        private static async Task<string> MessageAsync(HttpResponseMessage res)
        {
            try
            {
                var body = await res.Content.ReadFromJsonAsync<ServerMessage>();
                if (!string.IsNullOrWhiteSpace(body?.Message)) return body!.Message!;
            }
            catch { /* not our shape */ }

            return res.StatusCode == System.Net.HttpStatusCode.Forbidden
                ? "You do not have permission to do that."
                : "That did not work. Please try again.";
        }

        private sealed class ServerMessage
        {
            public bool IsSuccess { get; set; }
            public string? Message { get; set; }
        }

        public async Task<string?> CreateRoleAsync(string name)
        {
            var response = await _http.PostAsJsonAsync("api/Roles", new { Name = name });
            if (response.IsSuccessStatusCode) return null;

            var body = await response.Content.ReadAsStringAsync();
            return string.IsNullOrWhiteSpace(body) ? $"The server returned {(int)response.StatusCode}." : body;
        }
    }
}
