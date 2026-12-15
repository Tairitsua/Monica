# Utilities workspaces

Grant `Utilities.TextTransform` for local text and JSON conversions. Grant `Utilities.ConnectivityProbe` only to operators trusted to initiate network traffic from this host. The probe is a host-control operation. Presets and text access never grant it. Each page and scoped facade checks its own permission.

Reference `Monica.Utilities.UI` from the host to use the toolbox and configure its services.

`AddUtilitiesUI()` contributes connectivity diagnostics at `/ui/utilities` and text/JSON transformation at `/ui/utilities/text`, bringing Utilities, Localization, and Shell UI under the host's shell access policy (`$monica-infra-ui`, `references/shell-and-access.md`).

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

## Connectivity probes and text transforms

- **Connectivity (`/ui/utilities`):** executes ICMP echo, TCP connect, and HTTP/HTTPS GET from the **application host** (minimum 250 ms timeout per network stage; HTTP redirects disabled). Any HTTP response (including 404 or 503) proves application contact; HTTPS certificate validation is enabled by default and per-request bypass resets on reset or protocol switch. The Blazor circuit retains up to 20 recent probe runs in memory until full reload.
- **Text transforms (`/ui/utilities/text`):** decodes JSON-style escapes (bounded to 5 unwrapping layers while preserving Unicode), formats JSON, and minifies JSON. Reported lengths use .NET UTF-16 code units.
