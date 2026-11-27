using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AgroventInfrastructure.Entities.Components;
using AgroventInfrastructure.Interfaces.Entities;
using AgroventInfrastructure.Interfaces.Entities.Components;

namespace AgroventInfrastructure.Entities.Base
{
    public class UserEntity : BaseEntity
    {
        public string FirstName { get; set; }
        public string LastName { get; set; }
        public string Patronymic { get; set; }

        public string Initials
        {
            get
            {
                var initials = "";
                if (!string.IsNullOrEmpty(LastName))
                    initials += LastName + " ";

                if (!string.IsNullOrEmpty(FirstName))
                    initials += FirstName[0] + ".";

                if (!string.IsNullOrEmpty(Patronymic))
                    initials += Patronymic[0] + ".";

                return initials.Trim();
            }
        }

        public string FullName
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(LastName))
                    parts.Add(LastName);
                if (!string.IsNullOrEmpty(FirstName))
                    parts.Add(FirstName);
                if (!string.IsNullOrEmpty(Patronymic))
                    parts.Add(Patronymic);

                return string.Join(" ", parts);
            }
        }

        // --- Авторизация (этап 1, 2026-11-20). AD нет — свои учётные записи. ---
        // NULL допускается, пока логины не заполнены всем пользователям (уникальный индекс с фильтром).
        public string? Login { get; set; }
        public string? PasswordHash { get; set; }

        // Навигационное свойство
        public virtual ICollection<ComponentVersion> SavedComponentVersions { get; set; } = new List<ComponentVersion>();

        // Роли пользователя (сквозная авторизация всех модулей)
        public virtual ICollection<AgroventInfrastructure.Entities.Users.UserRole> UserRoles { get; set; }
            = new List<AgroventInfrastructure.Entities.Users.UserRole>();
    }
}
