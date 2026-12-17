# Query model fields and data

The optional `GET /model-query/status` endpoint requires `ModelQuery.View`. For example, configure `monica.AddAuthorization(a => a.For(ModelQueryPermissions.View).RequirePolicy("Operations"))` after registering that host policy. Model-query construction and execution remain independent of this diagnostics permission.

ModelQuery (pure annotations and filter/field-selection contracts in `Monica.ApplicationModel` under `Monica.ApplicationModel.ModelQuery.*`; execution engine in `Monica.WebApi` under `Monica.WebApi.ModelQuery.*`) describes the queryable fields of an existing CLR model and uses those descriptions for filters, wildcard searches and dynamic field selection. Register it independently with `AddModelQuery()` or as part of `AddWebApi()`.

For EF Core, reference `Monica.WebApi.Crud` and call `monica.AddModelQuery().UseEntityFrameworkCore()` in the host. This enables translation without MVC or repositories; `AddWebApiCrud()` already enables it. `Like`, `ExpLike` and `ApplySearch` use in-memory matching for collections and `List<T>.AsQueryable()`. Only an EF Core `IAsyncQueryProvider` receives `EF.Functions.Like`. For other remote providers register an `IModelQueryLikeExpressionTranslator` that returns `null` for unsupported providers. Without a match, composition throws `ModelQueryExpressionGenerationException` instead of enumerating remotely sourced data locally.

## Register and declare fields

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.ApplicationModel.ModelQuery.Annotations;
using Monica.Modules;

var builder = WebApplication.CreateBuilder(args);
builder.AddMonica(monica =>
    monica.AddModelQuery(options => options.RequireFieldAnnotation = true));

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();

[QueryModel(Name = "Orders", RequireFieldAnnotation = true)]
public sealed class Order
{
    [QueryField(QueryNames = new[] { "number", "orderNumber" })]
    public string Number { get; init; } = string.Empty;

    [QueryField]
    public decimal Total { get; init; }
}
```

`RequireFieldAnnotation` defaults to `false`: eligible public properties participate without annotations. When it is `true`, every participating property needs `[QueryField]`, including navigation properties and their nested leaves. A model-level value overrides the module value; omitting it inherits the module value. The attribute uses an ordinary `bool` named argument and tracks omission internally, so explicit `false` can override a global `true`.

`[QueryField(Exclude = true)]` always excludes a property. Otherwise an explicit `[QueryField]` opts the property in even when it also has `[JsonIgnore]` or `[NotMapped]`. Without that annotation, those properties are excluded unless the corresponding module inclusion option is enabled. Dictionaries remain unsupported. This metadata policy is not an authorization boundary.

## Compose queries

Inject `IModelQuery<T>` for either source shape. `T` must be a reference type; the public generic constraint matches the registered provider's model contract:

| Service | Operations |
| --- | --- |
| `IModelQuery<T>` | Overloads compose `IQueryable<T>` or `IEnumerable<T>` filters, searches and field projections. `CompileFilter` returns a reusable in-memory predicate. |
| `IModelQuerySnapshot<T>` | Looks up the host's cached field metadata and accepted query names. |
| `IModelQuerySnapshotFactory` | Preloads a model with `PreloadSnapshot<T>()` or lists snapshots already activated in this host. |

For an injected `IModelQuery<Order> query` and an existing `IQueryable<Order> orders`:

```csharp
using Monica.WebApi.ModelQuery.Models;

