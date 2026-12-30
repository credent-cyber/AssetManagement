using System.Security.Claims;
using AssetManagement.DataContext;
using AssetManagement.DataContext.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Renaming and deleting roles.
    ///
    /// Each guard here corresponds to a way of breaking the application rather than tidying it up.
    /// The application still matches these two role names as strings in places a permission grant
    /// cannot reach — [Authorize(Roles = "SuperAdmin,Admin")] on IntegrationController,
    /// User.IsInRole in NotificationController, and the first-registration bootstrap, which creates
    /// and assigns "Admin" by name — so for those two the name IS the access, and renaming one
    /// revokes access that no grant can give back.
    ///
    /// AuthorizeController and DeveloperController used to be on that list and are not any more;
    /// both now gate on admin.users and admin.developer. The names stay protected because of the
    /// callers above and the bootstrap, not because of those two.
    /// </summary>
    public class RoleAdminGuardTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AuthDbContext _auth;
        private readonly RoleGrantsController _controller;
        private readonly Guid _meUserId = Guid.NewGuid();

        public RoleAdminGuardTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseSqlite(_connection).Options);
            _auth.Database.Migrate();

            _controller = new RoleGrantsController(
                _auth,
                new RoleGrantService(_auth, NullLogger<RoleGrantService>.Instance),
                new PermissionResolver(_auth))
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                        {
                            new Claim(ClaimTypes.NameIdentifier, _meUserId.ToString()),
                        }, "test")),
                    },
                },
            };
        }

        private Guid AddRole(string name, params string[] permissions)
        {
            var role = new ApplicationRole
            {
                Id = Guid.NewGuid(),
                Name = name,
                NormalizedName = name.ToUpperInvariant(),
            };
            _auth.Roles.Add(role);

            foreach (var p in permissions)
                _auth.RolePermissions.Add(new RolePermission
                {
                    RoleId = role.Id,
                    Permission = p,
                    Scope = PermissionScope.All,
                });

            _auth.SaveChanges();
            return role.Id;
        }

        /// <summary>AspNetUserRoles has a foreign key to AspNetUsers, so the user has to exist.</summary>
        private void GiveToSomeone(Guid roleId, Guid userId)
        {
            if (!_auth.Users.Any(u => u.Id == userId))
            {
                _auth.Users.Add(new ApplicationUser
                {
                    Id = userId,
                    UserName = $"user-{userId:N}@example.com",
                    NormalizedUserName = $"USER-{userId:N}@EXAMPLE.COM",
                    Email = $"user-{userId:N}@example.com",
                    NormalizedEmail = $"USER-{userId:N}@EXAMPLE.COM",
                    SecurityStamp = Guid.NewGuid().ToString(),
                });
                _auth.SaveChanges();
            }

            _auth.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid>
            {
                UserId = userId,
                RoleId = roleId,
            });
            _auth.SaveChanges();
        }

        private static string Message(IActionResult result)
        {
            var value = result switch
            {
                ObjectResult o => o.Value,
                _ => null,
            };
            return value?.GetType().GetProperty("message")?.GetValue(value)?.ToString() ?? string.Empty;
        }

        // --- delete -----------------------------------------------------------------------------

        [Fact]
        public async Task An_unused_role_can_be_deleted_and_takes_its_grants_with_it()
        {
            AddRole("Admin", Permissions.Administration.ManageRoles);   // keeps a way back in
            var spare = AddRole("Temporary", Permissions.Dashboard.View, Permissions.Assets.View);

            var result = await _controller.Delete(spare);

            Assert.IsType<OkObjectResult>(result);
            Assert.False(await _auth.Roles.AnyAsync(r => r.Id == spare));
            Assert.False(await _auth.RolePermissions.AnyAsync(g => g.RoleId == spare));
        }

        [Fact]
        public async Task A_role_somebody_still_holds_is_not_deleted()
        {
            AddRole("Admin", Permissions.Administration.ManageRoles);
            var inUse = AddRole("Field Staff", Permissions.Dashboard.View);
            GiveToSomeone(inUse, Guid.NewGuid());

            var result = await _controller.Delete(inUse);

            Assert.IsType<BadRequestObjectResult>(result);
            Assert.Contains("still hold", Message(result));
            Assert.True(await _auth.Roles.AnyAsync(r => r.Id == inUse));
        }

        [Fact]
        public async Task You_cannot_delete_a_role_you_hold_yourself()
        {
            AddRole("Admin", Permissions.Administration.ManageRoles);
            var mine = AddRole("My Own Role", Permissions.Dashboard.View);

            // Held only by the caller, so the "somebody still holds it" guard is not what fires.
            GiveToSomeone(mine, _meUserId);

            var result = await _controller.Delete(mine);

            Assert.IsType<BadRequestObjectResult>(result);
            Assert.True(await _auth.Roles.AnyAsync(r => r.Id == mine));
        }

        [Fact]
        public async Task The_last_role_that_can_administer_roles_cannot_be_deleted()
        {
            // Deleting it leaves nobody able to grant permissions again without going to the
            // database by hand — the application would have no door back in.
            var onlyAdmin = AddRole("Access Admin", Permissions.Administration.ManageRoles);

            var result = await _controller.Delete(onlyAdmin);

            Assert.IsType<BadRequestObjectResult>(result);
            Assert.Contains("only role", Message(result));
            Assert.True(await _auth.Roles.AnyAsync(r => r.Id == onlyAdmin));
        }

        [Theory]
        [InlineData("Admin")]
        [InlineData("SuperAdmin")]
        public async Task A_role_the_code_matches_by_name_cannot_be_deleted(string name)
        {
            AddRole("Other Admin", Permissions.Administration.ManageRoles);
            var protectedRole = AddRole(name, Permissions.Dashboard.View);

            var result = await _controller.Delete(protectedRole);

            Assert.IsType<BadRequestObjectResult>(result);
            Assert.True(await _auth.Roles.AnyAsync(r => r.Id == protectedRole));
        }

        // --- rename -----------------------------------------------------------------------------

        [Fact]
        public async Task A_role_can_be_renamed_and_keeps_its_grants_and_its_people()
        {
            var role = AddRole("Feild Staff", Permissions.Dashboard.View);   // typo being corrected
            var holder = Guid.NewGuid();
            GiveToSomeone(role, holder);

            var result = await _controller.Rename(role, new RoleGrantsController.RenameRoleBody("Field Staff"));

            Assert.IsType<OkObjectResult>(result);

            var renamed = await _auth.Roles.AsNoTracking().FirstAsync(r => r.Id == role);
            Assert.Equal("Field Staff", renamed.Name);
            Assert.Equal("FIELD STAFF", renamed.NormalizedName);

            // Assignments and grants hang off the id, so both survive.
            Assert.True(await _auth.RolePermissions.AnyAsync(g => g.RoleId == role));
            Assert.Equal(1, await _auth.UserRoles.CountAsync(ur => ur.RoleId == role));
        }

        [Theory]
        [InlineData("Admin")]
        [InlineData("SuperAdmin")]
        public async Task A_role_the_code_matches_by_name_cannot_be_renamed(string name)
        {
            var protectedRole = AddRole(name, Permissions.Dashboard.View);

            var result = await _controller.Rename(protectedRole, new RoleGrantsController.RenameRoleBody("Something Else"));

            Assert.IsType<BadRequestObjectResult>(result);
            Assert.Equal(name, (await _auth.Roles.AsNoTracking().FirstAsync(r => r.Id == protectedRole)).Name);
        }

        [Fact]
        public async Task Two_roles_cannot_end_up_with_the_same_name()
        {
            AddRole("Finance", Permissions.Dashboard.View);
            var other = AddRole("Accounts", Permissions.Dashboard.View);

            var result = await _controller.Rename(other, new RoleGrantsController.RenameRoleBody("finance"));

            Assert.IsType<BadRequestObjectResult>(result);
            Assert.Contains("already exists", Message(result));
        }

        [Fact]
        public async Task A_blank_or_absurd_name_is_refused()
        {
            var role = AddRole("Reasonable", Permissions.Dashboard.View);

            Assert.IsType<BadRequestObjectResult>(
                await _controller.Rename(role, new RoleGrantsController.RenameRoleBody("  ")));
            Assert.IsType<BadRequestObjectResult>(
                await _controller.Rename(role, new RoleGrantsController.RenameRoleBody(new string('x', 61))));
        }

        // --- what the editor is told -------------------------------------------------------------

        [Fact]
        public async Task The_editor_is_told_who_holds_a_role_and_what_may_be_done_to_it()
        {
            var admin = AddRole("Admin", Permissions.Administration.ManageRoles);
            var mine = AddRole("Mine", Permissions.Dashboard.View);
            var busy = AddRole("Busy", Permissions.Dashboard.View);

            GiveToSomeone(mine, _meUserId);
            GiveToSomeone(busy, Guid.NewGuid());
            GiveToSomeone(busy, Guid.NewGuid());

            var all = await _controller.All();

            var adminRow = all.Single(r => r.RoleId == admin);
            Assert.True(adminRow.IsProtected);
            Assert.True(adminRow.GrantsRoleAdmin);

            Assert.True(all.Single(r => r.RoleId == mine).IsMine);
            Assert.Equal(2, all.Single(r => r.RoleId == busy).UserCount);
            Assert.False(all.Single(r => r.RoleId == busy).IsProtected);
        }

        public void Dispose()
        {
            _auth.Dispose();
            _connection.Dispose();
        }
    }
}
