# Host the text comparison workbench

Reference `Monica.Utilities.UI` in a Web host. Register `monica.AddDiffHighlightUI()` inside `builder.AddMonica(...)`, then call `app.UseMonica()` and `app.MapMonica()`. The module includes the comparison service, localization and Console. The default Shell is optional. Protect `/diff-highlight-debug` through host access (`$monica-infra-ui` → `references/shell-and-access.md`).

Grant `DiffHighlight.View` for the workbench and calls to the scoped `DiffHighlightFacade`. Comparison runs in process.

The workbench starts in Character mode. It keeps the last accepted comparison separate from the current drafts. Editing a draft marks that result stale. Compare again to update it. The character detail limit is clamped to 100 through 1000. Clearing it or entering an incomplete number retains the previous limit. Comparing two empty drafts deliberately produces an empty result, distinct from a comparison that has not run. A manual comparison with the drafts open focuses the accepted result on compact layouts, including hosts without the default Shell.

For an embedded viewer, use `$monica-ui-components` → `references/diff.md`.
