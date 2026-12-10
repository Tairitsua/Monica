# Promote and upgrade a release

CI builds and verifies the source, publishes immutable images, then [packages the chart](01-containers-and-artifacts.md). Validate the candidate topology using each intended host and AppId in an isolated environment. Apply that package to QA and run the relevant business and role checks. Record the source revision, accepted chart SHA-256, image digests, tested platform and QA result. Select the accepted receipt for promotion.

## Transport to a disconnected site

Transfer the accepted chart, OCI images for all selected families and a checksum manifest through the site's distribution channel. Include any chart dependencies in the package. Site settings, kubeconfig and credentials stay under the site's control. For example, use the accepted repository and digest with Skopeo for each image. Archive the OCI layouts and chart together and verify the transfer against the accepted checksum before import.

```sh
skopeo copy --all --preserve-digests "docker://$source/$repo@$digest" "oci:$layout:release"
skopeo copy --all --preserve-digests "oci:$layout:release" "docker://$destination/$repo:$tag"
skopeo inspect --raw "docker://$destination/$repo:$tag" > imported-manifest.json
test "sha256:$(sha256sum imported-manifest.json | cut -d' ' -f1)" = "$digest"
```

The OCI example expects an OCI manifest or index. For an already accepted single-platform Docker schema 2 manifest, substitute `dir:$layout` for `oci:$layout:release` on both sides. This preserves the accepted manifest through a directory transport. Keep all blobs with the directory during transfer. Run the digest comparison on exact manifest bytes. Configure the destination registry once in the site's values.

## Upgrade an existing site

Render locally with the site's release name, namespace and values. This produces the complete candidate manifest. Compare it with the saved previous manifest to identify intended additions, changes and removals. Inspect live state when confirming drift or ownership. In particular, Helm can delete formerly managed resources omitted by the new chart. Preserve existing resource identities and storage during a version-only pilot. Transfer ownership of existing databases, PVCs and middleware as a separate migration.

```sh
helm template "$release" "$package" -n "$namespace" -f site.values.yaml --is-upgrade > candidate.yaml
helm status "$release" --kube-context "$context" -n "$namespace"
helm upgrade "$release" "$package" --kube-context "$context" -n "$namespace" \
  -f site.values.yaml --reset-values --wait --timeout 5m
```

For the offline comparison, archive the manifest of the successfully deployed revision with its receipt. When connected, `helm get manifest "$release" -n "$namespace" --kube-context "$context"` retrieves that baseline. Compare Kubernetes object identity (kind, namespace and name) and the object contents with the candidate. Confirm any removal or change of ownership before the upgrade.

Serialize upgrades to the same release. Complete any [database migration](03-database-migration-delivery.md) before advancing workloads. When topic topology or settings change, complete [Kafka topic delivery](05-kafka-topic-delivery.md) before advancing workloads as well. Verify the deployed revision, ready replicas, pulled image identity for the node platform and a business operation. Record the effective placement and the previous compatible release revision.

## Qualify a project's chart

Install the first package in a disposable cluster, call a representative business endpoint through its Service and record the site values checksum. Upgrade to the second package with that same file. Check Helm history, readiness, an actual Pod image ID and the business operation again. For a multi-platform image, compare the node's platform manifest with the index recorded by QA. Exercise combined and split placement with the same image and verify each role's HTTP receivers and autonomous work. Repeat the version-only upgrade using the imported images when qualifying offline delivery.
