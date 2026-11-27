using System.Text;

namespace Agrovent.BatchHelper.Services
{
    /// <summary>
    /// Нормализация обозначения для сопоставления PartNumber (PDM) с VCSHIPPERCODE (ERP):
    /// кириллические омоглифы -> латиница, схлопывание пробелов, верхний регистр.
    /// Ведущие нули НЕ трогаем: форматы в PDM и ERP совпадают (документ 05, раздел 2).
    /// </summary>
    public static class PartNumberNormalizer
    {
        private static readonly Dictionary<char, char> CyrillicToLatin = new()
        {
            ['А'] = 'A', ['В'] = 'B', ['Е'] = 'E', ['К'] = 'K', ['М'] = 'M', ['Н'] = 'H',
            ['О'] = 'O', ['Р'] = 'P', ['С'] = 'C', ['Т'] = 'T', ['У'] = 'Y', ['Х'] = 'X',
            ['а'] = 'A', ['в'] = 'B', ['е'] = 'E', ['к'] = 'K', ['м'] = 'M', ['н'] = 'H',
            ['о'] = 'O', ['р'] = 'P', ['с'] = 'C', ['т'] = 'T', ['у'] = 'Y', ['х'] = 'X'
        };

        #region METHODS
        /// <summary>Нормализованная форма; пустой ввод -> пустая строка (не null).</summary>
        public static string Normalize(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var builder = new StringBuilder(value.Length);
            var pendingSpace = false;

            foreach (var raw in value.Trim())
            {
                if (char.IsWhiteSpace(raw))
                {
                    pendingSpace = true;
                    continue;
                }
                if (pendingSpace && builder.Length > 0)
                    builder.Append(' ');
                pendingSpace = false;

                var c = CyrillicToLatin.TryGetValue(raw, out var latin) ? latin : raw;
                builder.Append(char.ToUpperInvariant(c));
            }

            return builder.ToString();
        }
        #endregion
    }
}
