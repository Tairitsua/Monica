# Monica.ApplicationModel

`Monica.ApplicationModel` is the thin contract assembly that domain and protocol projects reference without pulling in `Monica.Repository`, `Monica.WebApi`, `Monica.Authority`, Entity Framework Core, or JWT handlers.

Its contract types keep the owning feature's namespace on purpose. `Repository/`, `WebApi/`, and `Authority/` here declare `Monica.Repository.*`, `Monica.WebApi.*`, and `Monica.Authority.*`, so a consumer writes the same `using` regardless of which assembly holds the type, as with Microsoft's `*.Abstractions` packages. Do not rename these namespaces to `Monica.ApplicationModel.*`: the split between namespace and assembly is the design.
