namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Фатальная ошибка обработчика: повторные попытки бессмысленны,
    /// задание сразу переводится в Failed (без расхода оставшихся MaxAttempts).
    /// </summary>
    public class FatalJobException : Exception
    {
        public FatalJobException(string message) : base(message)
        {
        }
    }
}
