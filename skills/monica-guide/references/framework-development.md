# Guide ownership and Framework payloads

- **Framework** owns `skills/monica-guide`, the bilingual bootstrap prompts and `.monica/agent-skill-catalog.json`. `scripts/build_framework_bundle.py` builds the versioned skills-only archive. Framework has no launcher, Guide engine or browser dependency.
- **Monica.Guide** owns the `monica` launcher, release verification, channel catalogs and the local Guide engine. The launcher dispatches products from signed metadata. Local application operations own workspace inspection, approval plans, skill and instruction changes, source bindings and diagnostics.
- **Monica.Docs** owns the Guide Web interface, website routes and launcher downloads. The same frontend builds into a static web package for local editing. The site may propose a named profile. Only an authenticated loopback session can call the local operations.

Keep the launcher independent of product roles and UI assemblies. A product descriptor supplies identity and capabilities. Keep channel-specific content out of shared UI code. Public builds should only advertise the products they serve.

## Changes spanning repositories

1. Update the owning contract and focused tests first. Keep the schema 3 project selection portable. A product pin is a version string, never a URL or local executable path.
2. For catalog changes, validate canonical skills, synchronize generated projections and run the installed-profile link checks. Verify the exact Framework archive against Guide setup and removal.
3. For prompt changes, update the matching Docs validator and exercise the two localized setup pages. Keep prompts host-neutral and version-specific.
4. For Guide Web changes, verify the hosted preview, same-tab connection from the channel's HTTPS origin and standalone editor against the same catalog. Keep session tokens, workspace selection and typed operations inside the verified loopback editor. The site may initiate pairing and receive connection status. Check that denying browser access leaves standalone launch available.
5. Isolate tests with a disposable `MONICA_HOME`, `MONICA_GUIDE_DATA_ROOT` and fixture projects. These settings do not redirect global agent home directories. Do not apply global skill plans on a developer's account.
