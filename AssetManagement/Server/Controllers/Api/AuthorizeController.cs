using AssetManagement.Server.Modules.Audit;
using AssetManagement.Server.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.WebUtilities;
using System.Text.Encodings.Web;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Identity.UI.Services;
using System.Linq;
using System.Threading.Tasks;
using System.Security.Claims;
using DocumentFormat.OpenXml.InkML;
using AssetManagement.Server.Controllers.Api.Abstraction;
using AssetManagement.DataContext.Models;
using AssetManagement.DataContext;
using AssetManagement.Dto.Auth;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.Graph;
using Serilog.Core;
using AssetManagement.Server.EmailService;

namespace AssetManagement.Server.Controllers.Api
{
    [Route("api/[controller]/[action]")]
    [ApiController]
    public class AuthorizeController : BaseApiController
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly RoleManager<ApplicationRole> _roleManager;
        private readonly IMailService _emailSender;
        private readonly AuthDbContext _context;
        private readonly AssetManagement.Server.Auth.IExternalLoginService _externalLogin;
        private readonly AssetManagement.Server.Auth.ExternalAuthOptions _externalAuth;
        private readonly PermissionResolver _permissions;

        // Employees live in AppDbContext, identity in AuthDbContext, and email is the only thing
        // joining them — so an action that lets someone edit their own email address has to be
        // able to see the employee side to know what that address would newly point at.
        private readonly AppDbContext _appDb;
        private readonly CurrentEmployeeAccessor _currentEmployee;

        public AuthorizeController(
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            RoleManager<ApplicationRole> roleManager,
            IMailService emailSender,
            AuthDbContext context,
            AssetManagement.Server.Auth.IExternalLoginService externalLogin,
            Microsoft.Extensions.Options.IOptions<AssetManagement.Server.Auth.ExternalAuthOptions> externalAuth,
            PermissionResolver permissions,
            AppDbContext appDb,
            CurrentEmployeeAccessor currentEmployee,
            ILogger<AuthorizeController> logger)
            : base(logger)
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _roleManager = roleManager;
            _emailSender = emailSender;
            _context = context;
            _externalLogin = externalLogin;
            _externalAuth = externalAuth.Value;
            _permissions = permissions;
            _appDb = appDb;
            _currentEmployee = currentEmployee;
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> Login(LoginParameters parameters)
        {
            // One message for "no such account" and "wrong password", because two different
            // messages let an anonymous caller confirm which addresses have accounts. The paths
            // stay separate so the log still records which one fired.
            const string refused = "That email address and password do not match.";

            var user = await _userManager.FindByEmailAsync(parameters.UserEmail);
            if (user == null)
            {
                Logger.LogWarning("Login refused for {Email}: no such account.", parameters.UserEmail);
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, parameters.UserEmail, detail: "No account with this email");
                return BadRequest(refused);
            }

