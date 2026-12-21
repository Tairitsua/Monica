# Releases and project pins

| Selection | Authority |
| --- | --- |
| Launcher | The downloaded platform executable and its embedded channel trust configuration |
| Guide engine and Guide Web | Independent tool and asset releases in the signed channel catalog |
| Project skills | `.monica/guide.json` → `products["Tairitsua.Monica"].version` plus the immutable release catalog |
| Framework dependency | The project's resolved NuGet packages or source references |
| Individual skill history | The release index's `skillRevisions` and `skillLastChangedIn` |

A project skill upgrade does not change a NuGet dependency, a source checkout or another project's pin. Use the actual resolved dependency version for API questions.

## Direct source references

For `ProjectReference`, run `monica guide doctor --workspace . --json`. Follow the actual reference over any lookup binding. `workspace.source.contract` identifies a pinned example using a replaced API. Verify the cited files and commit. Preserve separate `workspace.skills.outdated` edits.

Commit distance alone cannot prove incompatibility. For `workspace.source.unverified`, check identity, history and local changes. Until a matching release exists, follow the referenced source.

## Team upgrades

1. Verify the intended signed release exists on the team's channel. Refresh the channel in Guide or use `monica products --refresh` to see current offers. Refreshing leaves project pins unchanged. Compare the selected release with the pin and check the publisher’s breaking-change notes when available. A historical version may still be available by exact pin.
2. Inspect the project. In its setup request, update only the relevant `versions` entry. Keep the rest of the selection intact.
3. Review and apply the [project plan](cli.md), verify the resulting diff and run `doctor`. Commit the project manifest, tracked skill projections and managed instructions together.
4. Teammates pull the commit. The next command resolves the checked-out version and downloads it only if needed. Switching branches can reuse a previously verified cache entry. A missing exact version is an error. Keep historical manifests and payloads available.

New downloads are verified against the channel's signed metadata. The cache separates channel, product, release and platform. A registered workspace or an earlier global installation cannot override a pin. Guide can update its own web assets independently of project selection.

## Publishing Framework skills

Ordinary CI validates schemas, projections, prompt parity, structure and installed links. A Framework release tag selects an immutable commit. Packaging produces `monica-framework-v<version>-<rid>.zip`, checksums, a release manifest and a catalog containing files, tree hashes, profiles, instructions, sources and aliases. The channel publisher verifies and signs release metadata separately.

A changed skill digest advances its revision and records the tag. An unchanged digest retains its revision and last change. The published index is integrated before the next release. Compare digests to establish exact contents.
