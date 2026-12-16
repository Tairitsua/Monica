# Host the text comparison workbench

Reference `Monica.Utilities.UI` in a Web host. Register `monica.AddDiffHighlightUI()` inside `builder.AddMonica(...)`, then call `app.UseMonica()` and `app.MapMonica()`. The module includes the comparison service, result envelopes, localization and Console. The default Shell is optional. Protect `/diff-highlight-debug` through host access (`$monica-infra-ui` → `references/shell-and-access.md`).

Grant `DiffHighlight.View` for the workbench, all three comparison routes and calls to the scoped `DiffHighlightFacade`. HTTP exposure and caller access are independent.

The workbench starts in Character mode. It keeps the last accepted comparison separate from the current drafts. Editing a draft marks that result stale. Compare again to update it. The character detail limit is clamped to 100 through 1000. Clearing it or entering an incomplete number retains the previous limit. Comparing two empty drafts deliberately produces an empty result, distinct from a comparison that has not run. A manual comparison with the drafts open focuses the accepted result on compact layouts, including hosts without the default Shell.

## Choose HTTP exposure independently

The module follows the host minimal API setting unless overridden. Use `monica.AddDiffHighlightUI(options => options.EnableMinimalApi = false)` for the page alone or set `EnableMinimalApi = true` to opt into these POST routes:

| Endpoint | Purpose |
| --- | --- |
| `/diff-highlight` | Compare old and new text with the submitted options. |
| `/diff-highlight/statistics` | Read change counts. |
| `/diff-highlight/identical` | Check whether the inputs compare equal. |

Page access does not establish endpoint authorization. Check host endpoint policy before sending sensitive drafts. If only an embedded viewer is needed, use `$monica-ui-components` → `references/diff.md` instead.
