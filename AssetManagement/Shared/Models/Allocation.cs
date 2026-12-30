using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AssetManagement.Dto.Models
{
    public class Allocation : IValidatableObject
    {
        public int Id { get; set; }
        public string Key { get; set; } = string.Empty;

        [Required]
        public DateTime IssueDate { get; set; } = DateTime.Now;

        [Required]
        public AllocationType AllocationType { get; set; }

        [IssueTillRequiredIfTempory]
        public DateTime ? IssueTill { get; set; } 

        public DateTime? ReturnDate { get; set; }

        public int CompanyId { get; set; }

        [Required]
        public string? CompanyCode { get; set; }

        [Required]
        public string? AssetType { get; set; }

        [Required]
        public int? AssetId { get; set; }
        public string? AssetModel { get; set; }

        [Required]
        public int? EmployeeId { get; set; }

        public string EmployeeName { get; set; } = string.Empty;

        public string EmployeeEmail { get; set; } = string.Empty;
        public string ?EmployeeCompanyCode { get; set; }

        public bool Checkbox { get; set; }

        [ForeignKey("CompanyId")]
        public virtual Company? Company { get; set; }

        [ForeignKey("AssetId")]
        public virtual Asset? Asset { get; set; }

        [ForeignKey("EmployeeId")]
        public virtual Employee? Employee { get; set; }

        public Responce Responce { get; set; }

        public string Comment { get; set; } = string.Empty;

        public bool IsApproved { get; set; }
        public string ReturnUrl { get; set; } = string.Empty;
        [NotMapped]
        public string BaseUrl { get; set; } = string.Empty;
        public bool IsVerified { get; set; }

        /// <summary>
        /// A return date is a whole day from the issue day up to today (IST). The Un-allocate
        /// dialog checks it before sending, and the server checks it again before saving it.
        /// An allocation issued in the future — both transfers issue theirs for tomorrow — can be
        /// returned today, or a transfer made by mistake could not be undone until the next day.
        /// </summary>
        public static bool IsValidReturnDate(DateTime issueDate, DateTime returnDate)
        {
            var today = AssetManagement.Shared.Helpers.IndianStandardTime.Now.Date;
            return returnDate.Date >= EarliestReturnDate(issueDate, today) && returnDate.Date <= today;
        }

        /// <summary>The first day an allocation can be returned on: its issue day, or today if that is later.</summary>
        public static DateTime EarliestReturnDate(DateTime issueDate, DateTime today) =>
            issueDate.Date > today.Date ? today.Date : issueDate.Date;

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (AllocationType == AllocationType.Temporary && IssueTill == null)
            {
                yield return new ValidationResult("This field is required for temporary allocation", new[] { nameof(IssueTill) });
            }
        }
    }

    public class IssueTillRequiredIfTemporyAttribute : ValidationAttribute
    {
        protected override ValidationResult IsValid(object value, ValidationContext validationContext)
        {
            var allocation = (Allocation)validationContext.ObjectInstance;
            if (allocation.AllocationType == AllocationType.Temporary && value == null)
            {
                return new ValidationResult("This field is required for temporary allocation", new[] { nameof(allocation.IssueTill) });
            }
            return ValidationResult.Success;
        }
    }

    public enum Responce
    {       
        Approved = 1,
        Reject,
        Pending,
        NotShared
    }
}
