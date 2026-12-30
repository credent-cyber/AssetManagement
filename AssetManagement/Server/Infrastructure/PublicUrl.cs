using System;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AssetManagement.Server.Infrastructure
{
    /// <summary>
    /// The address this deployment is reached at, for links that leave the building.
    ///
    /// These used to be built from <c>Request.Host</c> — whichever hostname the browser happened
    /// to use. That is fine until the application moves. When it moved from asset.credentinfotech.com
    /// to credenthr.credentinfotech.com, every onboarding invitation, reference request and password
    /// reset generated from a session on the old name carried the old name into somebody's inbox,
    /// and those links outlive the server they point at: the recipient opens the mail days later and
    /// gets a 503 from a host that no longer runs the app. The record is fine; the link is not.
    ///
    /// So the deployment's own configuration decides, not the request. <c>AppBaseUrl</c> is set in
    /// /etc/credent/credenthr.env and is authoritative; the request is only a fallback, for local
    /// development and for any host that has not set it.
    /// </summary>
    public static class PublicUrl
    {
        /// <summary>
        /// Absolute base URL with no trailing slash, e.g. <c>https://credenthr.credentinfotech.com</c>.
        /// Append paths with a leading slash.
        /// </summary>
        public static string Base(this HttpRequest request)
        {
            var config = request.HttpContext.RequestServices.GetService<IConfiguration>();

            var configured = Clean(config?["AppBaseUrl"])
                             ?? Clean(config?["ExternalApi:PublicAssetBaseUrl"]);

            if (configured is not null) return configured;

            // Nothing configured — fall back to the request, which is right for a developer running
            // on localhost and is the behaviour every caller had before.
            return $"{request.Scheme}://{request.Host}{request.PathBase}".TrimEnd('/');
        }

        /// <summary>Base URL plus a path, e.g. <c>Link(request, $"/reference-confirm/{stamp}")</c>.</summary>
        public static string Link(this HttpRequest request, string path) =>
            $"{request.Base()}/{path.TrimStart('/')}";

        private static string? Clean(string? value)
        {
            var trimmed = value?.Trim().TrimEnd('/');
            return string.IsNullOrEmpty(trimmed) ? null : trimmed;
        }
    }
}
