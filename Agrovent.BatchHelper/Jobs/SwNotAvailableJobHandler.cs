using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Заглушка для SW-зависимых типов (ConvertDrawing, ConvertModel, ConvertGlb, WriteGeo):
    /// SolidWorks на ВМ нет до этапа 2.3, поэтому задание сразу уходит в Failed с понятной ошибкой.
    /// Один экземпляр на тип — регистрируется в DI фабрикой с конкретным AGR_JobType_e.
    /// </summary>
    public class SwNotAvailableJobHandler : IJobHandler
    {
        #region CTOR
        public SwNotAvailableJobHandler(AGR_JobType_e type)
        {
            Type = type;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type { get; }
        #endregion

        #region METHODS
        public Task HandleAsync(Job job, CancellationToken ct)
        {
            throw new FatalJobException(
                $"Тип задания '{Type}' требует SolidWorks; на ВМ он не установлен. " +
                "Обработчик появится на этапе 2.3 (решение о размещении SW ещё не принято).");
        }
        #endregion
    }
}
