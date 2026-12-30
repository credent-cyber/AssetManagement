using System;
using System.Net.Http;
using AssetManagement.Server.Auth;
using Xunit;

namespace AssetManagement.Tests
{
    public class ExternalAuthFailureHandlerTests
    {
        [Fact]
        public void Categorize_Identifies_Expired_Microsoft_Client_Secret()
        {
            var ex = new Exception("Response status code does not indicate success: 400 (Bad Request). Error: {\"error\":\"invalid_client\",\"error_description\":\"AADSTS7000222: The provided client secret keys for app 'ab34deba-f294-4103-995f-0f93546acb2e' are expired. Visit the Azure portal to create new keys for your app: https://aka.ms/NewClientSecret\"}");

            var (category, safeDetail) = ExternalAuthFailureHandler.Categorize(ex);

            Assert.Equal(ExternalAuthFailureHandler.CategorySecretExpiredOrInvalid, category);
            Assert.Contains("invalid or expired", safeDetail, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret keys", safeDetail, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Categorize_Identifies_Invalid_Client_Secret()
        {
            var ex = new Exception("AADSTS7000215: Invalid client secret is provided.");

            var (category, safeDetail) = ExternalAuthFailureHandler.Categorize(ex);

            Assert.Equal(ExternalAuthFailureHandler.CategorySecretExpiredOrInvalid, category);
        }

        [Fact]
        public void Categorize_Identifies_Correlation_Failed()
        {
            var ex = new Exception("Correlation failed.");

            var (category, safeDetail) = ExternalAuthFailureHandler.Categorize(ex);

            Assert.Equal(ExternalAuthFailureHandler.CategoryCorrelationFailed, category);
            Assert.Contains("cookie", safeDetail, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Categorize_Identifies_Access_Denied_When_User_Cancels()
        {
            var ex = new Exception("access_denied: The user canceled the authentication process.");

            var (category, safeDetail) = ExternalAuthFailureHandler.Categorize(ex);

            Assert.Equal(ExternalAuthFailureHandler.CategoryAccessDenied, category);
        }

        [Fact]
        public void Categorize_Identifies_HttpRequestException_As_Network_Error()
        {
            var ex = new HttpRequestException("The SSL connection could not be established or timed out.");

            var (category, safeDetail) = ExternalAuthFailureHandler.Categorize(ex);

            Assert.Equal(ExternalAuthFailureHandler.CategoryNetworkOrTimeout, category);
        }

        [Fact]
        public void Categorize_Identifies_Database_Exceptions()
        {
            var ex = new Exception("Unable to connect to any of the specified MySQL hosts or database timeout.");

            var (category, safeDetail) = ExternalAuthFailureHandler.Categorize(ex);

            Assert.Equal(ExternalAuthFailureHandler.CategoryDatabaseError, category);
        }

        [Fact]
        public void Categorize_Identifies_User_Or_Role_Resolution_Failure()
        {
            var ex = new InvalidOperationException("Failed to load user roles from directory.");

            var (category, safeDetail) = ExternalAuthFailureHandler.Categorize(ex);

            Assert.Equal(ExternalAuthFailureHandler.CategoryUserOrRoleLoadingFailed, category);
        }

        [Fact]
        public void Categorize_Handles_Null_And_Unknown_Exceptions()
        {
            var (catNull, _) = ExternalAuthFailureHandler.Categorize(null);
            Assert.Equal(ExternalAuthFailureHandler.CategoryUnknown, catNull);

            var (catUnknown, _) = ExternalAuthFailureHandler.Categorize(new ArgumentOutOfRangeException("test"));
            Assert.Equal(ExternalAuthFailureHandler.CategoryUnknown, catUnknown);
        }

        [Fact]
        public void Categorize_Never_Echoes_Secret_Tokens_Or_Auth_Codes()
        {
            const string sensitiveCode = "1.AXIANAGSzy0V9kK7zAz5bmsBCLreNKuU8gNBmV8Pk1Rqyy4AKRYAA.BQABBAIAAAD";
            const string secretVal = "SuperSecretValue123456";
            var ex = new Exception($"Failure with code {sensitiveCode} and secret {secretVal} expired");

            var (category, safeDetail) = ExternalAuthFailureHandler.Categorize(ex);

            Assert.Equal(ExternalAuthFailureHandler.CategorySecretExpiredOrInvalid, category);
            Assert.DoesNotContain(sensitiveCode, safeDetail);
            Assert.DoesNotContain(secretVal, safeDetail);
        }
    }
}
