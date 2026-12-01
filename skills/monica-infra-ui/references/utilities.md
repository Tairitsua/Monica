# Utilities workspaces

`AddUtilitiesUI()` contributes two Infrastructure destinations to the shell: connectivity at
`/ui/utilities` and text transformation at `/ui/utilities/text`. It requires the Utilities,
Localization, and Shell UI modules through its module descriptor. Existing shell access policy
applies to both pages; the UI module does not introduce a separate authentication scheme.

```csharp
builder.AddMonica(monica =>
{
    monica.AddUtilitiesUI();
    monica.AddUtilities(options =>
    {
        options.DefaultProbeTimeoutMilliseconds = 3000;
        options.MaximumProbeTimeoutMilliseconds = 30000;
        options.DefaultHttpRequestPath = "/";
    });
});
```

The explicit `AddUtilities` call configures the dependency already required by the UI module.
The shown option values are the defaults. `ModuleUtilitiesUIOption.ProbePresets` optionally lists
host-owned `ConnectivityProbePreset` entries. Each entry supplies an operator-facing label and
a `ConnectivityProbeRequest`. Presets are empty by default. Selecting a preset or a trail record
fills the draft. The operator must still submit the probe.

The connectivity form previews the normalized target. Enter a host name or IP address separately
from the HTTP path. The service accepts a minimum of 250 ms, uses the configured maximum, and
applies the normalized timeout to each network operation. The total can be longer. Probes execute
from the application host.

Connectivity supports ICMP echo, TCP connection, and HTTP/HTTPS GET after the TCP check. The
execution chain and timeout ruler lead to the wire evidence for each stage. DNS has no independent
timer. Absent latency stays unavailable, and an HTTP stage skipped after a TCP failure is marked
as such. Redirects are disabled. An HTTP response, including 404 or 503, establishes application
contact. Its status code is shown separately so operators can assess application health.

A new probe keeps the previous completed evidence visible until it finishes. An expected network
failure produces structured evidence. Invalid input or an execution failure can produce a failed
result envelope that clears the latest display. The session trail keeps up to 20 completed runs,
including structured network failures, with their submitted requests. Reset and failed envelopes
leave the trail available. The evidence drawer can open or reload a retained run. Protocol
suggestions prepare the next draft for manual submission.

HTTPS certificate validation is enabled by default. The explicit bypass checkbox applies to that
request only and resets when leaving HTTPS or resetting the form. Completed evidence uses the
accepted request snapshot for the requested policy. A failed HTTPS result can also identify a
certificate rejection. Only that observed failure offers the certificate-bypass draft action.

Text operations decode JSON-style escapes, format JSON, or minify JSON. The real transform service
retains readable Unicode, bounds escape decoding and JSON string unwrapping to five layers,
and trims input for format and minify. For multiply quoted JSON, decode the escaped text, reuse
the output as input, and then format. Reported lengths are .NET UTF-16 code units. Unchanged decoding
is a valid completion. A failed attempt preserves the previous successful output and metadata.
The provenance drawer shows the accepted input and the last attempted input, and can reload
the accepted input into the draft.

Editing the draft leaves its previous output available. The workbench marks drift and failed
attempts separately. Copy uses the retained output as shown, and line wrapping changes
presentation only. Reusing output copies it to the draft and clears the error. Clear removes
the editors and their provenance.

The two scoped UI states belong to the Blazor circuit. Panels borrow them, so working drafts and
accepted results survive sibling navigation. A panel owns its in-flight invocation and lifetime
cancellation; route departure cancels and drains that invocation without disposing borrowed state
or facades. Canceled or reset work cannot publish a late result or error. A full reload starts
a new circuit and drops both drafts and the probe trail.

Connectivity supports `stage=dns|ping|tcp|http`, `sheet=evidence|history|options`, and an optional
`run` ID. Run IDs only resolve in their originating circuit and can expire when the trail rolls
over. A missing run offers a return to the latest probe. Text supports `sheet=provenance|options`.
Opening a drawer participates in browser Back and Forward. Stage and tab navigation update the
current URL without adding a history entry for each change.

Component authoring and responsive evidence review follow the working-interface language in
`$monica-ui-development` (`references/monica-workbench-design-language.md`).
