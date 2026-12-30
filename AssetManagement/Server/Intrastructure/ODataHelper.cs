
namespace AssetManagement.Server.Intrastructure
{
    using Microsoft.AspNetCore.OData;
    using Microsoft.OData.Edm;
    using Microsoft.OData.ModelBuilder;
    using AssetManagement.Dto;
    using AssetManagement.Dto.Models;
    using Microsoft.AspNetCore.Authorization;
    public static class ODataHelper
    {
        public static IMvcBuilder AddODataControllers(this IMvcBuilder builder)
        {
            return builder.AddOData(option =>
            {
                option.Select();
                option.Expand();
                option.Filter();
                option.OrderBy();
                option.Count();
                option.SetMaxTop(100000);
                option.SkipToken();
                option.AddRouteComponents("Odata", GetModel());
            });
        }
        [Authorize]
        private static IEdmModel GetModel()
        {
            ODataConventionModelBuilder builder = new ODataConventionModelBuilder();
            builder.EntitySet<Details>("Details");
            builder.EntitySet<Company>("Company");
            builder.EntitySet<Allocation>("ExternalAllocation");
            builder.EntitySet<Employee>("Employee");
            builder.EntitySet<Asset>("Asset");
            builder.EntitySet<Asset>("Asset");
            builder.EntitySet<Asset>("ExternalAsset");
            builder.EntitySet<Allocation>("Allocation");
            builder.EntitySet<AllocationLog>("Report");
            builder.EntitySet<EmployeeOnboardingDto>("EmployeeOnboarding");
            builder.EntitySet<CertificateGenerationRecord>("CertificateGenerationRecord");
            builder.EntityType<CertificateGenerationRecord>()
                .Property(record => record.EmployeeName);
            builder.EntityType<CertificateGenerationRecord>()
                .Property(record => record.EmployeeCode);
            builder.EntityType<CertificateGenerationRecord>()
                .Property(record => record.CompanyCode);
            builder.EntityType<CertificateGenerationRecord>()
                .Property(record => record.CertificateType);
            builder.EntitySet<GeneratedLetter>("GeneratedLetter");
            builder.EntityType<GeneratedLetter>().Property(l => l.EmployeeName);
            builder.EntityType<GeneratedLetter>().Property(l => l.EmployeeCode);
            builder.EntityType<GeneratedLetter>().Property(l => l.CompanyCode);
            builder.EntityType<GeneratedLetter>().Property(l => l.LetterTypeText);
            builder.EntityType<GeneratedLetter>().Property(l => l.StatusText);
            return builder.GetEdmModel();
        }
    }

    
}
