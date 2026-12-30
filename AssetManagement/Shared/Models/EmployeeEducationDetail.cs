using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AssetManagement.Dto.Models
{
    /// <summary>
    /// Structured education record for an employee. One row per qualification level
    /// (10th, 12th, Graduation, Post Graduation). Modeled on the EmployeeInsurance
    /// child-collection precedent (plain EmployeeId, no back-reference navigation).
    /// </summary>
    public class EmployeeEducationDetail : BaseEntity
    {
        [Required]
        public int EmployeeId { get; set; }

        public QualificationLevel Level { get; set; }

        public string InstitutionName { get; set; } = string.Empty;

        public string PercentageOrCgpa { get; set; } = string.Empty;

        public string PassingYear { get; set; } = string.Empty;

        /// <summary>Stored file name of the uploaded marksheet/certificate in EmployeesZone.</summary>
        public string? CertificateFile { get; set; }
    }

    /// <summary>Fixed education levels, declared in ascending display order.</summary>
    public enum QualificationLevel
    {
        Tenth,
        Twelfth,
        Graduation,
        PostGraduation
    }

    /// <summary>Whether the employee is a fresher or has prior work experience.</summary>
    public enum EmploymentType
    {
        Fresher,
        Experienced
    }
}
