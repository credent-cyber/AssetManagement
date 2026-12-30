using AssetManagement.DataContext;
using AssetManagement.Server;
using AssetManagement.Server.Security;
using AssetManagement.Server.Service.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Builds the <see cref="ReportingLineService"/> the leave and attendance engines now take.
    ///
    /// They used to take <see cref="EmployeeHierarchy"/>, which is a one-argument construction; this
    /// one needs SharePoint and configuration to exist even though neither is touched by a Team
    /// scope walk. No Graph credentials are configured, so the SharePoint half never reaches the
    /// network.
    /// </summary>
    internal static class TestReportingLines
    {
        public static ReportingLineService For(AppDbContext db)
        {
            var config = new ConfigurationBuilder().Build();
            return new ReportingLineService(
                db,
                new EmployeeHierarchy(db),
                new SharePointService(config, new GraphConfigService(db, config)),
                config,
                NullLogger<ReportingLineService>.Instance);
        }
    }
}
