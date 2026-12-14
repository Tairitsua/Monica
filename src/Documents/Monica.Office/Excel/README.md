# Excel import and export

Reference only `Monica.Office.Contracts` from DTO projects that use Excel annotations, `ExcelHeaderRequest` or `ExcelTypeEnum`. Their namespaces remain `Monica.Office.Excel.Annotations` and `Monica.Office.Excel.Models`. Rebuild consumers after the assembly change. No provider or registration is needed for these contracts.

For import or export, reference `Monica.Office` and select an Excel provider in the host's `AddMonica` callback. This example uses NPOI with an existing host builder.

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

builder.AddMonica(monica => monica.AddExcel().UseNpoi());
```

For EPPlus, select `UseEpPlus()` in place of `UseNpoi()`. Both providers register `IExcelImporter` and `IExcelExporter` from `Monica.Office.Excel.Abstractions` as singletons.

Inject the services into the caller. This example checks the import result before exporting the rows to a new workbook.

```csharp
using System.ComponentModel;
using Monica.Office.Excel.Abstractions;
using Monica.Office.Excel.Models;

public sealed class OrderRow
{
    [DisplayName("Order")]
    public string Number { get; set; } = string.Empty;
}

public sealed class OrderWorkbook(IExcelImporter importer, IExcelExporter exporter)
{
    public async Task<byte[]> CopyAsync(Stream source)
    {
        var sheets = await importer.ImportAsync<OrderRow>(source);
        sheets.CheckError();
        var rows = sheets.GetValidData()?.ToArray() ?? [];
        return await exporter.ExportAsync(rows);
    }
}
```

See [ExcelDemo.cs](ExcelDemo.cs) for sheet selection, validation modes and column selection. To report export progress, pass a `TaskProgress` instance as the `taskProgress` argument to `ExportAsync`.

## Acknowledgement

This module builds on [EasyExcel](https://github.com/ygr757326/EasyExcel) by [@ygr757326](https://github.com/ygr757326), originally distributed under the MIT License.
