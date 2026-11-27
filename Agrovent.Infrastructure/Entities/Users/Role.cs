using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using AgroventInfrastructure.Entities.Base;

namespace AgroventInfrastructure.Entities.Users
{
    /// <summary>Роль пользователя (сквозная авторизация, AD нет).</summary>
    [Table("Roles")]
    public class Role : BaseEntity
    {
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }

        public virtual ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();
    }
}
