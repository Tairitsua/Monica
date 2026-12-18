# Find an existing framework scenario

Start with the test that exercises the relevant boundary. Reuse its setup with data specific to the new assertion.

| Task | Example in the Monica checkout |
| --- | --- |
| Call a domain API and check a public route | `tests/Test.Monica.Reference.Api/Composition/ReferenceApplicationTests.cs` |
| Admit internal calls or exercise remote placement | `tests/Test.Monica.Reference.Api/Composition/InternalOperationTests.cs` |
| Compile operation declarations and detect bypasses | `tests/Test.Monica.Analyzers/Operations/OperationGeneratorTests.cs` |
| Check a canonical template against runtime and source discovery | `tests/Test.Monica.Web/BuildingBlocks.CodeAnalysis/Services/BuildingBlockUseCaseTemplateTests.cs` |
| Coordinate a worker with a controlled clock | `tests/Test.Monica.Hosting/Locker/Leases/LeaseCoordinatorTests.cs` |
| Retire asynchronous UI work | `tests/Test.Monica.UI/Foundation/Hosting/OperationLifetimeTests.cs` |

Use the [shared toolkit](standards.md#layout) for reusable helpers. Keep infrastructure provider tests with the owning runtime suite and workbench registration and state tests in `tests/Test.Monica.UI`.
