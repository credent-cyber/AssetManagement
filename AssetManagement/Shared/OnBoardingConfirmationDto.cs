using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AssetManagement.Dto
{
    public class OnBoardingConfirmationDto
    {
        public int Id { get; set; }

        /// <summary>
        /// The key from the candidate's link. This is what identifies the record: the endpoint is
        /// anonymous, and Id is sequential, so an Id alone let anyone confirm — and read — anyone.
        /// </summary>
        public string Key { get; set; } = string.Empty;

        public string EmailId { get; set; }
        public string Name { get; set; }
        public string Desigation { get; set; }

        public string JoinStatus { get; set; }
        public string Reason { get; set; } = string.Empty;
        public DateTime TempDateOfJoin { get; set; } = DateTime.MinValue;
    }
}
