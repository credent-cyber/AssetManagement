
using AssetManagement.DataContext.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;


namespace AssetManagement.DataContext
{
    public class AuthDbContext : IdentityDbContext<ApplicationUser, ApplicationRole, Guid>
    {
        /// <summary>Permission grants per role. The authorization system.</summary>
        public DbSet<RolePermission> RolePermissions { get; set; }

        public DbSet<UserPermission> UserPermissions { get; set; } // Add this DbSet

        public AuthDbContext(DbContextOptions<AuthDbContext> options)
            : base(options)
        {
        }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            // Deleting a role takes its grants with it — a grant with no role is not a lesser
            // grant, it is an orphan that would silently accumulate.
            builder.Entity<RolePermission>()
                .HasOne(rp => rp.Role)
                .WithMany()
                .HasForeignKey(rp => rp.RoleId)
                .OnDelete(DeleteBehavior.Cascade);

            // A role holds a permission at exactly one scope. Two rows for the same pair would
            // make the effective scope depend on row order.
            builder.Entity<RolePermission>()
                .HasIndex(rp => new { rp.RoleId, rp.Permission })
                .IsUnique();

            // Configure UserPermission relationships if needed
            // Example:
            // builder.Entity<UserPermission>()
            //     .HasOne(up => up.User)
            //     .WithMany()
            //     .HasForeignKey(up => up.UserId)
            //     .IsRequired();
        }
    }
}
