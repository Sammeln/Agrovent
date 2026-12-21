using System;
using AgroventInfrastructure.Enums;

namespace AgroventInfrastructure.Helpers
{
    public static class AGR_ComponentDbStateResolver
    {
        public static AGR_ComponentDbState_e Resolve(
            bool isSaved,
            int version,
            int maxVersion,
            AGR_EditState_e editState,
            string? currentGeometryFingerprint,
            string? savedGeometryFingerprint)
        {
            if (!isSaved || maxVersion <= 0)
                return AGR_ComponentDbState_e.Local;

            // Явное взятие на редактирование означает новую ещё не сохранённую версию,
            // даже если геометрия пока не изменилась.
            if (editState == AGR_EditState_e.EditingByMe)
                return AGR_ComponentDbState_e.Updated;

            if (version > 0 && version < maxVersion)
                return AGR_ComponentDbState_e.Obsolete;

            if (version > maxVersion)
                return AGR_ComponentDbState_e.Updated;

            // До миграции отпечаток может отсутствовать: тогда используем номер версии.
            if (!string.IsNullOrWhiteSpace(currentGeometryFingerprint)
                && !string.IsNullOrWhiteSpace(savedGeometryFingerprint)
                && !string.Equals(currentGeometryFingerprint, savedGeometryFingerprint, StringComparison.Ordinal))
            {
                return AGR_ComponentDbState_e.Updated;
            }

            return AGR_ComponentDbState_e.Equal;
        }
    }
}
