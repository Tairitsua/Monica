# Monica order API template

Use the .NET 10 SDK to create a small HTTP API in an empty directory.

```bash
dotnet new install Monica.Templates@1.0.0-rc.16
dotnet new monica-orders --name Acme.Orders
cd Acme.Orders
dotnet run --project Acme.Orders.Api -- --urls http://127.0.0.1:5276
```

In a second terminal, follow the generated `README.md` to create an order with `POST /orders`. Use `data.id` from the 201 response in `GET /orders/{id}`. The demo endpoints are unauthenticated. Restarting the host clears all orders.

- `Ordering.Domain` owns orders and the in-memory store.
- `Ordering.Role` defines HTTP actions, validation and DTOs.
- `Acme.Orders.Api` registers the store and exposes the endpoints.

The template restores matching Stable-tier packages on creation. To use a different build on a configured feed, pass `--framework-version <VERSION>` to `dotnet new monica-orders`. Use `--no-restore` to defer restore.

The package includes [additional permission for template output](https://github.com/Tairitsua/Monica/blob/dev/TEMPLATE-OUTPUT-LICENSE.md). See `TEMPLATE-OUTPUT-LICENSE.md` in the package root for the terms that apply to this version.

## Test a local package

From the Monica repository root, pack the template and install the resulting file.

```bash
dotnet pack src/Tooling/Monica.Templates/Monica.Templates.csproj --configuration Release
dotnet new install src/Tooling/Monica.Templates/bin/Release/Monica.Templates.*.nupkg
```

## Maintain the embedded version

After updating the repository's `Directory.Build.props`, synchronize the template and its installation command. The release workflow checks the committed versions against the release tag.

```bash
python3 eng/sync-template-version.py --version 1.0.0
python3 eng/sync-template-version.py --check
```
