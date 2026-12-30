using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AssetManagement.Dto.Models
{
    public class EmployeeFilesMapping : BaseEntity
    {

        public int EmployeeId { get; set; } 
        public string AadhaarFile { get; set; } = string.Empty;
        public string PanFile { get; set; } = string.Empty;
        public string BankPassbookFile { get; set; } = string.Empty;
        public string CertificateFile { get; set; } = string.Empty;
        public string ProfilePhotoFile { get; set; } = string.Empty;
        public string ResumeFile { get; set; } = string.Empty;

        // Last 3 months' payslips (for Experienced employees).
        public string Payslip1File { get; set; } = string.Empty;
        public string Payslip2File { get; set; } = string.Empty;
        public string Payslip3File { get; set; } = string.Empty;

        [ForeignKey("EmployeeId")]
        public virtual Employee? Employee { get; set;}
    }

    /// <summary>
    /// The documents an employee uploads for themselves on the anonymous /emp/{key} form.
    ///
    /// It carries the SecurityStamp from their emailed link instead of an employee id. The
    /// id-keyed endpoints these replace were closed for a reason: the row names the Aadhaar, PAN,
    /// bank-passbook and certificate filenames, those files are served as static content, and a
    /// sequential id meant anyone could walk 1..N and collect every employee's documents.
    /// </summary>
    public class EmployeeSelfFilesRequest
    {
        public string Key { get; set; } = string.Empty;

        public EmployeeFilesMapping Files { get; set; } = new();
    }
}
