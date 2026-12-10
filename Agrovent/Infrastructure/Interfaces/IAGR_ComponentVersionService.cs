using System;
using System.Collections.Generic;
using System.Text;
using AgroventInfrastructure.Interfaces.Components.Base;
using System.Threading.Tasks;
using Agrovent.ViewModels.Components;
using AgroventInfrastructure.Interfaces.Entities.Components;
using AgroventInfrastructure.Entities.Components;

namespace Agrovent.Infrastructure.Interfaces
{
    public interface IAGR_ComponentVersionService
    {
        Task<bool> CheckAndSaveComponentAsync(IAGR_BaseComponent component);
        Task<bool> CheckAndSaveAssemblyAsync(AGR_AssemblyComponentVM assembly);
        Task<ComponentVersion?> GetComponentVersionAsync(string partNumber, int version);
        Task<Component> CreateNewComponent(IAGR_BaseComponent component);
        Task<bool> CreateNewComponents(List<IAGR_BaseComponent> components);

        // Дополнительные методы (опционально)
        Task<ComponentVersion?> GetLatestComponentVersionAsync(string partNumber);
        Task<List<AssemblyStructure>> GetAssemblyStructureAsync(string assemblyPartNumber, int version);
        Task CopyFilesToStorageAsync(IAGR_BaseComponent rootComponent);
        /// <summary>Копирование файлов в папку производства. true = CopyDocument выполнен без ошибок
        /// (используется командой для фиксации ReleaseRecord, этап 2.5).</summary>
        Task<bool> CopyFilesToProdAsync(IAGR_BaseComponent rootComponent);
        
    }
}