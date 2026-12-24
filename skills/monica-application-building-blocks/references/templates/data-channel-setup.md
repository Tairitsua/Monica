# Data channel setup

Use a concrete `IDataChannelSetup` from `Monica.DataChannel.Abstractions` to declare one or more named pipelines. A setup can also contribute zero pipelines for the current configuration. Group pipelines by owner and activation needs. Register it explicitly using `monica.AddDataChannel().UseSetup<OrderChannelSetup>()`. Use `$monica-infra-messaging` → `references/data-channels.md` for the registrar API, lifetime, manual activation and delivery contracts.

The application catalog and source analysis classify the declaration as `DataChannelSetup` even when the host does not activate it. Its full type name identifies the definition. Listing a definition never invokes its constructor or `Setup`. Endpoints and middleware describe individual stages, each pipeline has its own instance identity.

For a handled parsing failure log one exception with `{ChannelId}` and `{ChannelInstanceId}` from the live pipeline. Let propagated failures reach the existing boundary. Reporting a completed delivery does not certify successful parsing. Publish business progress where the operation actually succeeds.
