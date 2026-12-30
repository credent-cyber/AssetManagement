using AssetManagement.DataContext.Models;
using AssetManagement.Dto.Directory;
using Microsoft.AspNetCore.Identity;
using Microsoft.Graph;

namespace AssetManagement.Server.Service.Integration
{
    /// <summary>
    /// Reads and imports users from Microsoft Entra (Azure AD) via Graph.
    ///
    /// Deliberately builds its client from <see cref="GraphConfigService.CreateClient"/> — the same
    /// app-only credentials the mail sender uses. That is the point of the request: one Graph
    /// registration, many services. Adding a feature here needs no new secret, only that the
    /// existing registration holds the User.Read.All application permission.
    /// </summary>
    public class GraphDirectoryService
    {
        private readonly GraphConfigService _graph;
        private readonly UserManager<ApplicationUser> _users;
        private readonly RoleManager<ApplicationRole> _roles;
        private readonly ILogger<GraphDirectoryService> _logger;

        public GraphDirectoryService(
            GraphConfigService graph,
            UserManager<ApplicationUser> users,
            RoleManager<ApplicationRole> roles,
            ILogger<GraphDirectoryService> logger)
        {
            _graph = graph;
            _users = users;
            _roles = roles;
            _logger = logger;
        }

        public async Task<DirectoryListResult> ListUsersAsync(string? search, int max = 100)
        {
            if (!_graph.GraphConfigured)
                return new DirectoryListResult { Configured = false, Error = "Microsoft Graph is not configured. Set it up under Integrations." };

            max = Math.Clamp(max, 1, 200);

            try
            {
                var client = _graph.CreateClient();

                var request = client.Users.Request()
                    .Select("id,displayName,mail,userPrincipalName,jobTitle,department,accountEnabled")
                    .Top(max);

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var term = OData(search.Trim());
                    request = request.Filter(
                        $"startswith(displayName,'{term}') or startswith(mail,'{term}') or startswith(userPrincipalName,'{term}')");
                }

                var users = new List<DirectoryUserDto>();
                var page = await request.GetAsync();

                while (page is not null)
                {
                    foreach (var u in page)
                    {
                        users.Add(new DirectoryUserDto
                        {
                            Id = u.Id ?? string.Empty,
                            DisplayName = u.DisplayName ?? string.Empty,
                            Mail = u.Mail,
                            UserPrincipalName = u.UserPrincipalName,
                            JobTitle = u.JobTitle,
                            Department = u.Department,
                            AccountEnabled = u.AccountEnabled ?? false
                        });
                        if (users.Count >= max) break;
                    }

                    if (users.Count >= max || page.NextPageRequest is null) break;
                    page = await page.NextPageRequest.GetAsync();
                }

                await MarkExistingAsync(users);

                return new DirectoryListResult { Configured = true, Users = users };
            }
            catch (ServiceException ex)
            {
                _logger.LogError(ex, "Graph user listing failed ({Code}).", ex.Error?.Code);
                return new DirectoryListResult
                {
                    Configured = true,
                    Error = ex.Error?.Code == "Authorization_RequestDenied"
                        ? "The Microsoft Graph app registration is missing the User.Read.All application permission (with admin consent)."
                        : $"Microsoft Graph returned an error: {ex.Error?.Message ?? ex.Message}"
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Graph user listing failed.");
                return new DirectoryListResult { Configured = true, Error = "Could not reach Microsoft Graph. Check the credentials under Integrations." };
            }
        }

        /// <summary>
        /// Creates an app account for each selected directory user and puts them in a role.
        ///
        /// Accounts are passwordless: imported users sign in with Microsoft SSO, which the app
        /// already supports, so there is no password to invent or leak. An email that already has
        /// an account is skipped, never duplicated or silently re-roled.
        /// </summary>
        public async Task<ImportUsersResult> ImportAsync(ImportUsersRequest request)
        {
            var result = new ImportUsersResult();

            var role = string.IsNullOrWhiteSpace(request.Role) ? "User" : request.Role.Trim();
            if (!await _roles.RoleExistsAsync(role))
            {
                foreach (var email in request.Emails.Distinct(StringComparer.OrdinalIgnoreCase))
                    result.Outcomes.Add(new ImportUserOutcome { Email = email, Result = "failed", Detail = $"Role '{role}' does not exist." });
                return result;
            }

            foreach (var email in request.Emails.Select(e => e?.Trim()).Where(e => !string.IsNullOrWhiteSpace(e)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var outcome = new ImportUserOutcome { Email = email! };

                if (await _users.FindByEmailAsync(email!) is not null)
                {
                    outcome.Result = "exists";
                    result.Outcomes.Add(outcome);
                    continue;
                }

                var user = new ApplicationUser
                {
                    UserName = email!,
                    Email = email!,
                    EmailConfirmed = true,   // it came from the directory, not self-asserted
                    IsActive = true
                };

                // No password: sign-in is via Microsoft SSO. A passwordless account cannot use the
                // local login form, which is exactly right for a directory-provisioned user.
                var created = await _users.CreateAsync(user);
                if (!created.Succeeded)
                {
                    outcome.Result = "failed";
                    outcome.Detail = created.Errors.FirstOrDefault()?.Description;
                    result.Outcomes.Add(outcome);
                    continue;
                }

                var roled = await _users.AddToRoleAsync(user, role);
                outcome.Result = roled.Succeeded ? "created" : "failed";
                if (!roled.Succeeded) outcome.Detail = roled.Errors.FirstOrDefault()?.Description;
                result.Outcomes.Add(outcome);
            }

            _logger.LogInformation(
                "Directory import: {Created} created, {Skipped} existing, {Failed} failed into role {Role}.",
                result.Created, result.Skipped, result.Failed, role);

            return result;
        }

        private async Task MarkExistingAsync(List<DirectoryUserDto> users)
        {
            foreach (var u in users)
                if (!string.IsNullOrWhiteSpace(u.Email))
                    u.AlreadyInApp = await _users.FindByEmailAsync(u.Email) is not null;
        }

        /// <summary>Escapes a value for an OData string literal — a single quote is doubled.</summary>
        private static string OData(string value) => value.Replace("'", "''");
    }
}
