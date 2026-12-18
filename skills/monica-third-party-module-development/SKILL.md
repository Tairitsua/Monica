---
name: monica-third-party-module-development
description: Create, validate and release independent publisher-owned Monica NuGet packages, provider connectors and optional CPU or NVIDIA OCI services. Use for manifest, branding, licensing and CI decisions.
---

# Third-party Monica modules

Separate the distribution package, the runtime module and any independently runnable provider service. Resolve bundled paths from this skill directory. Start with the repository's existing manifest, source, tests, licensing and CI.

| Decision | Contract |
| --- | --- |
| Publisher, package and module identities, routes and branding | [Ecosystem standard](references/ecosystem-standard.md) |
| Module, provider, UI or service boundaries | [Project patterns](references/project-patterns.md) and `$monica-architecture` |
| Package dependencies, provider targets and image variants | [Schema v2 manifest](references/manifest-schema.md) |
| Open-source, commercial or restricted distribution | [Licensing](references/licensing-and-commercial-use.md) |
| Release version, package inspection, CI and registry gates | [Publishing](references/publishing.md) |

## Scaffold and implement

Use publisher-first `<Publisher>.Monica.<Package>` IDs. Keep one aligned version across the repository. Each cross-package module dependency needs a package dependency. The manifest uses ecosystem keys and the runtime uses concrete module types. Restore the declared Monica NuGet version. Keep sibling assemblies and local Monica project references out of the package.

For a new repository, prepare the manifest first. Run from this skill directory.

```bash
python scripts/scaffold_repository.py --manifest <manifest.json> --output <repository-directory>
```

Implement the real capability and all declared Dockerfiles. Use `$monica-development` for registration. For UI packages use `$monica-ui-development`, `$monica-ui-localization` and `$monica-ui-audit`. Supply one `tests/Test.<PackageId>` project per independent package. Follow `$monica-unit-testing` for scenario boundaries and prove transitive registration through a real host.

## Verify the release unit

Run the generated scripts from the extension repository. Use the localization and OCI commands only for the corresponding targets.

```bash
python scripts/validate_repository.py --root .
python scripts/validate_localization.py --root . --strict
python scripts/validate_oci.py --root .
```

Restore, build, test and pack sequentially with XML documentation and zero warnings. Inspect the exact package set and exercise every entry point from a clean local feed. Verify UI packages at desktop and narrow widths with `$monica-ui-bridge-debug` and `$playwright-cli`.

```bash
python scripts/inspect_packages.py --root . --artifacts artifacts
python scripts/inspect_images.py --root .
```

For OCI releases, build and load declared images before inspection. Pin inputs, run as non-root and verify health and labels. Require provider-specific CPU and applicable real NVIDIA inference before login or publication. GPU detection alone cannot prove accelerator use. Publish only after all package and image gates pass for the same immutable effective version.
