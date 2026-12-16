# Resilience pipelines

Reference `Monica.Resilience` and call `monica.AddResilience()` inside `builder.AddMonica(...)` when a host or module needs Polly resilience pipelines backed by `Microsoft.Extensions.Resilience`. `Monica.Core` does not carry resilience or Polly packages; only hosts or modules that opt into `Monica.Resilience` (such as `Monica.ServiceDiscovery`) pull them in.

## Registration and overrides

```csharp
builder.AddMonica(monica =>
{
    monica.AddResilience()
        .ConfigureDefaultPipeline(pipeline => pipeline.AddRetry(new RetryStrategyOptions
        {
            MaxRetryAttempts = 3,
            Delay = TimeSpan.FromMilliseconds(200),
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true
        }))
        .AddResiliencePipeline<Result>("downstream-read", pipeline => pipeline.AddRetry(new RetryStrategyOptions<Result>
        {
            MaxRetryAttempts = 2,
            ShouldHandle = new PredicateBuilder<Result>().HandleResult(static r => !r.IsSuccess())
        }));
});
```

- **Registry & enrichment:** `AddResilience()` always registers `ResiliencePipelineProvider<string>`, `ResiliencePipelineRegistry<string>`, and `AddResilienceEnricher()`, even when no pipelines are pre-registered during composition.
- **Untyped and typed keys:** configure untyped pipelines with `ConfigureDefaultPipeline(...)` / `AddResiliencePipeline(name, ...)` (or `ModuleResilienceOption.ConfigurePipeline(...)`) and result-typed pipelines with `AddResiliencePipeline<TResult>(name, ...)`. Untyped and typed registrations are keyed by `(resultType, name)`, so re-registering the same key replaces the earlier delegate regardless of overload.
- **Module-owned defaults:** framework modules (such as `ModuleServiceDiscovery`) contribute default pipelines through `Require<ModuleResilience, ModuleResilienceOption>(...)`. Host registrations run after module defaults, so calling `AddResilience().AddResiliencePipeline(ModuleServiceDiscovery.ResiliencePipelineName, ...)` replaces the default `"service-discovery"` heartbeat retry pipeline cleanly.
- **Consumption:** inject `ResiliencePipelineProvider<string>` and resolve pipelines via `GetPipeline(name)` or `GetPipeline<TResult>(name)`. Source: `src/Hosting/Monica.Resilience/Modules/ModuleResilience.cs`.
