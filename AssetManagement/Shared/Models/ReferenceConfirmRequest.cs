using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AssetManagement.Dto.Models
{
    public class ReferenceConfirmRequest
    {
        public string SecurityStamp { get; set; } = "";
        public bool IsJoined { get; set; }
        public bool IsNotJoining { get; set; }
        public DateTime? NewTentativeDate { get; set; }
    }
}