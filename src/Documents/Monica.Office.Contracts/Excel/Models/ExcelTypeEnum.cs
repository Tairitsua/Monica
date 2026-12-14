namespace Monica.Office.Excel.Models;

/// <summary>File format requested for an Excel export.</summary>
public enum ExcelTypeEnum
{
    /// <summary>Excel 2007 and later (.xlsx, application/vnd.openxmlformats-officedocument.spreadsheetml.sheet).</summary>
    Xlsx = 0,

    /// <summary>Excel 97–2003 (.xls, application/vnd.ms-excel).</summary>
    Xls = 1
}
