using System.Text.Json;
using AgroventInfrastructure.Enums;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Payload задания UpdatePlacement (jsonb в Jobs.Payload) — этап 2.4.
    /// {"componentVersionId": N} — разместить файлы версии (StorageModel/StorageDrawing);
    /// {"componentFileId": N, "target": "Production"} — точечно один файл.
    /// target: "Production" | "Machine" (регистронезависимо, по умолчанию Production).
    /// </summary>
    public class UpdatePlacementPayload
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

        /// <summary>Разместить все зарегистрированные файлы хранилища этой версии.</summary>
        public int? ComponentVersionId { get; set; }

        /// <summary>Точечный режим: разместить один ComponentFile.</summary>
        public int? ComponentFileId { get; set; }

        /// <summary>Целевая папка: "Production" | "Machine". Пусто — Production.</summary>
        public string? Target { get; set; }

        #region METHODS
        /// <summary>Цель размещения; пустое/незнакомое значение трактуется как Production.</summary>
        public AGR_PlacementTarget_e GetTarget()
            => Enum.TryParse<AGR_PlacementTarget_e>(Target, ignoreCase: true, out var target)
                ? target
                : AGR_PlacementTarget_e.Production;

        public static UpdatePlacementPayload Parse(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload))
                return new UpdatePlacementPayload();
            try
            {
                return JsonSerializer.Deserialize<UpdatePlacementPayload>(payload, JsonOptions)
                       ?? new UpdatePlacementPayload();
            }
            catch (JsonException)
            {
                // Невалидный Payload — пустой: обработчик упадёт фатально с понятным текстом.
                return new UpdatePlacementPayload();
            }
        }
        #endregion
    }
}
