# Application Invocation

Inject the Protocol interface into the page or its presentation service. Keep the generated client for the component's lifetime and [await each operation](feature-development.md#submit-an-application-operation) with a cancellation token. Let the client manage execution scopes.

## Same-process Interactive Server

In the [Product host](../../monica-infra-ui/references/application-hosting.md#register-a-product-assembly), add `monica.AddApplicationInvocation()` for generated clients. It includes the [application model](../../monica-infra-hosting/references/application-model.md#compose-placement-and-registrations). Include Protocol and the local domain core and role assemblies. Configure placement and check [which implementation runs](../../monica-infra-execution/references/invocation.md#application-hosts-placement-and-authority). Local calls need no HTTP endpoint.

Configure host authentication and [protect the page and command](feature-development.md#protect-a-product-page-and-command). Use the [trusted caller](../../monica-infra-execution/references/caller-context-and-authority.md#carry-trusted-context-into-local-execution) from the live circuit or prerender request. Never pass an asserted identity in the input DTO.

## Remote presentation

A separately deployed server UI uses the same interfaces with Protocol and the compiled catalog. Configure the [HTTP destination](../../monica-infra-execution/references/invocation.md#application-hosts-placement-and-authority) and [outbound credentials](../../monica-infra-execution/references/caller-context-and-authority.md#carry-trusted-context-into-local-execution). A circuit principal alone cannot authenticate an HTTP request.

The receiving host maps [the active role's operations](../../monica-infra-web/references/endpoints-and-execution.md#role-owned-endpoint-admission) with `AddApplicationEndpoints()`. It must [admit the calling service](../../monica-infra-execution/references/caller-context-and-authority.md#authenticate-the-receiving-transport) for internal RPC and authorize the business caller independently. Keep service credentials on the server.
