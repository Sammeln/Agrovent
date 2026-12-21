using System;
using System.Globalization;
using System.Windows.Data;
using AgroventInfrastructure.Enums;

namespace AgroventInfrastructure.AGR_Converters
{
    public class AGR_ComponentDbStateImageConverter : IValueConverter
    {
        private const string ResourceRoot = "pack://application:,,,/Agrovent;component/Resources/DbStateImages/";

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var fileName = value is AGR_ComponentDbState_e state
                ? state switch
                {
                    AGR_ComponentDbState_e.Equal => "State_equal.png",
                    AGR_ComponentDbState_e.Obsolete => "State_obsolete.png",
                    AGR_ComponentDbState_e.Updated => "State_updated.png",
                    _ => "State_local.png"
                }
                : "State_local.png";

            return ResourceRoot + fileName;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
