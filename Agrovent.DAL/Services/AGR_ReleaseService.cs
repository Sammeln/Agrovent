namespace Agrovent.DAL.Services
{
    using System;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using AgroventInfrastructure.Entities.Base;
    using AgroventInfrastructure.Entities.Jobs;
    using AgroventInfrastructure.Entities.Release;
    using AgroventInfrastructure.Enums;
    using AgroventInfrastructure.Interfaces;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;

    /// <summary>
    /// Журнал выпусков (таблица ReleaseRecords, этап 2.5): фиксация событий экспорта
    /// из техредактора (Excel-отчёты в ERP, экспорт файлов) и команды SW (CopyFilesToProd).
    /// Гранулярность — только корневая версия изделия (решение KN 2026-11-27).
    ///
    /// Ошибки записи журнала НЕ пробрасываются вызывающему: экспорт не должен падать
    /// из-за журнала. Методы возвращают Id записи или null при сбое (текст — в логе).
    /// </summary>
    public interface IAGR_ReleaseService
    {
        /// <summary>Записать событие выпуска для версии. Возвращает Id ReleaseRecord или null при сбое.</summary>
        Task<int?> RecordAsync(int componentVersionId, AGR_ReleaseAction_e action, CancellationToken ct = default);

        /// <summary>ExportToProduction: ReleaseRecord + задание UpdatePlacement для той же версии
        /// (Priority 100, ReleaseRecordId — связка для чек-листа Dispatcher).
        /// Задание ставится, даже если запись журнала не удалась (тогда без ReleaseRecordId).</summary>
        Task<int?> RecordProductionAsync(int componentVersionId, CancellationToken ct = default);
    }

    public class AGR_ReleaseService : IAGR_ReleaseService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IAGR_User _currentUser;
        private readonly ILogger<AGR_ReleaseService> _logger;

        // Кэш Id пользователя и защита от параллельного find-or-create (как в AGR_EditLockService).
        private readonly SemaphoreSlim _userGate = new(1, 1);
        private int? _userId;

        public AGR_ReleaseService(IServiceScopeFactory scopeFactory, IAGR_User currentUser,
            ILogger<AGR_ReleaseService> logger)
        {
            _scopeFactory = scopeFactory;
            _currentUser = currentUser;
            _logger = logger;
        }

        public async Task<int?> RecordAsync(int componentVersionId, AGR_ReleaseAction_e action,
            CancellationToken ct = default)
        {
            try
            {
                var userId = await GetCurrentUserIdAsync(ct);

                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<DataContext>();

                var record = new ReleaseRecord
                {
                    ComponentVersionId = componentVersionId,
                    Action = action,
                    UserId = userId
                };
                db.ReleaseRecords.Add(record);
                await db.SaveChangesAsync(ct);

                _logger.LogInformation(
                    "ReleaseRecord #{Id}: версия {VersionId}, {Action}, пользователь {UserId}",
                    record.Id, componentVersionId, action, userId);
                return record.Id;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Не удалось записать ReleaseRecord (версия {VersionId}, {Action}) — экспорт не прерван",
                    componentVersionId, action);
                return null;
            }
        }

        public async Task<int?> RecordProductionAsync(int componentVersionId, CancellationToken ct = default)
        {
            var releaseId = await RecordAsync(componentVersionId, AGR_ReleaseAction_e.ExportToProduction, ct);
            await EnqueueUpdatePlacementAsync(componentVersionId, releaseId, ct);
            return releaseId;
        }

        /// <summary>Задание BatchHelper на обновление папки производства для версии (этап 2.4).</summary>
        private async Task EnqueueUpdatePlacementAsync(int componentVersionId, int? releaseRecordId,
            CancellationToken ct)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<DataContext>();

                db.Jobs.Add(new Job
                {
                    Type = AGR_JobType_e.UpdatePlacement,
                    // Формат payload — как у UpdatePlacementJobHandler: {"componentVersionId": N}
                    Payload = JsonSerializer.Serialize(new { componentVersionId }),
                    ComponentVersionId = componentVersionId,
                    ReleaseRecordId = releaseRecordId,
                    Priority = 100 // ручные/событийные — раньше плановых (150)
                });
                await db.SaveChangesAsync(ct);

                _logger.LogInformation(
                    "Поставлено задание UpdatePlacement для версии {VersionId} (ReleaseRecord {ReleaseId})",
                    componentVersionId, releaseRecordId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Не удалось поставить задание UpdatePlacement для версии {VersionId}",
                    componentVersionId);
            }
        }

        /// <summary>Id текущего пользователя: find-or-create по ФИО из конфигурации (как AGR_EditLockService).</summary>
        private async Task<int> GetCurrentUserIdAsync(CancellationToken ct)
        {
            if (_userId.HasValue) return _userId.Value;

            await _userGate.WaitAsync(ct);
            try
            {
                if (_userId.HasValue) return _userId.Value;

                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<DataContext>();

                var user = await db.Users.FirstOrDefaultAsync(u =>
                    u.FirstName == _currentUser.FirstName
                    && u.LastName == _currentUser.LastName
                    && u.Patronymic == _currentUser.Patronymic, ct);

                if (user == null)
                {
                    user = new UserEntity
                    {
                        FirstName = _currentUser.FirstName,
                        LastName = _currentUser.LastName,
                        Patronymic = _currentUser.Patronymic
                    };
                    db.Users.Add(user);
                    await db.SaveChangesAsync(ct);
                }

                _userId = user.Id;
                return user.Id;
            }
            finally { _userGate.Release(); }
        }
    }
}
