using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Xarial.XCad.Base;
using Xarial.XCad.Data;

namespace Agrovent.Infrastructure.Extensions
{
    public static class AGR_IXPropertyRepoExtension
    {
        public static IXProperty? AGR_TryGetProp(this IXPropertyRepository repo, string propertyName)
        {
            if (repo is null) return null;
            try
            {
                IXProperty xProperty = repo.GetOrPreCreate(propertyName);
                if (!xProperty.IsCommitted) xProperty.Commit(CancellationToken.None);
                return xProperty;
            }
            catch (Exception)
            {
                //MessageBox.Show(ex.Message.ToString());
                throw;
            }
        }

        /// <summary>Значение свойства или null, если свойства нет. В отличие от AGR_TryGetProp не создаёт свойство.</summary>
        public static string? AGR_TryReadProp(this IXPropertyRepository repo, string propertyName)
        {
            if (repo is null) return null;
            return repo.TryGet(propertyName, out var prop) ? prop.Value?.ToString() : null;
        }

        /// <summary>
        /// «Обозначение» (этап 6.4): живёт на вкладке Custom файла (её читает и add-in развёрток).
        /// Непустое значение в активной конфигурации важнее Custom: значит, файл ещё не перенесён, и именно оно
        /// попало в БД/ERP, а в Custom у старых файлов бывает посторонний номер. После переноса (сеттер PartNumber,
        /// миграция) свойство из конфигураций удалено, и читается Custom. Тот же приоритет у AGR_PropertiesFingerprint.
        /// Если Custom отличается от конфигурации, он перезаписывается значением конфигурации, чтобы посторонний номер
        /// не остался в файле (его читает add-in развёрток). Из конфигураций свойство здесь не удаляется: у них могут быть
        /// разные значения, удаление делает сеттер PartNumber / миграция.
        /// </summary>
        public static string AGR_ReadPartNumber(this Xarial.XCad.Documents.IXDocument3D doc)
        {
            var name = AgroventInfrastructure.Enums.AGR_PropertyNames.Partnumber;
            var fileLevel = doc.Properties.AGR_TryReadProp(name)?.Trim() ?? "";
            var configLevel = doc.Configurations.Active?.Properties.AGR_TryReadProp(name)?.Trim();
            if (string.IsNullOrWhiteSpace(configLevel)) return fileLevel;

            if (!string.Equals(fileLevel, configLevel, StringComparison.Ordinal))
            {
                try
                {
                    var prop = doc.Properties.AGR_TryGetProp(name);
                    if (prop != null) prop.Value = configLevel;
                }
                catch (Exception)
                {
                    // Запись best-effort: чтение не должно падать из-за неё, значение вернём из конфигурации.
                }
            }
            return configLevel;
        }

        /// <summary>
        /// «Обозначение» пишется на вкладку Custom файла и удаляется из ВСЕХ конфигураций (как миграция),
        /// чтобы в файле осталось одно значение. COMException не перехватывается.
        /// </summary>
        public static void AGR_WritePartNumberToFile(this Xarial.XCad.SolidWorks.Documents.ISwDocument3D doc, string value)
        {
            var name = AgroventInfrastructure.Enums.AGR_PropertyNames.Partnumber;
            var prop = doc.Properties.AGR_TryGetProp(name);
            if (prop != null) prop.Value = value;

            if (doc.Model.GetConfigurationNames() is object[] configs)
            {
                foreach (var config in configs.OfType<string>())
                {
                    var mgr = doc.Model.Extension.get_CustomPropertyManager(config);
                    if (mgr?.GetNames() is object[] names
                        && names.OfType<string>().Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                        mgr.Delete2(name);
                }
            }
        }
    }
}
