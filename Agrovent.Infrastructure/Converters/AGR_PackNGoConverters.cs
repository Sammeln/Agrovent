using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace AgroventInfrastructure.AGR_Converters
{
    /// <summary>Преобразует числовой отступ (AGR_PackNGoNodeVM.Indent) в Thickness с левым отступом -
    /// используется для визуального отображения вложенности строк дерева в DataGrid.</summary>
    public class AGR_IndentToMarginConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var indent = value is double d ? d : 0;
            return new Thickness(indent, 0, 0, 0);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>Отображает символ раскрытия/сворачивания узла дерева ("▼"/"▶") по значению IsExpanded.</summary>
    public class AGR_ExpandGlyphConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is bool isExpanded && isExpanded ? "\u25BC" : "\u25B6";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
    /// <summary>
    /// Конвертер ширины колонок для "таблицы в дереве" (AGR_PackNGoWindow).
    ///
    /// 1) Binding:      Columns.XxxWidth (double)              -> GridLength
    /// 2) MultiBinding: Columns.NameWidth (double) + Level (int) -> GridLength,
    ///    где ширина уменьшается на отступ уровня вложенности, чтобы
    ///    колонки после "Имени" были выровнены на всех уровнях дерева.
    /// </summary>
    public class AGR_TreeColumnWidthConverter : IValueConverter, IMultiValueConverter
    {
        /// <summary>Отступ одного уровня во встроенном шаблоне TreeViewItem (px).</summary>
        public double IndentPerLevel { get; set; } = 19;

        /// <summary>Минимальная ширина колонки, чтобы её не схлопнуло и за границу можно было потянуть.</summary>
        public double MinColumnWidth { get; set; } = 20;

        // ---------- Binding ----------
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (!TryToDouble(value, out double width))
                return Binding.DoNothing;

            return new GridLength(Math.Max(MinColumnWidth, width), GridUnitType.Pixel);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();

        // ---------- MultiBinding: [0] = ширина, [1] = уровень ----------
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values == null || values.Length == 0 || !TryToDouble(values[0], out double width))
                return Binding.DoNothing;

            double level = 0;
            if (values.Length > 1)
                TryToDouble(values[1], out level);

            double result = width - level * IndentPerLevel;
            return new GridLength(Math.Max(MinColumnWidth, result), GridUnitType.Pixel);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();

        private static bool TryToDouble(object value, out double result)
        {
            result = 0;
            if (value == null || value == DependencyProperty.UnsetValue)
                return false;

            try
            {
                result = System.Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return !double.IsNaN(result) && !double.IsInfinity(result);
            }
            catch
            {
                return false;
            }
        }
    }
}
