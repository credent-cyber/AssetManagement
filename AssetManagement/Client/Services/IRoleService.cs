using AssetManagement.Dto.RBAC;
using System.Collections.Generic;
using System.Threading.Tasks;

public interface IRoleService
{
    Task<List<RoleViewModel>> GetRoles();

    // CreateRole, DeleteRole and AssignPermission are gone with the api/Authorize endpoints they
    // called. Roles and their grants are administered through RoleGrantClient (api/RoleGrants),
    // which is what the role editor uses and which carries the lockout guards.
}
