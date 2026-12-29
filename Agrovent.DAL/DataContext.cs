using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Agrovent.Infrastructure.Interfaces;
using AgroventInfrastructure.Interfaces.Entities.Components;
using AgroventInfrastructure.Interfaces.Entities;
using AgroventInfrastructure.Interfaces.Entities.Projects;
using AgroventInfrastructure.Interfaces.Entities.TechProcess;
using AgroventInfrastructure.Entities.Base;
using AgroventInfrastructure.Entities.Components;
using AgroventInfrastructure.Entities.Projects;
using AgroventInfrastructure.Entities.TechProcess;
using AgroventInfrastructure.Entities.Erp;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Entities.Release;
using AgroventInfrastructure.Entities.Users;

namespace Agrovent.DAL
{
    public class DataContext : DbContext
    {
        private readonly IConfiguration _configuration;
        
        #region DataSet
        public DbSet<Component> Components { get; set; }
        public DbSet<ComponentVersion> ComponentVersions { get; set; }
        public DbSet<ComponentProperty> ComponentProperties { get; set; }
        public DbSet<ComponentMaterial> ComponentMaterials { get; set; }
        public DbSet<AssemblyStructure> AssemblyStructures { get; set; }
        public DbSet<ComponentFile> ComponentFiles { get; set; }
        public DbSet<AvaArticleModel> AvaArticles { get; set; }
        public DbSet<Project> Projects { get; set; } 
        public DbSet<ProjectComponent> ProjectComponents { get; set; }
        public DbSet<UserEntity> Users { get; set; }

        public DbSet<Workstation> Workstations { get; set; }
        public DbSet<Operation> Operations { get; set; }
        public DbSet<TemplateOperation> TemplateOperations { get; set; }
        public DbSet<TechnologicalProcess> TechProcesses { get; set; }
        public DbSet<ComponentEditLock> ComponentEditLocks { get; set; }

        // --- Этап 1: ядро для BatchHelper / Dispatcher (SQL-скрипт 06 от 2026-11-20) ---
        public DbSet<ReleaseRecord> ReleaseRecords { get; set; }
        public DbSet<Job> Jobs { get; set; }
        public DbSet<ArtifactPlacement> ArtifactPlacements { get; set; }
        public DbSet<MachineFile> MachineFiles { get; set; }
        public DbSet<MachineFileEvent> MachineFileEvents { get; set; }
        public DbSet<Role> Roles { get; set; }
        public DbSet<UserRole> UserRoles { get; set; }
        public DbSet<SyncState> SyncStates { get; set; }
        public DbSet<ErpBomMirror> ErpBomMirror { get; set; }
        public DbSet<ErpLabourMirror> ErpLabourMirror { get; set; }

        // --- Этап 2.6: очередь ручного разбора автосопоставления (SQL-скрипт 08 от 2026-11-26) ---
        public DbSet<ArticleMatchQueue> ArticleMatchQueue { get; set; }

