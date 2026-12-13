"""Reference navigation follows actual Markdown links and preserves task boundaries."""

from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

from scripts.agent_skill_references import (
    MAX_INFRA_ENTRYPOINT_WORDS,
    MAX_TROUBLESHOOTING_ENTRYPOINT_WORDS,
    REFERENCE_HEADING_REQUIRED_WORDS,
    REFERENCE_MAX_PARAGRAPH_WORDS,
    REFERENCE_SPLIT_WARNING_WORDS,
    audit_reference_health,
    github_heading_slugs,
    validate_entrypoint_budget,
    validate_reference_navigation,
    validate_named_skill_references,
)


class SkillReferenceNavigationTests(unittest.TestCase):
    def setUp(self) -> None:
        self.workspace = tempfile.TemporaryDirectory()
        self.addCleanup(self.workspace.cleanup)
        self.root = Path(self.workspace.name).resolve()
        self.skill = self.root / "skills" / "monica-infra-example"

    def write(self, path: str, content: str) -> Path:
        destination = self.skill / path
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_text(content, encoding="utf-8", newline="")
        return destination

    def validate(self) -> list[str]:
        return validate_reference_navigation(self.skill, self.root)

    def test_entrypoint_budget_accepts_grouped_multiline_tables_and_excludes_frontmatter(self) -> None:
        lines = ["## Group", "", "| Task | Read |", "| --- | --- |"]
        lines.extend(f"| Task {index} | [Doc](references/doc.md) |" for index in range(35))
        entrypoint = self.write(
            "SKILL.md",
            "\ufeff---\r\nname: example\r\ndescription: Select work.\r\n---\r\n\r\n"
            + "\r\n".join(lines) + "\r\n\r\n",
        )
        self.assertEqual([], validate_entrypoint_budget(entrypoint))

    def test_entrypoint_budget_reports_excess_body_words(self) -> None:
        entrypoint = self.write("SKILL.md", " ".join(["word"] * (MAX_INFRA_ENTRYPOINT_WORDS + 1)))
        errors = validate_entrypoint_budget(entrypoint)
        self.assertEqual(1, len(errors))
        self.assertIn("body words", errors[0])

    def test_entrypoint_budget_accepts_custom_troubleshooting_ceiling(self) -> None:
        entrypoint = self.write("SKILL.md", " ".join(["word"] * (MAX_INFRA_ENTRYPOINT_WORDS + 20)))
        self.assertEqual(
            [],
            validate_entrypoint_budget(entrypoint, max_words=MAX_TROUBLESHOOTING_ENTRYPOINT_WORDS),
        )

    def test_task_reference_is_uncapped_and_needs_no_overview(self) -> None:
        entrypoint = self.write("SKILL.md", "Read [the operation](references/operation.md).")
        self.write("references/operation.md", "Detailed contract.\n\n" * MAX_INFRA_ENTRYPOINT_WORDS)
        self.assertEqual([], validate_entrypoint_budget(entrypoint))
        self.assertEqual([], self.validate())

    def test_supports_direct_and_transitive_routes_with_cycles(self) -> None:
        self.write("SKILL.md", "| Task | Read |\n| --- | --- |\n| Setup | [Overview](references/overview.md) |\n")
        self.write("references/overview.md", "For a write operation, read [Transactions](transactions.md).")
        self.write("references/transactions.md", "Prerequisites: [Overview](overview.md).")
        self.assertEqual([], self.validate())

    def test_an_isolated_reference_cycle_is_not_discoverable(self) -> None:
        self.write("SKILL.md", "# Skill\n")
        self.write("references/a.md", "[B](b.md)")
        self.write("references/b.md", "[A](a.md)")
        errors = self.validate()
        self.assertEqual(2, len(errors))
        self.assertTrue(all("unreachable" in error for error in errors), errors)

    def test_every_published_markdown_extension_requires_a_route(self) -> None:
        self.write("SKILL.md", "# Skill\n")
        self.write("references/setup.markdown", "# Setup\n")
        self.write("references/advanced.MD", "# Advanced\n")
        errors = self.validate()
        self.assertEqual(2, len(errors))
        self.assertTrue(all("unreachable" in error for error in errors), errors)
        self.write("SKILL.md", "[Setup](references/setup.markdown)\n\n[Advanced](references/advanced.MD)")
        self.assertEqual([], self.validate())

    def test_renaming_a_topic_requires_updating_its_incoming_route(self) -> None:
        self.write("SKILL.md", "[Transaction guide](references/transactions.md)")
        self.write("references/transactions.md", "# Transactions\n").rename(self.skill / "references/operations.md")
        errors = self.validate()
        self.assertTrue(any("missing Markdown target" in error for error in errors), errors)
        self.assertTrue(any("operations.md" in error and "unreachable" in error for error in errors), errors)

    def test_code_examples_and_unused_link_definitions_do_not_create_routes(self) -> None:
        self.write("SKILL.md", """---
name: example
description: '[Overview](references/overview.md)'
---
# Skill
`[Overview](references/overview.md)`

```markdown
[Overview](references/overview.md)
[Missing](missing.md)
```

[unused]: references/overview.md
""")
        self.write("references/overview.md", "# Overview\n")
        errors = self.validate()
        self.assertEqual(1, len(errors))
        self.assertIn("unreachable", errors[0])

    def test_reference_style_links_resolve_encoded_paths_and_fragments(self) -> None:
        self.write("SKILL.md", "Read [the operation][operation].\n\n[operation]: references/write%20operation.md?mode=local#commit\n")
        self.write("references/write operation.md", "# Commit\n")
        self.assertEqual([], self.validate())

    def test_markdown_parsing_handles_parentheses_and_formatted_labels(self) -> None:
        self.write("SKILL.md", "Read [**advanced** setup](references/setup(advanced).md).")
        self.write("references/setup(advanced).md", "# Setup\n")
        self.assertEqual([], self.validate())

    def test_cross_skill_links_are_checked_but_do_not_hide_local_orphans(self) -> None:
        self.write("SKILL.md", "[Another skill](../monica-infra-other/SKILL.md)")
        self.write("../monica-infra-other/SKILL.md", "[Return](../monica-infra-example/references/orphan.md)")
        self.write("references/orphan.md", "# Orphan\n")
        errors = self.validate()
        self.assertEqual(1, len(errors))
        self.assertIn("unreachable", errors[0])

    def test_missing_cross_skill_topic_is_reported(self) -> None:
        self.write("SKILL.md", "[Outbox](../monica-infra-persistence/references/transactional-events.md)")
        errors = self.validate()
        self.assertEqual(1, len(errors))
        self.assertIn("missing Markdown target", errors[0])

    def test_external_urls_anchors_and_non_markdown_assets_are_not_topic_routes(self) -> None:
        self.write("SKILL.md", """# Skill
[External](https://example.test/guide.md)
[Protocol-relative](//example.test/guide.md)
[Section](#skill)
[Tool](scripts/tool.py)
![Diagram](assets/diagram.svg)
""")
        self.assertEqual([], self.validate())

    def test_link_cannot_escape_the_repository_or_use_an_absolute_path(self) -> None:
        for href in ("../../../outside.md", "/references/overview.md", "C:/missing.md", "D:%5Creferences%5Coverview.md"):
            with self.subTest(href=href):
                self.write("SKILL.md", f"[Guide]({href})")
                errors = self.validate()
                self.assertEqual(1, len(errors))
                self.assertIn("must stay relative", errors[0])

    def test_github_heading_slugs_match_em_dash_and_duplicates(self) -> None:
        body = (
            "# Title\n\n"
            "### P2 — Broken layout containment, sizing, or scroll ownership\n\n"
            "## Repeat\n\n"
            "## Repeat\n"
        )
        slugs = github_heading_slugs(body)
        self.assertIn("p2--broken-layout-containment-sizing-or-scroll-ownership", slugs)
        self.assertIn("repeat", slugs)
        self.assertIn("repeat-1", slugs)

    def test_missing_anchors_are_errors_but_reference_style_is_advisory(self) -> None:
        self.write(
            "SKILL.md",
            "[Broken](references/big.md#missing-anchor)\n\n"
            "See `$monica-other` (`references/other.md#bad-anchor`).\n",
        )
        self.write("../monica-other/SKILL.md", "# Other\n")
        self.write("../monica-other/references/other.md", "# Other\n\n## Valid\n")
        long_para = " ".join(["word"] * (REFERENCE_MAX_PARAGRAPH_WORDS + 5))
        repeated_short = "\n\n".join(["short prose line"] * ((REFERENCE_SPLIT_WARNING_WORDS // 3) + 10))
        self.write(
            "references/big.md",
            f"# Big\n\n{long_para}\n\n{repeated_short}\n",
        )
        warnings = audit_reference_health(self.skill, self.root)
        self.assertFalse(any("anchor" in warning for warning in warnings))
        self.assertTrue(any("missing heading anchor in link" in error for error in self.validate()))
        route_errors = validate_named_skill_references(self.skill, self.root)
        self.assertTrue(any("missing heading anchor in named skill reference" in error for error in route_errors))
        self.assertTrue(any("no '##' headings" in w for w in warnings), warnings)
        self.assertTrue(any("longest prose paragraph" in w for w in warnings), warnings)
        self.assertTrue(any(f"advisory threshold {REFERENCE_SPLIT_WARNING_WORDS}" in w for w in warnings), warnings)

    def test_named_skill_routes_resolve_in_canonical_pool_across_inline_forms(self) -> None:
        self.write("../monica-other/SKILL.md", "# Other\n")
        self.write("../monica-other/references/present.md", "## Valid\n")
        self.write("SKILL.md", (
            "See `$monica-other` (`references/present.md#valid`, “Title”).\n\n"
            "| Task | Route |\n| --- | --- |\n"
            "| Retry | `$monica-other` → `references/present.md` or `references/absent.md` |\n\n"
            "See `$monica-other`, `references/moved.md`.\n\n"
            "```text\n`$monica-other` (`references/example.md`)\n```\n"
        ))
        errors = validate_named_skill_references(self.skill, self.root)
        self.assertEqual(2, len(errors), errors)
        self.assertTrue(any("references/absent.md" in error for error in errors))
        self.assertTrue(any("references/moved.md" in error for error in errors))

    def test_named_routes_in_plain_prose_require_existing_files_and_anchors(self) -> None:
        self.write("../monica-other/SKILL.md", "# Other")
        self.write("../monica-other/references/topic.md", "## First\n\n## First")
        self.write("SKILL.md", (
            "$monica-other references/topic.md#first-1 and references/topic.md#missing.\n\n"
            "`$monica-other` → references/missing.md.\n\n"
            "$monica-other is independent of `references/unrelated.md`.\n"
        ))
        errors = validate_named_skill_references(self.skill, self.root)
        self.assertEqual(2, len(errors), errors)
        self.assertIn("#missing", errors[0])
        self.assertIn("references/missing.md", errors[1])

    def test_missing_local_and_cross_skill_headings_fail_navigation(self) -> None:
        self.write("../monica-other/SKILL.md", "# Other")
        self.write("SKILL.md", "# Local\n[Here](#gone) [There](../monica-other/SKILL.md#gone)")
        errors = self.validate()
        self.assertEqual(2, len(errors), errors)
        self.assertTrue(all("missing heading anchor" in error for error in errors))

    def test_named_routes_require_a_skill_and_a_local_target(self) -> None:
        self.write("../monica-other/SKILL.md", "# Other")
        self.write("../monica-orphan/references/topic.md", "# Topic")
        self.write("SKILL.md", (
            "$monica-orphan `references/topic.md`\n\n"
            "`$monica-other references/../SKILL.md`\n\n"
            "`$monica-other` → `SKILL.md#other`\n"
        ))
        errors = validate_named_skill_references(self.skill, self.root)
        self.assertEqual(2, len(errors), errors)
        self.assertIn("unknown named skill", errors[0])
        self.assertIn("nonlocal", errors[1])

    def test_audit_reference_health_is_clean_for_structured_references_with_valid_anchors(self) -> None:
        self.write(
            "SKILL.md",
            "[Section](references/clean.md#p2--broken-layout)\n",
        )
        body = (
            "# Clean\n\n"
            "## P2 — Broken layout\n\n"
            + ("\n\n".join(["concise sentence here."] * (REFERENCE_HEADING_REQUIRED_WORDS // 6)))
        )
        self.write("references/clean.md", body)
        self.assertEqual([], audit_reference_health(self.skill, self.root))


if __name__ == "__main__":
    unittest.main()