var filtered = query.ApplyFilter(orders, "total >= \"100\"");
var matchingNumber = query.ApplySearch(filtered, "SO-%", ["number"]);
var selected = query.SelectFields(matchingNumber, FieldSelection.Include("number", "total"));
var withoutNumber = query.SelectFields(filtered, FieldSelection.Exclude("number"));
```

Composition remains deferred; the caller owns enumeration, asynchronous database execution and cancellation. The `IQueryable<T>` overload keeps the original provider and never falls back to client evaluation. Provider translation still limits which expressions can execute. The `IEnumerable<T>` overload deliberately uses in-memory semantics. Choose the source's static type intentionally: calling an enumerable overload on a database query asks for client-side filtering during enumeration. Snapshots are immutable, cached per model per host and created lazily unless preloaded; the query service is transient. Register options before host composition.

`ParseFilter` returns an immutable `ParsedFilter<T>` with `ReferencedFields`. It does not expose generated expressions, parameter lists or tokenizer state. Reuse it with `ApplyFilter` or `CompileFilter` within its creating host, including through another query-service instance; another host rejects it because its field configuration can differ. The service generates expressions for the selected source kind. Internal query operations return ordinary .NET values and throw exceptions; the application boundary owns error projection.

```csharp
var filter = query.ParseFilter("total >= \"100\"");
var databaseQuery = query.ApplyFilter(orders, filter);
var predicate = query.CompileFilter(filter);
```

## Query names and navigation

`QueryNames` is the complete set of explicit expression names, not an additive alias list. A nonempty array replaces the default reflected property name or navigation path. An omitted or empty array uses that default. Names resolve with ordinal case-insensitive comparison. Conflicts and names that cannot be used by the filter grammar fail snapshot construction, including blank names, whitespace and parentheses. `GetAllQueryNames()` lists accepted names; `GetField(name)` returns null for an unknown name. Property-selector filter overloads resolve the selected CLR property path to its accepted query name, including when custom names replace the fallback.

Each navigation path expands a target type once. For an employee whose `Manager` and `Mentor` are also employees, the snapshot includes `Manager.Name` and `Mentor.Name`. It stops before `Manager.Manager.Name`. Query names must remain unique across all paths, including siblings of the same type.

By default a nested property is qualified, such as `Customer.Name`. `OmitNavigationPrefix` can shorten it to `Name`. Precedence is field attribute, model attribute, then module. Omitting an attribute option inherits its parent value, while explicit `true` or `false` overrides it. Nested `Id` properties remain qualified. `AutoQualifyConflictingNames` can restore a navigation prefix when a short default name conflicts with a name already discovered. Explicit `QueryNames` stay unchanged. Any unresolved collision still fails.

The model's display name defaults to its CLR short name when `[QueryModel]` omits `Name`. `ModelQuerySnapshot.Model` carries model metadata; its `Fields` contain immutable field descriptions, accepted `QueryNames`, type information and search capabilities. Nested metadata and collections are read-only. Model names and field titles describe metadata; they do not rename CLR properties or dynamic projection output members.

## Filters and wildcard search

Use the field-condition grammar `field operator "value"`, combined with logical operators and parentheses. Values are quoted even for numbers, for example `total >= "100"`. Conditions and conversion are defined by `EFieldConditions` and the model's field types; common forms include `=`, `>=`, `in`, `like` and `explike`. Filter input must use the ModelQuery grammar and resolve against model fields. In descending precedence order:

1. Parentheses, then unary `!` or `not`.
2. Single `&` and `|` (one shared, left-associative level; both operands are evaluated).
3. `&&`, `and`, `andalso` (short-circuit AND).
4. `||`, `or`, `orelse` (short-circuit OR).

`in` accepts a single value or a delimited list (`ModelQueryExpressionOptions.FilterMultiSeparator`, comma by default). `explike` combines string patterns, for example `name explike "(alpha|beta)&!gamma"`; parentheses and negation bind before AND, then OR. The `ExpLikeNot`, `ExpLikeAnd`, and `ExpLikeOr` options configure its tokens; empty or malformed operands fail rather than being interpreted as ordinary search text. Configure expression options before model query services are created.

For fuzzy enum searches, apply `EnumAliasAttribute` from `Monica.ApplicationModel.ModelQuery.Annotations` to an enum member, for example `[EnumAlias("in progress", "started")] Running`. Fuzzy matching checks member names and aliases without regard to case. Equality uses the enum value or name.

For a generic blank or nonblank filter, use `field is "empty"` or `field is "not empty"`. Empty means null or empty text for strings and null for other scalar types. A non-nullable enum always has a value, including zero. Do not combine a null check with `field != ""` on a typed field: the empty string must then parse as a value of that type.

Collection paths match when any element satisfies the condition; `notlike` negates the entire path match, including empty or null collections. In-memory filters treat a missing scalar navigation reference as no comparison or fuzzy match; positive `is null` and `is empty` checks match a missing nullable or reference leaf, while their negations do not. Queryable filters remain subject to database provider translation.

`ApplySearch` searches eligible fields or an explicit array of accepted query names, combining field matches with OR. `ExcludeFromDefaultSearch = true` removes a field from the default search; an explicit field list can still include it when its type supports searching. Collections and unsupported fields are excluded by default. Unknown names and explicitly selected unsupported fields fail clearly.

For string fields, a search value without `%` becomes `%value%`; a value containing `%` is used as supplied. `%` matches any number of characters and `_` matches a single character. This preserves the existing search-box behavior:

| Search text | Effective pattern | Meaning |
| --- | --- | --- |
| `SO-` | `%SO-%` | Contains `SO-`. |
| `SO-%` | `SO-%` | Starts with `SO-`. |
| `%001` | `%001` | Ends with `001`. |
| `SO-%001` | `SO-%001` | Starts with `SO-` and ends with `001`. |

Search values are parameters, not filter-language fragments; quotation marks in ordinary search text remain data. Numeric and enum fields retain their type-specific search conversions. Database LIKE behavior follows its provider and collation; memory matching is case-insensitive. These APIs do not promise identical collation behavior across providers.

## Select and resolve fields

`SelectFields(source, FieldSelection.Include(...))` projects named fields. `FieldSelection.Exclude(...)` selects their complement. Field names are separate array items; a comma-separated string is not a field list. Selection is immutable and preserves the caller's selected-field order. Query names select CLR fields, so output retains the projection member names.

The projection uses public runtime row classes with writable properties and equality over all property values. The ordered `(Name, Type)` signature determines the cached type. For custom expression-tree projections, use `RuntimeProjectionTypeFactory.GetOrCreateType` (`Monica.WebApi.ModelQuery.Services`) with `RuntimeProjectionProperty` values (`Monica.WebApi.ModelQuery.Models`). Initialize the named properties before using a row as a distinct or hash key.

`GetFields()` returns all field descriptions. `ResolveFields(selection)` strictly resolves a selection; unknown or blank names and an empty final selection fail. Direct projection through collection navigation is unsupported; excluding those fields permits projection of the remaining fields.

Use `MatchFields(names)` only when the caller deliberately owns another field vocabulary, such as Excel export DTO properties. Its `MatchedFields` and `UnmatchedNames` make that split explicit. The caller must validate unmatched names against that other contract; this is not permission to silently discard invalid fields.

## HTTP request contract

CRUD list execution passes the active HTTP request's `RequestAborted` token to counts, selected-field reads and
DTO/entity materialization, including split queries. Derived CRUD adapters use the protected
`QueryCancellationToken` for their additional repository or API reads and propagate cancellation. Outside HTTP
the default token is uncancellable; an adapter with another execution owner can override the property. Query
composition and authorization remain unchanged, and cancellation does not introduce cross-caller result reuse.

| Interface | Property | Type and meaning |
| --- | --- | --- |
| `IModelFilterRequest` | `Filter` | Optional filter expression. |
| `IModelFilterRequest` | `SearchText` | Optional search text, preserving `%` patterns. |
| `IModelFilterRequest` | `SearchFields` | Optional `string[]` of search field names; omitted or empty selects default eligible fields. |
| `IFieldSelectionRequest` | `IncludeFields` | Optional `string[]` of fields to project. |
| `IFieldSelectionRequest` | `ExcludeFields` | Optional `string[]` of fields to omit. |

`GetFieldSelection()` validates the selection request and returns an optional `FieldSelection`. Empty arrays mean no projection request. Both include and exclude arrays being nonempty is an error; a nonempty array cannot contain blank names. Pagination, sorting and CRUD features remain outside ModelQuery.

JSON bodies use real arrays:

```json
{
  "filter": "total >= \"100\"",
  "searchText": "SO-%",
  "searchFields": ["number"],
  "includeFields": ["number", "total"]
}
```

GET requests repeat a key for each item, for example `?searchText=SO-%25&searchFields=number&includeFields=number&includeFields=total`. The percent sign is URL-encoded once by the client. Frontend callers must migrate names and serialization together with the backend; old property aliases are not retained.

## Module options and diagnostics

All of these `ModuleModelQueryOption` switches default to `false`:

| Option | Effect when enabled |
| --- | --- |
| `RequireFieldAnnotation` | Requires `[QueryField]` on participating properties. |
| `OmitNavigationPrefix` | Uses short default field names where allowed. |
| `AutoQualifyConflictingNames` | Restores a navigation prefix for detected short-name conflicts. |
| `IncludeJsonIgnoredProperties` | Includes otherwise eligible unannotated `[JsonIgnore]` properties. |
| `IncludeNotMappedProperties` | Includes otherwise eligible unannotated `[NotMapped]` properties. |
| `ThrowOnUnsupportedFieldType` | Fails on unsupported field types instead of skipping them. |

When common module minimal APIs are enabled, `GET /model-query/status` lists this host's activated snapshots. The optional `modelName` query parameter filters by model name, case-insensitively. The response includes `count`, `models`, and `snapshots` containing model and field metadata under the host's normal JSON naming policy. This endpoint inspects cached metadata; it does not scan all assemblies or run business queries. Configure exposure using the shared [API visibility contract](api-documentation-and-visibility.md).

Expression logging follows the frozen [application debug policy](../../monica-infra-hosting/references/debug-mode.md) and the host's logger filters. Debug logs can contain original expressions and values; ModelQuery has no separate debug switch.

`src/Web/Monica.WebApi/Modules/ModuleModelQuery.cs`, `src/Web/Monica.WebApi/ModelQuery/`, and `src/Application/Monica.ApplicationModel/ModelQuery/` own this contract. Behavioral checks live in `tests/Test.Monica.Web/ModelQuery/`. [Typed CRUD services](typed-crud.md) use ModelQuery for entity filters and selected fields.