            var signInResult = await _signInManager.CheckPasswordSignInAsync(user, parameters.Password, false);
            if (!signInResult.Succeeded)
            {
                Logger.LogWarning("Login refused for {Email}: wrong password.", parameters.UserEmail);
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, user.UserName ?? parameters.UserEmail, user.Id, "Wrong password");
                return BadRequest(refused);
            }

            // Deliberately after the password check rather than before it. The wording is genuinely
            // useful to the account's owner, and telling them only once they have proved they know
            // the password keeps it from doubling as an account-enumeration oracle.
            if (!user.IsActive)
            {
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, user.UserName ?? parameters.UserEmail, user.Id, "Account deactivated");
                return BadRequest("Your account is deactivated. Login denied.");
            }

            await _signInManager.SignInAsync(user, parameters.RememberMe);
            this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignedIn, user.UserName ?? parameters.UserEmail, user.Id, "Password");

            return Ok();
        }

        /// <summary>Whether Microsoft SSO is configured, so the login page can show or hide the button.</summary>
        [HttpGet]
        [AllowAnonymous]
        public IActionResult SsoEnabled() => Ok(new { microsoft = _externalAuth.IsConfigured });

        /// <summary>Starts the Microsoft OAuth handshake. Full-page redirect, not an API call.</summary>
        [HttpGet]
        [AllowAnonymous]
        public IActionResult MicrosoftLogin(string returnUrl = "/")
        {
            var callback = Url.Action(nameof(MicrosoftResponse), new { returnUrl });
            var properties = _signInManager.ConfigureExternalAuthenticationProperties("Microsoft", callback);
            return Challenge(properties, "Microsoft");
        }

        /// <summary>
        /// Where Microsoft returns after sign-in. Thin: the provisioning and sign-in decisions live in
        /// IExternalLoginService (see there for why). This action only translates the outcome into a
        /// redirect the SPA can act on.
        /// </summary>
        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> MicrosoftResponse(string returnUrl = "/")
        {
            try
            {
                var info = await _signInManager.GetExternalLoginInfoAsync();
                if (info is null)
                {
                    this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, null, detail: "Microsoft sign-in did not complete");
                    var traceId = System.Diagnostics.Activity.Current?.Id ?? HttpContext.TraceIdentifier;
                    Logger.LogWarning("MicrosoftResponse: GetExternalLoginInfoAsync returned null [TraceId={TraceId}]. Session cookie may be missing or expired.", traceId);
                    return Redirect($"/SignInFailed?category={Uri.EscapeDataString(AssetManagement.Server.Auth.ExternalAuthFailureHandler.CategoryCorrelationFailed)}&traceId={Uri.EscapeDataString(traceId)}");
                }

                var result = await _externalLogin.SignInAsync(info);
                var ssoEmail = AssetManagement.Server.Auth.ExternalLoginPolicy.ResolveEmail(info.Principal);
                if (result.Succeeded)
                {
                    this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignedIn, ssoEmail, detail: "Microsoft");
                    return LocalRedirect(SafeReturn(returnUrl));
                }
                this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignInFailed, ssoEmail, detail: "Microsoft: " + (result.Error ?? "refused"));

                // Carry the reason to the login page rather than dumping a raw error.
                return LocalRedirect($"/login?sso={Uri.EscapeDataString(result.Error ?? "failed")}");
            }
            catch (Exception ex)
            {
                var traceId = System.Diagnostics.Activity.Current?.Id ?? HttpContext.TraceIdentifier;
                var (category, safeDetail) = AssetManagement.Server.Auth.ExternalAuthFailureHandler.Categorize(ex);
                Logger.LogError(ex, "Exception in MicrosoftResponse [TraceId={TraceId}]: {Category}. Detail: {SafeDetail}",
                    traceId, category, safeDetail);

                return Redirect($"/SignInFailed?category={Uri.EscapeDataString(category)}&traceId={Uri.EscapeDataString(traceId)}");
            }
        }

        /// <summary>Only ever redirect within the app, never to an attacker-supplied absolute URL.</summary>
        private string SafeReturn(string? returnUrl) =>
            !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl! : "/";

        // Anonymous because the very first registration bootstraps the Admin account, before any
        // login can exist. The attribute has to stay [AllowAnonymous] for that one case, so the
        // gate lives in the body instead: once an account exists, creating another is an
        // admin.users action. That matches what the Register page already tells people — past the
        // first user it renders "Registration closed / New accounts must be created by an
        // administrator" — which the server had never actually enforced.
        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> Register(RegisterParameters parameters)
        {
            try
            {
                var userCount = await _userManager.Users.CountAsync();

                var user = new ApplicationUser
                {
                    UserName = parameters.UserName,
                    Email = parameters.Email,
                    PhoneNumber = parameters.MobileNo,
                    Dob = parameters.Dob,
                    Gender = parameters.Gender,
                    Address = parameters.Address,
                    IsActive = parameters.IsActive
                };

                if (userCount == 0)
                {
                    // The bootstrap account has to be able to sign in, and Login refuses a
                    // deactivated one. Honouring a caller-supplied false here created the first
                    // administrator, took the user count off zero so the Register page closed, and
                    // then locked that account out of the application it had just set up.
                    user.IsActive = true;

                    var adminRole = await _roleManager.FindByNameAsync("Admin");
                    if (adminRole == null)
                    {
                        // Only reached if role seeding failed, since Program.cs seeds "Admin" with
                        // FullAccess before the first request — and SystemRoleSeeder logs a warning
                        // and carries on when RoleManager refuses a role, so the application really
                        // does come up without it. Flagged full-access on purpose: that flag is what
                        // RolePermissionSeeder.EnsureFullAccessGrantsAsync reads on later starts to
                        // top the role up with permissions added by modules that ship after today.
                        adminRole = new ApplicationRole
                        {
                            Name = "Admin",
                            CanView = true,
                            CanEdit = true,
                            HasFullAccess = true
                        };
                        var createAdminRoleResult = await _roleManager.CreateAsync(adminRole);
                        if (!createAdminRoleResult.Succeeded)
                            return BadRequest(createAdminRoleResult.Errors.FirstOrDefault()?.Description);

                        // The flag on its own is not access, so the grants are written here too.
                        // PermissionResolver answers every gate from the RolePermissions table and
                        // reads nothing else, and the seeder that turns the flag into rows runs at
                        // startup — which is already over by the time this request arrives. Without
                        // these rows the operator completes first-run registration, is signed in by
                        // the Login call below, and is then refused on every screen until somebody
                        // restarts the process. That is a regression this bootstrap did not have
                        // when the gates were role names: the account had the name "Admin", which
                        // was all the old [Authorize(Roles = ...)] checks asked for.
                        //
                        // Both type names are fully qualified deliberately. "using Microsoft.Graph;"
                        // above brings in that library's own RolePermission and PermissionScope, so
                        // the bare names are ambiguous in this file.
                        foreach (var descriptor in Permissions.All)
                        {
                            _context.RolePermissions.Add(new AssetManagement.DataContext.Models.RolePermission
                            {
                                RoleId = adminRole.Id,
                                Permission = descriptor.Name,
                                Scope = AssetManagement.Dto.RBAC.PermissionScope.All
                            });
                        }

                        // Safe to re-run against: EnsureFullAccessGrantsAsync skips any permission
                        // the role already holds, so the next start finds these and adds nothing
                        // rather than duplicating the lot.
                        await _context.SaveChangesAsync();
                    }

                    var result = await _userManager.CreateAsync(user, parameters.Password);
                    if (!result.Succeeded)
                        return BadRequest(result.Errors.FirstOrDefault()?.Description);

                    var addAdminRoleResult = await _userManager.AddToRoleAsync(user, "Admin");
                    if (!addAdminRoleResult.Succeeded)
                        return BadRequest(addAdminRoleResult.Errors.FirstOrDefault()?.Description);

                    // Return to login for the first user
                    return await Login(new LoginParameters
                    {
                        UserEmail = parameters.Email,
                        Password = parameters.Password
                    });
                }
                else
                {
                    // Past the first account this is an administrator creating a user, not somebody
                    // signing themselves up. It matters more than it looks: the caller chooses the
                    // UserName and Email, and those are exactly what CurrentEmployeeAccessor joins
                    // identity to employees on — so an anonymous registration could pick which
                    // Employee record the new account resolves to and read that person's leave and
                    // attendance through the self-service endpoints, which carry no permission of
                    // their own.
                    if (!await _permissions.HasAsync(User, Permissions.Administration.ManageUsers))
                    {
                        return Forbid();
                    }

                    var userRole = await _roleManager.FindByNameAsync("User");
                    if (userRole == null)
                    {
                        userRole = new ApplicationRole { Name = "User" };
                        var createUserRoleResult = await _roleManager.CreateAsync(userRole);
                        if (!createUserRoleResult.Succeeded)
                            return BadRequest(createUserRoleResult.Errors.FirstOrDefault()?.Description);
                    }

                    var result = await _userManager.CreateAsync(user, parameters.Password);
                    if (!result.Succeeded)
                        return BadRequest(result.Errors.FirstOrDefault()?.Description);

                    var addUserRoleResult = await _userManager.AddToRoleAsync(user, "User");
                    if (!addUserRoleResult.Succeeded)
                        return BadRequest(addUserRoleResult.Errors.FirstOrDefault()?.Description);

                    // Return success message for subsequent users
                    return Ok("User registered successfully.");
                }
            }
            catch (Exception ex)
            {
                // Log the exception or handle it accordingly
                return BadRequest($"Failed to register user: {ex.Message}");
            }
        }



        [Authorize]
        [HttpPost]
        public async Task<IActionResult> Logout()
        {
            this.Audit()?.SignIn(AssetManagement.Dto.Modules.Audit.AuditAction.SignedOut, null);
            await _signInManager.SignOutAsync();
            return Ok();
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> UserInfo()
        {
            var user = await _userManager.GetUserAsync(HttpContext.User);
            if (user == null)
            {
                return BadRequest("User not found");
            }

            var userRoles = await _userManager.GetRolesAsync(user);

            var userInfo = new UserInfo
            {
                IsAuthenticated = User.Identity.IsAuthenticated,
                UserName = user.UserName,
                ExposedClaims = User.Claims.ToDictionary(c => c.Type, c => c.Value),
                Roles = userRoles.ToList(),
                Email = user.Email,
                MobileNo = user.PhoneNumber,
                Dob = user.Dob,
                Address = user.Address,
                Gender = user.Gender
            };

            return Ok(userInfo);
        }

        // Gated on admin.users, not merely on being signed in. This returns every account in the
        // system — usernames, email addresses, role and SSO state — so [Authorize] alone let any
        // authenticated employee enumerate the entire user list.
        [HttpGet]
        [RequiresPermission(Permissions.Administration.ManageUsers)]
        public async Task<IActionResult> GetUsers()
        {
            var userViewModels = await ProjectUsers(_context.Users.AsNoTracking())
                .OrderBy(x => x.UserName)
                .ToListAsync();

            return Ok(userViewModels);
        }

        /// <summary>
        /// Users with their role resolved in the same query, one row each.
        ///
        /// The role comes from a correlated subquery rather than a join because a join duplicates
        /// anyone holding two roles — which would silently corrupt a page's boundaries and its
        /// total. It replaces a blocking <c>GetRolesAsync(u).Result</c> per user, i.e. a query per
        /// row on a thread-pool thread.
        /// </summary>
        private IQueryable<UserViewModel> ProjectUsers(IQueryable<ApplicationUser> users) =>
            users.Select(u => new UserViewModel
            {
                Id = u.Id,
                UserName = u.UserName,
                Email = u.Email,
                Role = _context.UserRoles
                    .Where(ur => ur.UserId == u.Id)
                    .Join(_context.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name)
                    .OrderBy(name => name)
                    .FirstOrDefault(),
                IsActive = u.IsActive,
                AllowSsoLogin = u.AllowSsoLogin
            });

        /// <summary>
        /// One page of users for the admin grid, searched, sorted and paged in SQL.
        /// </summary>
        /// <param name="search">Matched against username, email and role name.</param>
        /// <param name="sort">user | email | role | active | sso. Anything else sorts by username.</param>
        /// <param name="dir">asc (default) or desc.</param>
        [HttpGet]
        [RequiresPermission(Permissions.Administration.ManageUsers)]
        public async Task<IActionResult> UsersPaged(
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 25,
            [FromQuery] string? search = null,
            [FromQuery] string? sort = null,
            [FromQuery] string? dir = null)
        {
            page = page < 1 ? 1 : page;
            // A caller asking for a million rows a page is asking for the unpaged query back.
            pageSize = Math.Clamp(pageSize, 1, 200);

            var users = _context.Users.AsNoTracking();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                users = users.Where(u =>
                    (u.UserName != null && u.UserName.Contains(term)) ||
                    (u.Email != null && u.Email.Contains(term)) ||
                    _context.UserRoles.Any(ur => ur.UserId == u.Id &&
                        _context.Roles.Any(r => r.Id == ur.RoleId && r.Name != null && r.Name.Contains(term))));
            }

            // Counted before the projection so the total is a plain COUNT(*) over the filter.
            var total = await users.CountAsync();

            var rows = ProjectUsers(users);

            var descending = string.Equals(dir, "desc", StringComparison.OrdinalIgnoreCase);
            var ordered = (sort ?? string.Empty).ToLowerInvariant() switch
            {
                "email" => descending ? rows.OrderByDescending(x => x.Email) : rows.OrderBy(x => x.Email),
                "role" => descending ? rows.OrderByDescending(x => x.Role) : rows.OrderBy(x => x.Role),
                "active" => descending ? rows.OrderByDescending(x => x.IsActive) : rows.OrderBy(x => x.IsActive),
                "sso" => descending ? rows.OrderByDescending(x => x.AllowSsoLogin) : rows.OrderBy(x => x.AllowSsoLogin),
                _ => descending ? rows.OrderByDescending(x => x.UserName) : rows.OrderBy(x => x.UserName)
            };

            // Every sort key above can tie, and Skip/Take over a tied order repeats some rows on
            // one page and drops them from another. Id breaks the tie.
            var items = await ordered
                .ThenBy(x => x.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            return Ok(new AssetManagement.Dto.PagedResult<UserViewModel>
            {
                Items = items,
                TotalCount = total,
                Page = page,
                PageSize = pageSize
            });
        }

        // Feeds the header tiles on the user-management page. Those count every account, which the
        // grid can no longer do for itself now that it holds one page at a time.
        [HttpGet]
        [RequiresPermission(Permissions.Administration.ManageUsers)]
        public async Task<IActionResult> UserStats()
        {
            var active = await _context.Users.CountAsync(u => u.IsActive);
            var total = await _context.Users.CountAsync();

            return Ok(new UserStatsViewModel
            {
                Total = total,
                Active = active,
                Inactive = total - active
            });
        }

        // Gated on admin.users, which the catalogue describes as "Create users and assign their
        // roles" — literally this action. It used to be [Authorize(Roles = "SuperAdmin,Admin")],
        // which is a different question: a role that merely bears the name Admin, including one an
        // administrator had deliberately stripped of every grant in the role editor, passed the
        // gate and could hand itself the full-access Admin role straight back, while a genuine
        // admin.users holder was refused the one thing the permission is named for.
        [RequiresPermission(Permissions.Administration.ManageUsers)]
        [HttpPost]
        public async Task<IActionResult> UpdateUserRole(UserViewModel userViewModel)
        {
            // Checked before anything is removed. The role is looked up by name, so a blank one
            // stripped every role the account had and only then failed to find "" to put back —
            // leaving the user with no role at all.
            if (string.IsNullOrWhiteSpace(userViewModel.Role))
            {
                return BadRequest("A role is required.");
            }

            var user = await _userManager.FindByIdAsync(userViewModel.Id.ToString());

            if (user == null)
            {
                return NotFound();
            }

            // Looked up here rather than after the roles are stripped, for the reason the guard
            // above gives. Creating the role when it is missing was the old behaviour and it is
            // gone: minting a role is an admin.roles action, and doing it silently inside an
            // admin.users one is how unseeded names like "SuperAdmin" and "Developer" — names
            // other code still matches on — came into existence in the first place. Roles are
            // created through RolesController and RoleGrantsController, which are gated on
            // admin.roles and carry the guards that belong with it.
            var role = await _roleManager.FindByNameAsync(userViewModel.Role);
            if (role == null)
            {
                return BadRequest($"There is no role called \"{userViewModel.Role}\".");
            }

            if (await WouldRemoveTheLastAdministratorAsync(user, role, userViewModel.IsActive))
            {
                return BadRequest(
                    "This is the only active account that can administer users or roles. " +
                    "Moving it to another role or deactivating it would leave nobody able to " +
                    "grant permissions again without editing the database by hand.");
            }

            var roles = await _userManager.GetRolesAsync(user);

            // Remove all roles from the user
            var removeRolesResult = await _userManager.RemoveFromRolesAsync(user, roles);
            if (!removeRolesResult.Succeeded)
            {
                return BadRequest(removeRolesResult.Errors.FirstOrDefault()?.Description);
            }

            // Update IsActive and SSO-login permission (persisted by AddToRoleAsync's UpdateAsync).
            var wasActive = user.IsActive;
            user.IsActive = userViewModel.IsActive;
            user.AllowSsoLogin = userViewModel.AllowSsoLogin;

            var addRoleResult = await _userManager.AddToRoleAsync(user, userViewModel.Role);
            if (!addRoleResult.Succeeded)
            {
                return BadRequest(addRoleResult.Errors.FirstOrDefault()?.Description);
            }

            // Login refuses an inactive account, but nothing ended the sessions it already had: the
            // periodic cookie check compares the security stamp and never looks at IsActive. A new
            // stamp makes every existing cookie fail that check. Only on deactivation — a role
            // change needs no sign-out, since the same check rebuilds the principal's roles.
            if (wasActive && !user.IsActive)
            {
                await _userManager.UpdateSecurityStampAsync(user);
            }

            return Ok();
        }

        /// <summary>
        /// Whether reassigning <paramref name="user"/> to <paramref name="newRole"/> — or switching
        /// the account off — would leave the application with nobody able to administer it.
        ///
        /// RoleGrantsController.Delete refuses to remove the last role that can administer roles,
        /// and RoleGrantService.GuardAgainstLockoutAsync refuses to take that permission off it.
        /// Neither of them watches the users, and this action both reassigns a user's role and
        /// writes IsActive, so it can reach the same dead end from the other side. The refusal is
        /// deliberately narrow: it fires only on the move that cannot be undone from inside the
        /// application, so an administrator can still demote themselves while another one exists,
        /// and can still edit their own SSO flag.
        /// </summary>
        private async Task<bool> WouldRemoveTheLastAdministratorAsync(
            ApplicationUser user, ApplicationRole newRole, bool willBeActive)
        {
            // Either permission is a way back in: admin.roles can grant anything to anyone, and
            // admin.users can move an account into a role that already holds admin.roles.
            var adminRoleIds = await _context.RolePermissions.AsNoTracking()
                .Where(g => g.Permission == Permissions.Administration.ManageRoles
                         || g.Permission == Permissions.Administration.ManageUsers)
                .Select(g => g.RoleId)
                .Distinct()
                .ToListAsync();

            if (adminRoleIds.Count == 0)
            {
                // Nobody can administer anything already. Refusing this edit would not restore
                // that, and it might well be the edit that fixes it.
                return false;
            }

            // Keeping the standing is never a lockout, whatever else the edit changes.
            if (adminRoleIds.Contains(newRole.Id) && willBeActive)
            {
                return false;
            }

            // An account that is already deactivated, or holds no administering role, is not the
            // way back in and cannot be the one that closes it.
            if (!user.IsActive)
            {
                return false;
            }

            // Lifted out of the expression trees below so EF parameterises a plain Guid rather than
            // reaching into a captured entity.
            var userId = user.Id;

            var isAdministratorNow = await _context.UserRoles.AsNoTracking()
                .AnyAsync(ur => ur.UserId == userId && adminRoleIds.Contains(ur.RoleId));
            if (!isAdministratorNow)
            {
                return false;
            }

            var someoneElseRemains = await _context.Users.AsNoTracking()
                .AnyAsync(u => u.Id != userId
                            && u.IsActive
                            && _context.UserRoles.Any(ur =>
                                   ur.UserId == u.Id && adminRoleIds.Contains(ur.RoleId)));

            return !someoneElseRemains;
        }

        // Anonymous: the login and register pages read this to decide whether to offer the
        // first-run Admin registration, and neither has a session yet.
        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> UserCount()
        {
            var userCount = await _userManager.Users.CountAsync();
            return Ok(new { Count = userCount });
        }

        // The role names, and the full-access summary alongside them, are a map of which roles are
        // worth attacking, so they are not for every signed-in employee. The comment that used to
        // sit here said "only the admin screens call this", which is a statement about callers
        // rather than a gate — [Authorize] alone handed the list to anyone with a login.
        //
        // Resolved in the body rather than with [RequiresPermission], because no single permission
        // covers the three legitimate audiences and picking one would break the other two. The
        // same shape used to sit in ExternalUsersController.IsAdminAsync; that helper is gone,
        // replaced there by an employee.manage scope check, so this is the last copy.
        //   * admin.roles  — the role editor.
        //   * admin.users  — the user-admin grid's role dropdown (AdminControls).
        //   * announcements.publish — the announcement audience picker, which is addressed by role
        //     name. HR holds this and neither of the other two, so gating on admin.* alone would
        //     silently empty that picker.
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> GetRoles()
        {
            if (!await _permissions.HasAsync(User, Permissions.Administration.ManageRoles)
                && !await _permissions.HasAsync(User, Permissions.Administration.ManageUsers)
                && !await _permissions.HasAsync(User, Permissions.Announcements.Publish))
            {
                return Forbid();
            }

            // Fetch roles and ensure properties are correctly set
            var roles = await _roleManager.Roles
                .Select(r => new RoleViewModel
                {
                    Name = r.Name,
                    SelectedPermission = r.HasFullAccess ? "FullAccess" : r.CanEdit ? "Edit" : r.CanView ? "View" : string.Empty
                })
                .ToListAsync();

            return Ok(roles);
        }




        [HttpPost]
        [Authorize]
        public async Task<IActionResult> ChangePassword(ResetPassword resetPassword)
        {
            try
            {
                var user = await _userManager.GetUserAsync(HttpContext.User);

                if (user == null)
                {
                    return BadRequest("User not found");
                }

                // Check if the current password is correct
                var passwordCheck = await _userManager.CheckPasswordAsync(user, resetPassword.CurrentPassword);
                if (!passwordCheck)
                {
                    return BadRequest("Invalid current password");
                }

                // Change the user's password
                var changePasswordResult = await _userManager.ChangePasswordAsync(user, resetPassword.CurrentPassword, resetPassword.NewPassword);

                if (changePasswordResult.Succeeded)
                {
                    return Ok("Password changed successfully");
                }
                else
                {
                    return BadRequest("Failed to change password");
                }
            }
            catch (Exception ex)
            {
                // Log the exception or handle it accordingly
                return BadRequest($"Failed to change password: {ex.Message}");
            }
        }

        [HttpPost]
        [Authorize]
        public async Task<IActionResult> UpdateUserDetails(UserDetailsUpdateParameters updateParameters)
        {
            try
            {
                var user = await _userManager.GetUserAsync(HttpContext.User);

                if (user == null)
                {
                    return BadRequest("User not found");
                }

                // Both of the next two fields feed identity resolution, so they are checked against
                // the employee table before either is written. Email is the only thing joining a
                // login to an Employee row, and CurrentEmployeeAccessor.EmailOf falls back through
                // ClaimTypes.Name to the username, so a self-service edit that set either of them
                // to somebody else's address repointed this account at that employee. Everything
                // that resolves "me" then answers as them — including the self-service leave and
                // attendance endpoints, which deliberately carry no permission of their own because
                // they are supposed to be about you. The existing FindByEmailAsync check below does
                // not catch it: it looks only at login accounts, and the great majority of employee
                // records have none.
                //
                // Worth knowing before anyone trims these checks as unused: the shipped client
                // cannot reach this action at all today. AuthorizeApi.UpdateUserDetails posts to
                // "api/Authorize/UpdateUserProductType" and no action anywhere answers that name, so
                // both EditProfile and UserProfile 404 on save. That makes the client a dead caller,
                // not the endpoint a dead endpoint — it is [Authorize] and routable, so any signed-in
                // caller addressing "api/Authorize/UpdateUserDetails" directly reaches it, which is
                // exactly who these checks exist for. Fixing the client is a one-string change, and
                // the guards have to already be here when somebody makes it.
                var myEmployeeId = await _currentEmployee.GetIdAsync(User) ?? 0;

                // Update username if provided
                if (!string.IsNullOrEmpty(updateParameters.NewUserName))
                {
                    if (!string.Equals(updateParameters.NewUserName, user.UserName, StringComparison.OrdinalIgnoreCase)
                        && await BelongsToAnotherEmployeeAsync(updateParameters.NewUserName, myEmployeeId))
                    {
                        return BadRequest("That username matches another employee's record.");
                    }

                    user.UserName = updateParameters.NewUserName;
                }

                // Update email if provided
                if (!string.IsNullOrEmpty(updateParameters.NewEmail))
                {
                    // Check if the new email is unique
                    var existingUserWithEmail = await _userManager.FindByEmailAsync(updateParameters.NewEmail);
                    if (existingUserWithEmail != null && existingUserWithEmail.Id != user.Id)
                    {
                        return BadRequest("Email is already in use by another user");
                    }

                    if (!string.Equals(updateParameters.NewEmail, user.Email, StringComparison.OrdinalIgnoreCase)
                        && await BelongsToAnotherEmployeeAsync(updateParameters.NewEmail, myEmployeeId))
                    {
                        return BadRequest("That address belongs to another employee record.");
                    }

                    user.Email = updateParameters.NewEmail;
                }

                // Update mobile number if provided
                if (!string.IsNullOrEmpty(updateParameters.NewMobileNo))
                {
                    user.PhoneNumber = updateParameters.NewMobileNo;
                }

                // Update gender if provided
                if (!string.IsNullOrEmpty(updateParameters.NewGender.ToString()))
                {
                    user.Gender = updateParameters.NewGender;
                }

                // Update date of birth if provided
                if (updateParameters.NewDob != default)
                {
                    user.Dob = updateParameters.NewDob;
                }

                // Update address if provided
                if (!string.IsNullOrEmpty(updateParameters.NewAddress))
                {
                    user.Address = updateParameters.NewAddress;
                }

                // Update the user in the database
                var updateResult = await _userManager.UpdateAsync(user);

                if (updateResult.Succeeded)
                {
                    return Ok("User details updated successfully");
                }
                else
                {
                    return BadRequest(updateResult.Errors.FirstOrDefault()?.Description ?? "Failed to update user details");
                }
            }
            catch (Exception ex)
            {
                // Log the exception or handle it accordingly
                return BadRequest($"Failed to update user details: {ex.Message}");
            }
        }

        /// <summary>
        /// Whether <paramref name="value"/> would resolve to an employee other than the caller.
        ///
        /// The three columns and the trim-and-lower comparison are deliberately the same ones
        /// CurrentEmployeeAccessor matches on, because the question being asked is exactly "would
        /// that accessor hand this login somebody else's record". <paramref name="myEmployeeId"/>
        /// is 0 for a login with no employee row of its own — no employee key is 0, so every match
        /// is somebody else's, which is the right answer for an account that has nothing to own.
        /// </summary>
        private async Task<bool> BelongsToAnotherEmployeeAsync(string value, int myEmployeeId)
        {
            var normalized = value.Trim().ToLower();
            if (normalized.Length == 0)
            {
                return false;
            }

            return await _appDb.Employee
                .AsNoTracking()
                .AnyAsync(e => e.Id != myEmployeeId
                    && ((e.EmailId != null && e.EmailId.Trim().ToLower() == normalized)
                     || (e.ExternalEmailId != null && e.ExternalEmailId.Trim().ToLower() == normalized)
                     || (e.EmployeeId != null && e.EmployeeId.Trim().ToLower() == normalized)));
        }

        // Sets any account's password from an email address alone, generating and consuming the
        // reset token server-side. With [Authorize] only, any signed-in employee could POST an
        // administrator's address here and take the account over — the address is not a secret, and
        // nothing tied the caller to the target. It is an administrative action and is gated as one.
        [HttpPost]
        [RequiresPermission(Permissions.Administration.ManageUsers)]
        public async Task<IActionResult> RequestPasswordResetByEmail(ResetPasswordByAdmin resetPasswordByAdmin)
        {
            var user = await _userManager.FindByEmailAsync(resetPasswordByAdmin.Email);
            if (user == null)
            {
                return NotFound("User not found");
            }

            var token = await _userManager.GeneratePasswordResetTokenAsync(user);
            var result = await _userManager.ResetPasswordAsync(user, token, resetPasswordByAdmin.NewPassword);

            if (result.Succeeded)
            {
                return Ok("Password reset successfully");
            }
            else
            {
                // Failed to reset password, handle errors
                var errors = string.Join(", ", result.Errors.Select(e => e.Description));
                return BadRequest($"Failed to reset password: {errors}");
            }
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> ForgetPassword(ForgetPasswordRequest request)
        {
            var user = await _userManager.FindByEmailAsync(request.Email);
            if (user == null || !(await _userManager.IsEmailConfirmedAsync(user)))
            {
                // Worded so it does not tell an anonymous caller whether the address has an
                // account. The specific reason stays in the log, where the operator can see it.
                //
                // It still answers 400 rather than a bland 200. Only SSO- and directory-provisioned
                // accounts have EmailConfirmed set — nothing sets it on a password registration —
                // so this branch is the normal outcome for most accounts today, and turning it into
                // a silent success would hide that from the very people who need to notice it.
                Logger.LogError($"{request.Email} - user not found or email is not confirmed");
                return BadRequest("We could not start a password reset for that address. Ask your administrator to reset it for you.");
            }

            try
            {
                var code = await _userManager.GeneratePasswordResetTokenAsync(user);
                code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(code));

                // Was built from Request.Host with a port appended: behind the proxy Port is null, and
                // null != 80 is true, so it emitted "https://host:/resetpassword/..." — a stray
                // colon and no port. Every reset mail carried a link that did not resolve.
                var callbackUrl = Request.Link($"/resetpassword/{code}");

                if (callbackUrl == null)
                    return BadRequest();

                await _emailSender.SendEmailAsync(
                    request.Email,
                    "Reset Password",
                    $"Please reset your password by <a href='{HtmlEncoder.Default.Encode(callbackUrl)}'>clicking here</a>.");
            }
            catch (Exception ex)
            {
                Logger.LogCritical(ex, ex.Message);
            }

            return Ok();
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> ResetPassword(ResetPasswordRequest request)
        {
            var user = await _userManager.FindByEmailAsync(request.Email);

            if (user == null || !(await _userManager.IsEmailConfirmedAsync(user)))
            {
                Logger.LogError($"{request.Code} - user not found or email is not confirmed");
                return BadRequest();
            }

            var code = WebEncoders.Base64UrlDecode(request.Code);
            var scode = Encoding.UTF8.GetString(code);

            var result = await _userManager.ResetPasswordAsync(user, scode, request.NewPassword);

            if (!result.Succeeded)
                return BadRequest(result.Errors.FirstOrDefault());

            await _emailSender.SendEmailAsync(
                user.Email,
                "Password Reset Successfully",
                $"Your password was reset successfully");

            return Ok();
        }




        // CreateRole, DeleteRole and AssignPermission removed. Between them they were the whole
        // privilege-granting surface of the application, and all three sat behind
        // [Authorize(Roles = "Admin,SuperAdmin")] — a string, not a permission — while the
        // supported endpoints that do the same jobs are gated on admin.roles and carry guards
        // these did not. None of the three had a caller: Client/Services/RoleService is the only
        // code that ever posted to them and nothing calls those methods.
        //
        //   * CreateRole duplicated RolesController.CreateRole, which is gated on admin.roles.
        //   * DeleteRole carried one of RoleGrantsController.Delete's four guards. It was missing
        //     the protected-name check, the caller's-own-role check, and the last-role-that-can-
        //     administer-roles check — so the documented door back in could be deleted here while
        //     the supported endpoint refused. The role editor calls DELETE api/RoleGrants/{roleId},
        //     which is keyed by id rather than name and is a complete replacement.
        //   * AssignPermission was the sharpest of the three. It set ApplicationRole.HasFullAccess,
        //     which RolePermissionSeeder.EnsureFullAccessGrantsAsync turns into every catalogue
        //     permission at scope All on the next application start. So a caller who was merely
        //     *named* Admin could flag any role — their own, or a new one — full access and be a
        //     superadmin one restart later, without ever passing RoleGrantService's lockout guard.
        //     It was also the only write path that could put the flag back after the role editor
        //     deliberately cleared it, silently undoing a narrowing. Everything else it wrote was
        //     PagePermissions, which nothing consults for authorization any more.
        //
        // Grants are managed through RoleGrantsController now — see docs/Authorization.md. This
        // follows the precedent already set in RolesController, which removed its own
        // assign-permission for the same reason.
        //
        // GetUserPermissions and GetAllUserPermissions removed too. Both answered from
        // PagePermissions, which nothing has written since grants moved to RolePermission, so they
        // told every role created or edited since then that it held no pages at all. Their only
        // caller was the client PermissionService, and the five pages that gated on it sent people
        // to "not available" for pages the sidebar had just offered them. Pages gate on
        // RoleGrantClient (api/RoleGrants/mine) now — the same grants the sidebar and the server use.
    }
}
