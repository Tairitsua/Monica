# MonicaStarter orders API

Run the HTTP host on loopback with the .NET 10 SDK.

```bash
dotnet run --project MonicaStarter.Api -- --urls http://127.0.0.1:5276
```

In a second terminal, create an order. Copy `data.id` from the 201 response into the GET request.

```bash
curl -i http://127.0.0.1:5276/orders -H "Content-Type: application/json" -d '{"sku":"PEN","quantity":2}'
curl -i http://127.0.0.1:5276/orders/REPLACE_WITH_ID
```

A blank SKU or zero quantity gives 400. A missing order gives 404. Restarting clears the store. These demonstration endpoints are unauthenticated.

- `Ordering.Domain` owns orders and their in-memory store.
- `Ordering.Role` declares the command, query, routes and HTTP DTOs. The generator discovers the handlers.
- `MonicaStarter.Api` registers the store and endpoints. Its deployment settings activate the ordering role.

Introduce a shared protocol project when another role needs a typed API or shared messages.
