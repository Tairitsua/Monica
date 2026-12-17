using System.Globalization;
using Monica.Office.Excel.Annotations;
using Monica.Office.Excel.Models;
using Monica.Office.Excel.Models.Internal;
using Monica.Office.Excel.Services.Support;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace Monica.Office.Excel.Providers.Npoi
{   
    /// <summary>
    /// NPOI Excel export implementation
    /// </summary>
    /// <remarks>
    /// Initializes a new instance.
    /// </remarks>
    internal class NpoiExcelExportBase(INpoiCellStyleSupport npoiCellStyleSupport, INpoiWorkbookSupport npoiWorkbookSupport) : ExcelExportProviderBase<IWorkbook, ISheet, IRow, ICell, ICellStyle>
    {
        protected override IWorkbook GetWorkbook(ExcelExportOptions options)
        {
            if (options.ExcelType.Equals(ExcelTypeEnum.Xlsx))
            {
                return new XSSFWorkbook();
            }
            else
            {
                return new HSSFWorkbook();
            }
        }

        protected override ISheet CreateSheet(IWorkbook workbook, ExcelExportOptions options)
        {
            return workbook.CreateSheet(options.SheetName);
        }

        protected override ICell CreateCell(IWorkbook workbook, ISheet sheet, int rowIndex, int columnIndex)
        {
            var row = sheet.GetRow(rowIndex);
            if (row == null)
            {
                row = sheet.CreateRow(rowIndex);
            }
            return row.CreateCell(columnIndex);
        }

        protected override void SetCellValue(IWorkbook workbook, ISheet sheet, ICell cell, Type valueType, object? value)
        {
            if (value != null)
            {
                var underlyingType = Nullable.GetUnderlyingType(valueType) ?? valueType;
                if (!underlyingType.IsEnum && Type.GetTypeCode(underlyingType) is >= TypeCode.SByte and <= TypeCode.Decimal)
                {
                    cell.SetCellValue(value.GetTypedValue<double>());
                }
                else if (underlyingType == typeof(DateTime))
                {
                    var date = value.GetTypedValue<DateTime>();
                    if (date == default)
                    {
                        cell.SetCellValue(date.ToString(CultureInfo.CurrentCulture));
                    }
                    else
                    {
                        cell.SetCellValue(date);
                    }
                }
                else if (underlyingType == typeof(TimeSpan))
                {
                    cell.SetCellValue(value.GetTypedValue<DateTime>().ToString(CultureInfo.CurrentCulture));
                }
                else if (underlyingType == typeof(bool))
                {
                    cell.SetCellValue(value.GetTypedValue<bool>());
                }
                else
                {
                    cell.SetCellValue(value.ToString());
                }
            }
        }

        protected override ICellStyle CreateHeaderStyleAndFont<TExportDto>(IWorkbook workbook, ISheet worksheet, HeaderStyleAttribute styleAttr, HeaderFontAttribute fontAttr)
        {
            return npoiCellStyleSupport.SetHeaderCellStyleAndFont(workbook, styleAttr, fontAttr);
        }

        protected override ICellStyle CreateDataStyleAndFont<TExportDto>(IWorkbook workbook, ISheet worksheet, DataStyleAttribute styleAttr, DataFontAttribute fontAttr)
        {
            return npoiCellStyleSupport.SetDataCellStyleAndFont(workbook, styleAttr, fontAttr);
        }

        protected override void SetHeaderCellStyleAndFont<TExportDto>(IWorkbook workbook, ISheet worksheet, ICell cell,
            ExcelCellStyleOutput<ICellStyle, HeaderStyleAttribute, HeaderFontAttribute> cellStyleInfo)
        {
            cell.CellStyle = cellStyleInfo.CellStyle;
        }

        protected override void SetDataCellStyleAndFont<TExportDto>(IWorkbook workbook, ISheet worksheet, ICell cell, ExcelCellStyleOutput<ICellStyle, DataStyleAttribute, DataFontAttribute> cellStyleInfo)
        {
            cell.CellStyle = cellStyleInfo.CellStyle;
        }

        protected override void SetColumnWidth(IWorkbook workbook, ISheet sheet, int columnIndex, int columnSize, bool columnAutoSize)
        {
            npoiWorkbookSupport.SetColumnWidth(sheet, columnIndex, columnSize, columnAutoSize);
        }

        protected override void SetRowHeight(IWorkbook workbook, ISheet worksheet, int rowIndex, short rowHeight)
        {
            npoiWorkbookSupport.SetRowHeight(worksheet, worksheet.GetRow(rowIndex), rowHeight);
        }

        protected override void SetMergedRegion(IWorkbook workbook, ISheet worksheet, int fromRowIndex, int toRowIndex,
            int fromColumnIndex, int toColumnIndex)
        {
            npoiWorkbookSupport.MergedRegion(worksheet, fromRowIndex, toRowIndex, fromColumnIndex, toColumnIndex);
        }

        protected override string GetCellAddress(IWorkbook workbook, ISheet worksheet, int rowIndex,int columnIndex)
        {
            return npoiWorkbookSupport.GetCellAddress(rowIndex, columnIndex);
        }

        protected override void SetCellFormula(IWorkbook workbook, ISheet worksheet, ICell cell, string cellFormula)
        {
            cell.SetCellFormula(cellFormula);
        }

        protected override byte[] GetAsByteArray(IWorkbook workbook, ISheet sheet)
        {
            return npoiWorkbookSupport.GetAsByteArray(workbook);
        }

    }
}
