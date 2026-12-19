# Host the text comparison workbench

Reference `Monica.Utilities.UI` in a Web host. Register `monica.AddDiffHighlightUI()` inside `builder.AddMonica(...)`, then call `app.UseMonica()` and `app.MapMonica()`. The module includes the comparison service, localization and Console. The default Shell is optional. Protect `/diff-highlight-debug` through host access (`$monica-infra-ui` → `references/shell-and-access.md`).

Grant `DiffHighlight.View` for this page. Embedded comparisons use the owning feature’s access rules and require no workbench grant. If the comparison exceeds its budget, reduce the input instead of treating the result as identical.

Character mode is the default. Its detail limit is clamped to 100 through 1,000. Editing a draft marks the accepted result stale until the next comparison.

For an embedded viewer, use `$monica-ui-components` → `references/diff.md`.
