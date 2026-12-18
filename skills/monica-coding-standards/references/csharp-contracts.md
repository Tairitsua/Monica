# C# coding contracts

These conventions apply to Monica source. Consumer and sibling repositories own their own coding rules.

## Developer-facing documentation

Write code comments, XML documentation, and developer-facing annotations in English. Document public abstractions, models, attributes, module options, and registration/builder extensions at the declaration that owns the contract.

- Options explain purpose, effect, significant defaults, and when to configure them.
- Registration and builder extensions explain what they enable, prerequisites, and notable side effects or constraints.
- Abstractions explain lifecycle and ownership, nullability, and exception, cancellation, or timeout behavior when relevant.
- Internal comments explain non-obvious branching, concurrency, normalization, caching, or coordination; omit narration of obvious code.

## Declaring a building block

Give each kind one canonical declaration in its application template. Keep runtime discovery and the Roslyn classifier aligned on the same contract.

- Use an interface for a fixed capability that can coexist with other capabilities, such as handling an event. A marker can identify a payload shared by classes and records.
- Use a base class for an exclusive role, shared behavior or a lifecycle the framework controls. Keep a specialized base when it implements part of that behavior. Avoid a parallel base that only repeats an interface signature.
- Use an attribute for declarative facts or policies, such as an event name, a configuration declaration or Inbox processing. Keep those choices independent of delivery contracts.

Apply naming diagnostics after classification. Document registration separately when activation has additional requirements.

## Prefer built-in operations

Use `string.Join(", ", names)`, `!string.IsNullOrWhiteSpace(name)`, `code[^3..]`, `items.Insert(0, item)`, and `typeof(IService).IsAssignableFrom(type)` directly.

Check each caller before replacing a helper. Use `string.Join(", ", names ?? [])` only when a missing sequence means empty. Preserve null when it means an omitted field. Also check overload resolution, comparison rules, evaluation order, deferred execution, and resource ownership. Module registration and scoped filters are examples of extensions with framework-specific behavior.

## C# conventions

Use upper snake case for private constants, such as `DEFAULT_SEARCH_TOOL_NAME`. Use a primary constructor for a dependency-injected class with one constructor. Consume `Module{Name}Option` through `IOptions<T>` or `IOptionsSnapshot<T>` according to the consumer's lifetime; do not add another options accessor solely to retrieve module configuration.

Result-envelope and layer boundaries remain owned by `$monica-development` and `$monica-architecture`. Apply the [coding standards](../SKILL.md) when deciding whether a check, fallback, or abstraction belongs in the implementation.