        #endregion

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            if (!optionsBuilder.IsConfigured)
            {
                var connectionString = _configuration?.GetConnectionString("DefaultConnection");
                optionsBuilder.UseNpgsql(connectionString);
            }
        }
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);


            // Версии компонентов - уникальная комбинация ComponentId + Version
            modelBuilder.Entity<ComponentVersion>()
                .HasIndex(cv => new { cv.ComponentId, cv.Version })
                .IsUnique();

            // Папка компонента в хранилище
            modelBuilder.Entity<Component>()
                .HasIndex(c => c.StorageGuid)
                .IsUnique();

            // Компоненты - уникальный PartNumber
            modelBuilder.Entity<Component>()
                .HasIndex(c => c.PartNumber)
                .IsUnique();
            // Связи
            modelBuilder.Entity<Component>()
                .HasMany(c => c.Versions)
                .WithOne(cv => cv.Component)
                .HasForeignKey(cv => cv.ComponentId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Component>()
                .Property(e => e.PartNumber)
                .HasDefaultValueSql("get_next_formatted_part_number()")
                .ValueGeneratedOnAdd();

            modelBuilder.Entity<ComponentVersion>()
                .HasMany(cv => cv.Properties)
                .WithOne(p => p.ComponentVersion)
                .HasForeignKey(p => p.ComponentVersionId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ComponentVersion>()
                .HasOne(cv => cv.Material)
                .WithOne(m => m.ComponentVersion)
                .HasForeignKey<ComponentMaterial>(m => m.ComponentVersionId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ComponentVersion>()
                .HasMany(cv => cv.Files)
                .WithOne(f => f.ComponentVersion)
                .HasForeignKey(f => f.ComponentVersionId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ComponentVersion>()
                .HasOne(cv => cv.Component)
                .WithMany(c => c.Versions)
                .HasForeignKey(cv => cv.ComponentId);

            // Структура сборки - самореференциальная связь
            modelBuilder.Entity<AssemblyStructure>(entity =>
            {
                // Связь с версией сборки
                entity.HasOne(a => a.ParentComponentVersion)
                    .WithMany()
                    .HasForeignKey(a => a.ParentComponentVersionId)
                    .OnDelete(DeleteBehavior.Cascade);

                // Связь с версией компонента
                entity.HasOne(a => a.ChildComponentVersion)
                    .WithMany()
                    .HasForeignKey(a => a.ChildComponentVersionId)
                    .OnDelete(DeleteBehavior.Cascade);

                // Индексы
                entity.HasIndex(a => a.ChildComponentVersionId);
                entity.HasIndex(a => a.ParentComponentVersionId);
            });

            // Индекс для быстрого поиска структуры по сборке
            modelBuilder.Entity<AssemblyStructure>()
                .HasIndex(a => a.ParentComponentVersionId);

            // Индекс для быстрого поиска где используется компонент
            modelBuilder.Entity<AssemblyStructure>()
                .HasIndex(a => a.ChildComponentVersionId);

            modelBuilder.Entity<AvaArticleModel>()
                .HasKey(a => a.Article);

            // Связь ComponentVersion с AvaArticle
            modelBuilder.Entity<ComponentVersion>()
                .HasOne(cv => cv.AvaArticle)
                .WithMany()
                .HasForeignKey(cv => cv.AvaArticleArticle)
                .OnDelete(DeleteBehavior.Restrict);

           modelBuilder.Entity<Operation>(entity =>
            {
                entity.HasIndex(o => o.TechnologicalProcessId);
                entity.HasIndex(o => new { o.TechnologicalProcessId, o.SequenceNumber })
                    .IsUnique();
            });

            // Конфигурация для Project и ProjectComponent
            modelBuilder.Entity<Project>()
                .HasMany(p => p.Children)
                .WithOne(p => p.Parent)
                .HasForeignKey(p => p.ParentId)
                .OnDelete(DeleteBehavior.Cascade); // Удалять дочерние при удалении родителя

            modelBuilder.Entity<ProjectComponent>()
                .HasOne(pc => pc.Project)
                .WithMany(p => p.ProjectComponents)
                .HasForeignKey(pc => pc.ProjectId)
                .OnDelete(DeleteBehavior.Cascade); // Удалять связь при удалении проекта

            modelBuilder.Entity<ProjectComponent>()
                .HasOne(pc => pc.ComponentVersion)
                .WithMany(cv => cv.ProjectComponents) // Предполагаем, что в ComponentVersion есть ProjectComponents
                .HasForeignKey(pc => pc.ComponentVersionId)
                .OnDelete(DeleteBehavior.Cascade); // Удалять связь при удалении компонента

            // Если в ComponentVersion нет ProjectComponents, добавьте его:
            modelBuilder.Entity<ComponentVersion>()
                .HasMany(cv => cv.ProjectComponents) // Добавляем навигационное свойство
                .WithOne(pc => pc.ComponentVersion)
                .HasForeignKey(pc => pc.ComponentVersionId);

            // Связь ComponentVersion с User (пользователь, сохранивший версию)
            modelBuilder.Entity<ComponentVersion>()
                .HasOne(cv => cv.SavedByUser)
                .WithMany(u => u.SavedComponentVersions)
                .HasForeignKey(cv => cv.SavedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            // --- Техпроцессы ---
            modelBuilder.Entity<Workstation>(entity =>
            {
                entity.HasKey(w => w.Id);
                entity.HasMany(d => d.TemplateOperations)
                    .WithOne(p => p.Workstation)
                    .HasForeignKey(d => d.WorkstationId)
                    .OnDelete(DeleteBehavior.ClientSetNull)
                    .HasConstraintName("FK_TemplateOperation_Workstation");
            });

            modelBuilder.Entity<TechnologicalProcess>(entity =>
            {
                entity.HasOne(d => d.Component)
                    .WithOne(p => p.TechnologicalProcess)
                    .HasForeignKey<TechnologicalProcess>(d => d.PartNumber)
                    .HasPrincipalKey<Component>(p => p.PartNumber)
                    .OnDelete(DeleteBehavior.ClientSetNull) 
                    .HasConstraintName("FK_TechnologicalProcess_Component");

            });

            modelBuilder.Entity<Operation>(entity => 
            {
                entity.HasOne(d => d.TechnologicalProcess)
                    .WithMany(p => p.Operations) 
                    .HasForeignKey(d => d.TechnologicalProcessId)
                    .OnDelete(DeleteBehavior.ClientSetNull) 
                    .HasConstraintName("FK_Operation_TechnologicalProcess");
            });

            modelBuilder.Entity<TemplateOperation>(entity =>
            {
                entity.HasOne(d => d.Workstation)
                    .WithMany(p => p.TemplateOperations)
                    .HasForeignKey(d => d.WorkstationId)
                    .OnDelete(DeleteBehavior.ClientSetNull)
                    .HasConstraintName("FK_TemplateOperation_Workstation");
            });
            modelBuilder.Entity<ComponentEditLock>()
                .HasIndex(l => l.ComponentId)
                .IsUnique();                       // гарантия "двое не возьмут" на уровне БД
            modelBuilder.Entity<ComponentEditLock>()
                .HasOne(l => l.Component).WithMany().HasForeignKey(l => l.ComponentId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<ComponentEditLock>()
                .HasOne(l => l.User).WithMany().HasForeignKey(l => l.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            // --- Этап 1: ядро для BatchHelper / Dispatcher (SQL-скрипт 06 от 2026-11-20) ---
            // Таблицы созданы вручную SQL-скриптом; миграции не используем.

            // Enum-ы во всех новых таблицах хранятся строками (text в БД).
            modelBuilder.Entity<ReleaseRecord>(entity =>
            {
                entity.Property(r => r.Action).HasConversion<string>();
                entity.HasIndex(r => r.ComponentVersionId);
                entity.HasIndex(r => r.CreatedAt);
                entity.HasOne(r => r.ComponentVersion)
                    .WithMany()
                    .HasForeignKey(r => r.ComponentVersionId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(r => r.User)
                    .WithMany()
                    .HasForeignKey(r => r.UserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<Job>(entity =>
            {
                entity.Property(j => j.Type).HasConversion<string>();
                entity.Property(j => j.Status).HasConversion<string>();
                entity.Property(j => j.Payload).HasColumnType("jsonb");
                // Выборка очереди: следующие Pending по приоритету и времени (частичный индекс).
                entity.HasIndex(j => new { j.Priority, j.CreatedAt })
                    .HasFilter("\"Status\" = 'Pending'")
                    .HasDatabaseName("IX_Jobs_Pending");
                entity.HasIndex(j => j.ComponentVersionId);
                entity.HasOne(j => j.ComponentVersion)
                    .WithMany()
                    .HasForeignKey(j => j.ComponentVersionId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(j => j.ReleaseRecord)
                    .WithMany()
                    .HasForeignKey(j => j.ReleaseRecordId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            modelBuilder.Entity<ArtifactPlacement>(entity =>
            {
                entity.Property(p => p.Target).HasConversion<string>();
                entity.Property(p => p.State).HasConversion<string>();
                entity.HasIndex(p => new { p.ComponentFileId, p.Target, p.Path }).IsUnique();
                entity.HasIndex(p => p.State);
                entity.HasOne(p => p.ComponentFile)
                    .WithMany()
                    .HasForeignKey(p => p.ComponentFileId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // --- Зеркало общей папки GEO/DXF и журнал действий FileWatcher ---
            modelBuilder.Entity<MachineFile>(entity =>
            {
                entity.Property(f => f.LastEventType).HasConversion<string>();
                entity.HasIndex(f => f.PathKey).IsUnique();
                entity.HasIndex(f => f.PartNumber);
                entity.HasIndex(f => f.ComponentId);
                entity.HasIndex(f => f.IsPresent);
                entity.HasOne(f => f.Component)
                    .WithMany()
                    .HasForeignKey(f => f.ComponentId)
                    .OnDelete(DeleteBehavior.SetNull);
                entity.HasOne(f => f.ComponentVersion)
                    .WithMany()
                    .HasForeignKey(f => f.ComponentVersionId)
                    .OnDelete(DeleteBehavior.SetNull);
                entity.HasOne(f => f.ComponentFile)
                    .WithMany()
                    .HasForeignKey(f => f.ComponentFileId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            modelBuilder.Entity<MachineFileEvent>(entity =>
            {
                entity.Property(e => e.EventType).HasConversion<string>();
                entity.HasIndex(e => e.MachineFileId);
                entity.HasIndex(e => e.ObservedAt);
                entity.HasIndex(e => e.JobId);
                entity.HasOne(e => e.MachineFile)
                    .WithMany()
                    .HasForeignKey(e => e.MachineFileId)
                    .OnDelete(DeleteBehavior.SetNull);
                entity.HasOne(e => e.Job)
                    .WithMany()
                    .HasForeignKey(e => e.JobId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            // Авторизация: логин уникален, NULL разрешён, пока логины не заполнены всем.
            modelBuilder.Entity<UserEntity>()
                .HasIndex(u => u.Login)
                .IsUnique()
                .HasFilter("\"Login\" IS NOT NULL")
                .HasDatabaseName("UX_Users_Login");

            modelBuilder.Entity<UserRole>(entity =>
            {
                entity.HasKey(ur => new { ur.UserId, ur.RoleId });
                entity.HasOne(ur => ur.User)
                    .WithMany(u => u.UserRoles)
                    .HasForeignKey(ur => ur.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(ur => ur.Role)
                    .WithMany(r => r.UserRoles)
                    .HasForeignKey(ur => ur.RoleId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<SyncState>()
                .Property(s => s.Source).HasConversion<string>();

            modelBuilder.Entity<ErpBomMirror>(entity =>
            {
                entity.Property(b => b.ComplId).ValueGeneratedNever();  // PK приходит из ERP
                entity.HasIndex(b => b.Article);
                entity.HasIndex(b => b.ArticleIn);
            });

            modelBuilder.Entity<ErpLabourMirror>(entity =>
            {
                entity.Property(l => l.LabourId).ValueGeneratedNever(); // PK приходит из ERP
                entity.HasIndex(l => l.Article);
                entity.HasIndex(l => l.PartNumber);
            });

            // --- Этап 2.6: очередь ручного разбора автосопоставления ---
            modelBuilder.Entity<ArticleMatchQueue>(entity =>
            {
                entity.Property(q => q.Reason).HasConversion<string>();
                entity.Property(q => q.Status).HasConversion<string>();
                entity.Property(q => q.Candidates).HasColumnType("jsonb");
                entity.HasIndex(q => q.Status);
                entity.HasIndex(q => q.ComponentId);
                entity.HasOne(q => q.Component)
                    .WithMany()
                    .HasForeignKey(q => q.ComponentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

        }


        public DataContext()
        {
                
        }

        public DataContext(IConfiguration configuration)
        {
            _configuration = configuration;
        }
    }
}
