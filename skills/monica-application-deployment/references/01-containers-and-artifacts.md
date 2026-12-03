# Build the release artifacts

Publish the product host for the target OS and architecture. Build from that publish directory using the [host Dockerfile](../assets/docker/Host.dockerfile). Set its executable entrypoint once for the product. The reference uses ASP.NET Core on port 8080 and the image's non-root UID. Its file configuration provider needs a writable directory. Production hosts using a file store should mount storage with the required ownership and persistence.

For an application with migrations, publish its deployment executable separately and build the [runner image](../assets/docker/MigrationRunner.dockerfile) from the same source revision. Select a runtime image compatible with the target framework, native dependencies and cluster platform. CI can pin the base through the Docker build argument `RUNTIME_IMAGE`.

## Package a candidate

The following shell example uses the reference application. Supply `registry`, `version` (a unique SemVer), `dockerfiles`, and `chart_source`. Use a fresh output directory for each run. A successful registry push produces the image manifest digest in the Buildx metadata.

```sh
set -eu
work=$(mktemp -d)
dotnet publish examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api \
  -c Release -r linux-x64 --self-contained false -o "$work/publish"
docker buildx build --platform linux/amd64 --output type=registry,oci-mediatypes=true \
  -t "$registry/reference/host:$version" --metadata-file "$work/host.json" \
  -f "$dockerfiles/Host.dockerfile" "$work/publish"
digest=$(jq -er '."containerimage.digest"' "$work/host.json")
cp -R "$chart_source" "$work/chart"
jq -n --arg registry "$registry" --arg tag "$version" --arg digest "$digest" \
  '{host:{registry:$registry,repository:"reference/host",tag:$tag,digest:$digest}}' \
  > "$work/chart/release-images.json"
helm lint "$work/chart" -f "$work/chart/examples/reference-combined.values.yaml"
helm package "$work/chart" --version "$version" --app-version "$version"
```

Use the product's chart name in `Chart.yaml`. For a runner, add a `migration` entry with the same four fields and its own digest before packaging. Store repository paths relative to their registry. The chart composes `registry/repository:tag@digest`. A site's registry override changes the host and port while retaining repository paths and digests. Include every platform needed by the destination when copying a multi-platform index.

Select OCI media types at publication when the offline channel uses OCI layouts. Converting a manifest after QA changes its digest. See the [Docker registry exporter](https://docs.docker.com/build/exporters/image-registry/).

Retain the packaged chart and source revision, chart SHA-256 and all selected image digests. Install this exact package into QA. Promote the verified bytes after acceptance. OCI distribution can carry the same packaged chart through `helm push` and `helm pull`.
