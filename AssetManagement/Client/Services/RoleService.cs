using AssetManagement.Dto.RBAC;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;

public class RoleService : IRoleService
{
    private readonly HttpClient _httpClient;

    public RoleService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<List<RoleViewModel>> GetRoles()
    {
        return await _httpClient.GetFromJsonAsync<List<RoleViewModel>>("api/Authorize/GetRoles");
    }

    // CreateRole, DeleteRole and AssignPermission removed along with the api/Authorize endpoints
    // they posted to. None of them had a caller — the role editor goes through RoleGrantClient
    // (api/RoleGrants and api/Roles), which is gated on admin.roles rather than on a role name.
    // AssignPermission in particular set ApplicationRole.HasFullAccess, which the seeder turns
    // into every permission at scope All on the next start; see AuthorizeController for the note.
}
