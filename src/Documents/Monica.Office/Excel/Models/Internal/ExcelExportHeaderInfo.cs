using System.ComponentModel;
using System.Reflection;

namespace Monica.Office.Excel.Models.Internal
{
    /// <summary>
    /// Exported Excel header information.
    /// </summary>
    internal class ExcelExportHeaderInfo
    {
        private DefaultValueAttribute? _defaultValue;
        private bool _defaultValueResolved;

        /// <summary>
        /// Associated property.
        /// </summary>
        public required PropertyInfo PropertyInfo { get; init; }

        /// <summary>
        /// Displayed header name.
        /// </summary>
        public required string HeaderName { get; set; }

        /// <summary>
        /// Dynamic export settings.
        /// </summary>
        public ExcelHeaderRequest? Option { get; set; }

        /// <summary>
        /// Resolves the attribute once per exported column and reads its value for each null cell.
        /// </summary>
        public object? GetDefaultValue()
        {
            if (!_defaultValueResolved)
            {
                _defaultValue = PropertyInfo.GetCustomAttribute<DefaultValueAttribute>();
                _defaultValueResolved = true;
            }

            return _defaultValue?.Value;
        }
    }
    /// <summary>
    /// Exported Excel header information together with its data settings.
    /// </summary>
    internal record ExcelExportHeaderInfoBundle<TCellStyle, THeaderStyleAttr, THeaderFontAttr, TDataStyleAttr, TDataFontAttr>(ExcelExportHeaderInfo Header)
        where THeaderStyleAttr : Attribute
        where THeaderFontAttr : Attribute
        where TDataStyleAttr : Attribute
        where TDataFontAttr : Attribute
    {
        public ExcelCellStyleOutput<TCellStyle, THeaderStyleAttr, THeaderFontAttr>? HeaderStyle { get; init; } 
        public ExcelCellStyleOutput<TCellStyle, TDataStyleAttr, TDataFontAttr>? DataStyle { get; init; } 
    }
}
