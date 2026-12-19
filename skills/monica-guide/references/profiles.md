# Profiles and source minimums

Opening the editor leaves the project unchanged. Confirm a profile in the [setup request](cli.md) to review its project skill closure. The default target is `.agents/skills`.

## Application

Select `"profile": "application"` for the unified domain/role architecture. Add `"capabilities": ["ui"]` for business UI, or omit it for backend-only. The managed instruction block routes to `$monica-guide`, `$monica-application`, and the repository-designated project application specification before application work. The repository owns and designates that local specification skill; Guide does not own or install it. No source binding is required.

The backend selection includes `$monica-application-building-blocks` and `$monica-application-unit-testing` plus core hosting, execution, persistence, configuration, observability and Web. Recommendations add deployment, contribution, coordination, messaging, jobs, AI and DevOps. The `ui` capability selects `$monica-application-ui`, whose dependencies supply hosting, components, Blazor implementation, localization and audit guidance. It does not install framework authoring skills.

## Extension author

Extension work consumes Monica through immutable NuGet packages. A Monica `ProjectReference` inside the workspace blocks setup. Bind exact Monica source separately for read-only lookup.

## Framework contributor

Requires the workspace to be the canonical `Tairitsua/Monica` checkout at its Git root (origin or upstream identity). For exact navigation, point the global binding at the working commit. Write access comes from the active task and checkout.

## Detection and versions

The engine infers the candidate profile from canonical Git identity first, then characteristic files (framework markers, package/project references, extension markers). Detection only suggests a profile. Ask the user to decide when the repository is ambiguous.

Framework versions resolve for display in this order: project-reference root properties, resolved `packages.lock.json`/`obj/project.assets.json` versions, central package management, then project declarations. Mixed versions surface as warnings. When exact source is needed but no verified binding exists, report the missing prerequisite instead of inventing a source.
