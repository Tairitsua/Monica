# Author result-envelope extensions

Keep the standard payload, classification and forwarding rules in `$monica-infra-execution` → `references/results.md`. Introduce an envelope only for a real public contract. Internal module services return ordinary .NET values and throw exceptions; the Facade owns deliberate translation.

## Preserve the boundary

- Implement `Monica.Core.Results.Abstractions.IResultEnvelope` for shared status, message and metadata. Do not rely on inheritance between the standard generic and non-generic shapes.
- Published operation responses require a non-null reference type implementing `IRemoteResultEnvelope<TSelf>`. Its static `CreateRemoteFailure(ResultStatus, string)` must return a valid concrete failure through the type's own construction path. Local presentation and remote decoding must work without a domain payload or access to the implementation assembly.
- Keep typed request intent and nullable payload annotations across generated interfaces, adapters and receivers. Test the generator against the published contract alone as well as a host with the implementation.
- Preserve reserved error origin and the host's configured field names through serialization. Apply diagnostic disclosure at the presentation boundary, not in a domain service. Propagate caller cancellation and let exceptions unwind the owning pipeline before mapping them.

## Verification

Runtime and serialization contracts live in `tests/Test.Monica.Hosting/Core/Results/ResultContractTests.cs`. Forbidden conversions and valid factory signatures are covered by `tests/Test.Monica.Analyzers/Operations/ResultApiCompilationTests.cs`. Verify string payloads, nullable data, Created status, failure reports, metadata copying, HTTP/local forwarding, rollback, and the distinction between an empty successful page and a failure.
