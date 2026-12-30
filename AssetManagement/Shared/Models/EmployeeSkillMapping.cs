using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AssetManagement.Dto.Models
{
    public class EmployeeSkillMapping : BaseEntity
    {
        public int EmployeeId { get; set; }
        public int EmployeeSkillId { get; set; }
        public string Skill { get; set; } = string.Empty;
    }

    /// <summary>
    /// The skills an employee picks for themselves on the anonymous /emp/{key} form.
    ///
    /// It carries the SecurityStamp out of the emailed link rather than an employee id: the stamp
    /// is unguessable and an id is not, and on an endpoint with no login the difference is whether
    /// the caller can only write their own row or anybody's.
    /// </summary>
    public class EmployeeSelfSkillsRequest
    {
        public string Key { get; set; } = string.Empty;

        public List<int> SkillIds { get; set; } = new();
    }
}
