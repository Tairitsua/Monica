# Utilities workspaces

Grant `Utilities.TextTransform` for local text and JSON conversions. Grant `Utilities.ConnectivityProbe` only to operators trusted to initiate network traffic from this host. The probe is a host-control operation. Presets and text access never grant it. Each page and scoped facade checks its own permission.

Reference `Monica.Utilities.UI` from the host to use the toolbox and configure its services.

`AddUtilitiesUI()` contributes connectivity diagnostics at `/ui/utilities` and text/JSON transformation at `/ui/utilities/text`, requiring Utilities, Localization, and Console. The default Shell is optional. See `$monica-infra-ui` (`references/shell-and-access.md`) for host access.

## Register and configure presets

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

Shown values are defaults. Configure optional host-owned presets via `ModuleUtilitiesUIOption.ProbePresets` (`ConnectivityProbePreset`, empty by default); selecting a preset populates the draft without auto-submitting.

Switching between tools within the same circuit preserves both drafts. Leaving connectivity cancels an in-flight probe. The trail holds completed requests and their responses independently of later edits. A malformed port or timeout blocks submission. Only HTTP and HTTPS support an empty port, resolved to 80 and 443 respectively. An empty timeout uses the configured default.

After a completed run, arrow keys and Home/End select a stage and move focus within the trace. Escape clears the selection and focuses the first stage. The trace loads its keyboard effects through `MoElementModule` only after the first result creates stage buttons. Its disposal does not wait for a keyboard or scroll acknowledgement. This lifetime is independent of cancelling the probe.

## Connectivity probes and text transforms

- **Connectivity (`/ui/utilities`):** executes ICMP echo, TCP connect, and HTTP/HTTPS GET from the **application host** (minimum 250 ms timeout per network stage; HTTP redirects disabled). Any HTTP response (including 404 or 503) proves application contact; HTTPS certificate validation is enabled by default and per-request bypass resets on reset or protocol switch. The Blazor circuit retains up to 20 recent probe runs in memory until full reload.
- **Text transforms (`/ui/utilities/text`):** decodes JSON-style escapes (bounded to 5 unwrapping layers while preserving Unicode), formats JSON, and minifies JSON. Failed attempts retain the last successful output. Restoring its source from the inspector dismisses the sheet and focuses the input. Reported lengths use .NET UTF-16 code units.
