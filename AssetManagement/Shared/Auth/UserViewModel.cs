using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AssetManagement.Dto.Auth
{
    public class UserViewModel
    {
        public Guid Id { get; set; }

        // Nullable because Identity's own columns are: UserName and Email are optional on
        // ApplicationUser, and Role comes from a subquery that returns nothing for an account with
        // no role assigned. Declaring them non-nullable only moved the null somewhere quieter.
        public string? UserName { get; set; }
        public string? Email { get; set; }
        public string? Role { get; set; }
        public bool IsActive { get; set; }
        public bool AllowSsoLogin { get; set; }
    }
}
