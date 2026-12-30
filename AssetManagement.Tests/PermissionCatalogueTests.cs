using System.Reflection;
using AssetManagement.Dto.RBAC;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Permissions.All is written out by hand because this assembly is also compiled into the
    /// WebAssembly client, where the trimmer may discard metadata nothing statically references —
    /// so reflecting over the constants at runtime is not safe there.
    ///
    /// Tests run on .NET, where reflection is fine. So the duplication is checked here instead:
    /// add a constant and forget the descriptor and this fails, rather than the permission quietly
    /// never appearing in the role editor.
    /// </summary>
    public class PermissionCatalogueTests
    {
        private static IEnumerable<(string Group, string Name, string Value)> DeclaredConstants()
        {
            foreach (var group in typeof(Permissions).GetNestedTypes(BindingFlags.Public | BindingFlags.Static))
                foreach (var field in group.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy))
                    if (field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
                        yield return (group.Name, field.Name, (string)field.GetRawConstantValue()!);
        }

        [Fact]
        public void Every_declared_permission_has_a_descriptor()
        {
            var described = Permissions.All.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);

            var missing = DeclaredConstants()
                .Where(c => !described.Contains(c.Value))
                .Select(c => $"Permissions.{c.Group}.{c.Name} = \"{c.Value}\"")
                .ToList();

            Assert.True(missing.Count == 0,
                "These permissions are declared but missing from Permissions.All, so they would " +
                "never appear in the role editor:\n  " + string.Join("\n  ", missing));
        }

        [Fact]
        public void Every_descriptor_matches_a_declared_permission()
        {
            var declared = DeclaredConstants().Select(c => c.Value).ToHashSet(StringComparer.Ordinal);

            var orphans = Permissions.All
                .Where(d => !declared.Contains(d.Name))
                .Select(d => d.Name)
                .ToList();

            Assert.True(orphans.Count == 0,
                "These descriptors name a permission no constant declares, so nothing checks " +
                "them and granting them would do nothing:\n  " + string.Join("\n  ", orphans));
        }

        [Fact]
        public void Permission_names_are_unique()
        {
            var duplicates = Permissions.All
                .GroupBy(d => d.Name, StringComparer.Ordinal)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();

            Assert.True(duplicates.Count == 0, "Duplicated: " + string.Join(", ", duplicates));
        }

        [Fact]
        public void Exists_recognises_declared_permissions_and_rejects_anything_else()
        {
            Assert.True(Permissions.Exists(Permissions.Announcements.Publish));
            Assert.False(Permissions.Exists("announcements.publish.typo"));
            Assert.False(Permissions.Exists(""));
        }

        [Fact]
        public void Scopes_widen_in_order()
        {
            // The whole model rests on this comparison: a check is "granted >= required".
            Assert.True(PermissionScope.None < PermissionScope.Self);
            Assert.True(PermissionScope.Self < PermissionScope.Team);
            Assert.True(PermissionScope.Team < PermissionScope.Department);
            Assert.True(PermissionScope.Department < PermissionScope.Company);
            Assert.True(PermissionScope.Company < PermissionScope.All);
        }

        [Fact]
        public void Scope_values_leave_room_to_insert_new_ones()
        {
            // These numbers are persisted in RolePermission rows. Gaps are what let a scope be
            // added later — a Region between Department and Company — without renumbering, which
            // would silently re-interpret every grant already stored.
            var values = Enum.GetValues<PermissionScope>().Select(v => (int)v).OrderBy(v => v).ToList();

            foreach (var pair in values.Zip(values.Skip(1)))
                Assert.True(pair.Second - pair.First > 1,
                    $"Scopes {pair.First} and {pair.Second} are adjacent, leaving nowhere to insert one.");
        }

        [Fact]
        public void Default_role_presets_only_grant_permissions_that_exist()
        {
            // A typo or a renamed permission would seed a grant that nothing ever checks — the role
            // would look correct in the editor and grant nothing.
            var catalogue = Permissions.All.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);

            foreach (var (role, permission, _) in AssetManagement.Server.Security.SystemRoleSeeder.DefaultGrants())
                Assert.True(catalogue.Contains(permission),
                    $"Default role '{role}' grants '{permission}', which is not in the permission catalogue.");
        }

        [Fact]
        public void Default_role_presets_do_not_scope_an_unscoped_permission()
        {
            // Scope is meaningless on a permission that is not about data ("change settings"), and
            // the seeder normalises those to All — so a preset asking for anything else is a mistake.
            var unscoped = Permissions.All.Where(d => !d.Scoped)
                .Select(d => d.Name).ToHashSet(StringComparer.Ordinal);

            foreach (var (role, permission, scope) in AssetManagement.Server.Security.SystemRoleSeeder.DefaultGrants())
                if (unscoped.Contains(permission))
                    Assert.True(scope == PermissionScope.All,
                        $"Default role '{role}' asks for '{permission}' at {scope}, but it is not data-scoped.");
        }

        /// <summary>
        /// What the role editor offers back as "Reset to recommended". The Employee set is the one
        /// that matters most: a role converted in July could hold manage rights it was never meant
        /// to, and resetting must leave it with self-service only.
        /// </summary>
        [Fact]
        public void The_recommended_employee_role_is_self_service_only()
        {
            var recommended = AssetManagement.Server.Security.SystemRoleSeeder.Recommended();

            Assert.Equal(
                new[] { (Permissions.Announcements.Read, PermissionScope.All), (Permissions.Dashboard.View, PermissionScope.Self) },
                recommended["employee"].OrderBy(g => g.Permission).ToArray());   // looked up by name, any case
            Assert.DoesNotContain(recommended["Employee"], g => g.Permission.EndsWith(".manage", StringComparison.Ordinal));
            Assert.False(recommended.ContainsKey("Admin"));   // full access by flag; there is no list to reset to
        }
    }
}
