using Agrovent.BatchHelper.Services;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>Обработка одного события GEO/DXF: хеш, зеркало и Placement.</summary>
    public sealed class IndexMachineFileJobHandler : IJobHandler
    {
        private readonly MachineFileIndexService _machineFiles;

        #region CTOR
        public IndexMachineFileJobHandler(MachineFileIndexService machineFiles)
        {
            _machineFiles = machineFiles;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.IndexMachineFile;
        #endregion

        #region METHODS
        public Task HandleAsync(Job job, CancellationToken ct)
            => _machineFiles.IndexAsync(job, ct);
        #endregion
    }
}
