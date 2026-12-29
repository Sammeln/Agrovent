using Agrovent.BatchHelper.Options;
using Agrovent.BatchHelper.Services;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;
using Microsoft.Extensions.Options;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>Полная сверка GEO/DXF: восстанавливает события, пропущенные FileWatcher.</summary>
    public sealed class SyncMachineFilesJobHandler : IJobHandler
    {
        private readonly MachineFileIndexService _machineFiles;
        private readonly PlacementOptions _options;
        private readonly ILogger<SyncMachineFilesJobHandler> _logger;

        #region CTOR
        public SyncMachineFilesJobHandler(MachineFileIndexService machineFiles,
            IOptions<PlacementOptions> options, ILogger<SyncMachineFilesJobHandler> logger)
        {
            _machineFiles = machineFiles;
            _options = options.Value;
            _logger = logger;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.SyncMachineFiles;
        #endregion

        #region METHODS
        public async Task HandleAsync(Job job, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(_options.MachineRoot))
                throw new FatalJobException("SyncMachineFiles: не настроен Placements:MachineRoot");

            var result = await _machineFiles.ReconcileAsync(_options.MachineRoot, job.Id, ct);
            _logger.LogInformation(
                "SyncMachineFiles: файлов {Scanned}, обновлено {Indexed}, без изменений {Unchanged}, пропало {Missing}",
                result.Scanned, result.Indexed, result.Unchanged, result.Missing);
        }
        #endregion
    }
}
