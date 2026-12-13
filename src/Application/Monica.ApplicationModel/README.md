# Monica.ApplicationModel

`Monica.ApplicationModel` is the thin contract assembly that domain and protocol projects reference without pulling in `Monica.Repository`, `Monica.WebApi`, `Monica.Authority`, Entity Framework Core, or JWT handlers.

Commands, queries, result requests and permission-bit data use `Monica.ApplicationModel.Abstractions`. Endpoint, HTTP contract and permission-bit annotations use `Monica.ApplicationModel.Annotations`; `ApiTransaction` uses `Monica.ApplicationModel.Models`. Handlers, execution policies and host generation configuration stay in `Monica.Application`.

Some feature contracts keep their owning namespace on purpose. `Repository/`, `WebApi/`, and `Authority/` here declare `Monica.Repository.*`, `Monica.WebApi.*`, and `Monica.Authority.*`, so a consumer writes the same `using` regardless of which assembly holds the type, as with Microsoft's `*.Abstractions` packages. Do not rename these namespaces to `Monica.ApplicationModel.*`: the split between namespace and assembly is the design.
