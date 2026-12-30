using AssetManagement.Dto;
using AssetManagement.Dto.Auth;
using AssetManagement.Dto.RBAC;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AssetManagement.Client.Services.Contracts
{
    public interface IAuthorizeApi
    {
        Task Login(LoginParameters loginParameters);
        Task Register(RegisterParameters registerParameters);
        Task Logout();
        Task<UserInfo> GetUserInfo();
        Task<List<UserViewModel>> GetUsers();

        /// <summary>One page of users, searched and sorted by the server.</summary>
        /// <param name="sort">user | email | role | active | sso.</param>
        /// <param name="dir">asc or desc.</param>
        Task<PagedResult<UserViewModel>> GetUsersPaged(int page, int pageSize, string? search = null, string? sort = null, string? dir = null);

        /// <summary>Counts across every account, for the user-management header tiles.</summary>
        Task<UserStatsViewModel> GetUserStats();

        Task UpdateUserRole(UserViewModel userViewModel);
        Task<int> GetUserCount();
        Task<List<RoleViewModel>> GetRoles();

        Task ChangePassword(ResetPassword resetPassword);
        Task UpdateUserDetails(UserDetailsUpdateParameters updateParameters);
        Task RequestPasswordResetByEmail(ResetPasswordByAdmin Parameters);
        Task<(bool, string)> ForgetPassword(ForgetPasswordRequest param);
        Task<bool> ResetPassword(ResetPasswordRequest param);
    }
}
