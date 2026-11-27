using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Обработчик задания очереди Jobs. Регистрируется в DI как Scoped;
    /// JobWorker строит мапу "тип -> обработчик" из IEnumerable&lt;IJobHandler&gt; внутри scope задания.
    /// </summary>
    public interface IJobHandler
    {
        /// <summary>Тип задания, который обрабатывает этот обработчик.</summary>
        AGR_JobType_e Type { get; }

        /// <summary>
        /// Выполнить задание. Успех — просто вернуться; ошибка — бросить исключение
        /// (<see cref="FatalJobException"/>, если повторять попытку бессмысленно).
        /// </summary>
        Task HandleAsync(Job job, CancellationToken ct);
    }
}
