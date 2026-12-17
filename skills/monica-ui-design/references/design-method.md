# Design a page around the user's next decision

Write the route's question and the action that answers it. Compare the existing page with the public data, authorization and write contracts. Inspect a running host read-only when useful. Decide which question remains unanswered before choosing a layout.

## 1. Choose the simplest useful view

| Task | Lead with | Preserve |
| --- | --- | --- |
| Create or edit a record | The object, editable values and next action | Draft, validation, cancel, conflict and confirmation |
| Look up a record | Search and recognizable results | Selection, exact identity, back navigation |
| Resolve a blocked operation | What happened and what the user can do | Access boundaries and safe recovery |
| Investigate a system | The current decision and supporting evidence | Capture time, scope, cause and drill-down |

Use the product's established workflow for a business page. On a Console workbench, look for an existing owner for the search, collection, selection and commands. Reuse the host's shell if present. A small form or state page can stand on its own.

## 2. Separate peer questions

Give independently addressable tools their own routes. Use local tabs for different views of the same task. Keep related routes recognizable through shared vocabulary, context and navigation. Move repeated facts to the object that owns them.

The scheduler illustrates this split. Follow the actual deployment's policy and retention settings.

| Route | Question | Useful evidence | Next step |
| --- | --- | --- | --- |
| Overview | Which definitions need attention now? | Definitions affected out of those present, running work and upcoming occurrences | Open the responsible job |
| Catalog | What controls this job? | Schedule, declared values, overrides, effective values and revision | Edit policy or inspect executions for this job |
| Execution ledger | What happened in this range? | Retained records by outcome, coverage boundary and captured policy | Inspect one attempt |

A definition observation establishes publication freshness. A process heartbeat establishes liveness. A projected occurrence can still be skipped when capacity is full. Show the policy captured at admission when explaining an execution. These distinctions decide which facts belong together.

## 3. Define every judgment

For each conclusion, name the source, population, time window, denominator, threshold, minimum sample, exclusions and missing-data behavior. Prefer the domain's rule. Record any proposed rule separately so a fixture cannot silently become production policy.

For example, to flag an unusually long run, establish which retained completions define normal duration, the minimum elapsed time and what to show without enough completions. For frequent skips, check whether overlap throttling is expected for that cadence. An empty or pruned window alone cannot establish health.

Use a concrete finding only when the evidence supports it. “Of the three jobs whose latest run failed, two run hourly with retries disabled” connects outcome, cadence and policy. Link each affected record, omit clauses without data and show a calm state when no attention rule matches. State any limits on completeness.

## 4. Draw the scope of each control

Place each control next to the region it changes. In a ledger the range, owner and query might scope the whole view while status chips narrow just the table and lanes. Label the total accordingly. If an option count predicts the result of choosing that option, calculate it with the other filters applied and its own filter excluded.

Keep defaults, shipped query keys and useful links between pages. Distinguish addressable selections from local drafts. For Console query controls follow `$monica-ui-development` → `references/native-controls.md#compose-url-filters`. Record any intentional history override and demonstrate what Back restores.

## 5. Choose evidence people can inspect

Use a chart when its structure answers a question more quickly than a list.

- Show actual and planned time on opposite sides of the capture instant. Mark gaps from retention. A quiet lane may link to a known earlier outcome.
- To compare owners and cadences, place each real definition in a matrix and let headers filter the inventory. Explain how a record with several problems gets its displayed severity.
- When successes overwhelm rare failures, give each outcome lane a labelled peak or draw rare events individually. A difference in scale must remain visible. Pair color with text or shape.

Give pointer readouts a keyboard and touch equivalent. For a dense instrument, use one focus entry, arrow movement, Home and End, a named selection or zoom action and Escape to clear. Provide exact values in a caption or equivalent table. Offer a non-drag route to the same range. See `$monica-ui-development` → `references/monica-visual-language.md#component-vocabulary` for Console treatments.

## 6. Model actions and state transitions

Record who can act, the exact target and revision, the payload, confirmation, pending state and visible outcome. In a policy editor distinguish inherit, force enabled and force disabled. An explicit false can override a declared true. If the API replaces the whole override set, preserve unchanged overrides. Name the eligible count and exclusions before a batch action. Give a disruptive confirmation a safe initial focus.

Plan how the page handles an empty collection, no matches, a failed refresh, an inaccessible or expired selection and a conflict during save. A retained snapshot keeps its capture time. Freeze evidence tied to that snapshot and identify any independent live clock. Keep long identities complete for search and copying. Demonstrate where the user lands after a write, cancellation or closed inspector.

Finish with the [prototype and handoff](aesthetics-guidelines.md) appropriate to the task.
