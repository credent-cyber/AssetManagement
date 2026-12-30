using System.Diagnostics;
using AssetManagement.Server.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AssetManagement.Server.Pages
{
    [AllowAnonymous]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    [IgnoreAntiforgeryToken]
    public class SignInFailedModel : PageModel
    {
        public string RequestId { get; set; } = string.Empty;
        public string Category { get; set; } = ExternalAuthFailureHandler.CategoryUnknown;
        public string Guidance { get; set; } = string.Empty;

        public void OnGet([FromQuery] string? category, [FromQuery] string? traceId)
        {
            RequestId = !string.IsNullOrWhiteSpace(traceId)
                ? traceId
                : (Activity.Current?.Id ?? HttpContext.TraceIdentifier);

            Category = !string.IsNullOrWhiteSpace(category)
                ? category
                : ExternalAuthFailureHandler.CategoryUnknown;

            Guidance = Category switch
            {
                ExternalAuthFailureHandler.CategorySecretExpiredOrInvalid =>
                    "Action Required: The Microsoft Entra (Azure AD) client secret has expired or is invalid. Please create a new client secret under Azure App Registrations and update the server configuration.",

                ExternalAuthFailureHandler.CategoryCorrelationFailed =>
                    "Your sign-in session expired or browser security cookies could not be verified. Please check that third-party cookies are enabled, and try signing in again.",

                ExternalAuthFailureHandler.CategoryAccessDenied =>
                    "Sign-in was cancelled or denied by your identity provider. Please try again and complete the login prompt.",

                ExternalAuthFailureHandler.CategoryNetworkOrTimeout =>
                    "A network error or timeout occurred while contacting Microsoft identity services. Please check your internet connection and try again.",

                ExternalAuthFailureHandler.CategoryDatabaseError =>
                    "A temporary database error occurred while loading your profile. Please try again in a few moments.",

                ExternalAuthFailureHandler.CategoryUserOrRoleLoadingFailed =>
                    "Your account could not be verified in the staff directory. If you are a new employee, please contact HR or IT.",

                _ =>
                    "An unexpected error occurred during sign-in. Please provide the Request ID below to IT support if the issue persists."
            };
        }
    }
}
