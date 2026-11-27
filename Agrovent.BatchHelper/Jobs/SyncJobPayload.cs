using System.Text.Json;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Payload заданий синхронизации (jsonb в Jobs.Payload).
    /// Пустой Payload = режим по умолчанию для типа (инкремент для классификатора,
    /// полная выгрузка для состава/трудоёмкостей).
    /// Примеры: {"full": true}, {"article": 12345}, {"article": 12345, "cascade": false}.
    /// </summary>
    public class SyncJobPayload
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

        /// <summary>Принудительная полная сверка (классификатор; состав/трудоёмкости и так полные без article).</summary>
        public bool Full { get; set; }

        /// <summary>Ручной запуск по одному артикулу (состав, трудоёмкости).</summary>
        public int? Article { get; set; }

        /// <summary>Состав: true — обновить каскадно все вложенные подсборки/детали вниз по дереву.</summary>
        public bool Cascade { get; set; } = true;

        #region METHODS
        public static SyncJobPayload Parse(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload))
                return new SyncJobPayload();
            return JsonSerializer.Deserialize<SyncJobPayload>(payload, JsonOptions) ?? new SyncJobPayload();
        }
        #endregion
    }
}
