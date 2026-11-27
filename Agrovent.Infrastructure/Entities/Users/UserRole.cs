using System.ComponentModel.DataAnnotations.Schema;
using AgroventInfrastructure.Entities.Base;

namespace AgroventInfrastructure.Entities.Users
{
    /// <summary>Связь пользователь — роль. Составной PK (UserId, RoleId) задаётся в DataContext.</summary>
    [Table("UserRoles")]
    public class UserRole
    {
        public int UserId { get; set; }
        [ForeignKey(nameof(UserId))]
        public virtual UserEntity User { get; set; } = null!;

        public int RoleId { get; set; }
        [ForeignKey(nameof(RoleId))]
        public virtual Role Role { get; set; } = null!;
    }
}
