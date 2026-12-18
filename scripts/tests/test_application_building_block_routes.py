"""Consumer tasks must reach their template and infrastructure owners without detours."""

from __future__ import annotations

import unittest
from pathlib import Path
from urllib.parse import unquote

from scripts.agent_skill_references import (
    FRONTMATTER,
    MarkdownIt,
    markdown_link_targets,
    named_skill_targets,
)


SKILLS = Path(__file__).resolve().parents[2] / "skills"
BLOCKS = SKILLS / "monica-application-building-blocks"


def direct_targets(source: Path) -> set[str]:
    body = FRONTMATTER.sub("", source.read_text(encoding="utf-8-sig"), count=1)
    targets: set[str] = set()

    def record(target: Path, fragment: str) -> None:
        path = target.relative_to(SKILLS).as_posix()
        targets.add(path)
        if fragment:
            targets.add(f"{path}#{fragment}")

    for block in MarkdownIt("commonmark").enable("table").parse(body):
        children = block.children or []
        for _, url, relative in markdown_link_targets(children):
            if not url.scheme and not url.netloc and url.path:
                record((source.parent / relative).resolve(), unquote(url.fragment).lower())
        for skill, path, fragment in named_skill_targets(children):
            record(SKILLS / skill / path, fragment)
    return targets


class ApplicationBuildingBlockRouteTests(unittest.TestCase):
    def test_application_routes_directly_to_building_blocks(self) -> None:
        targets = direct_targets(SKILLS / "monica-application/SKILL.md")
        self.assertIn("monica-application-building-blocks/SKILL.md", targets)
        self.assertIn("monica-application-building-blocks/references/scenarios/composition-by-semantics.md", targets)

    def test_compose_cross_domain_transaction_and_invocation_semantics(self) -> None:
        self.assert_task_routes(
            "scenarios/composition-by-semantics.md",
            "monica-infra-execution/references/invocation.md",
            "monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort",
        )

    def assert_task_routes(self, task: str, *owners: str) -> None:
        page = BLOCKS / "references" / task
        self.assertIn(page.relative_to(SKILLS).as_posix(), direct_targets(BLOCKS / "SKILL.md"))
        targets = direct_targets(page)
        for owner in owners:
            with self.subTest(task=task, owner=owner):
                self.assertIn(owner, targets)

    def test_publish_an_operation(self) -> None:
        self.assert_task_routes(
            "templates/application-contract.md",
            "monica-infra-execution/references/invocation.md",
        )

    def test_implement_a_command_or_query(self) -> None:
        self.assert_task_routes(
            "templates/operation.md",
            "monica-infra-execution/references/results.md",
            "monica-infra-persistence/references/transactions.md",
            "monica-infra-web/references/endpoints-and-execution.md",
        )

    def test_verify_typed_and_http_operations(self) -> None:
        testing = SKILLS / "monica-application-unit-testing"
        scenarios = "monica-application-unit-testing/references/templates.md"
        entry = direct_targets(testing / "SKILL.md")
        self.assertIn(f"{scenarios}#typed-operations", entry)
        self.assertIn(f"{scenarios}#http-operations", entry)
        self.assert_task_routes("scenarios/connected-use-case.md", f"{scenarios}#http-operations")

        owners = direct_targets(testing / "references/templates.md")
        self.assertIn("monica-infra-execution/references/invocation.md", owners)
        self.assertIn("monica-infra-web/references/endpoints-and-execution.md", owners)

    def test_persist_an_aggregate(self) -> None:
        self.assert_task_routes("templates/repository.md", "monica-infra-persistence/references/repositories.md")

    def test_react_in_the_writers_transaction(self) -> None:
        self.assert_task_routes(
            "scenarios/composition-by-semantics.md",
            "monica-infra-persistence/references/transactional-events.md",
        )

    def test_publish_and_receive_reliably(self) -> None:
        for task in ("templates/domain-event.md", "templates/event-handler.md"):
            with self.subTest(task=task):
                self.assert_task_routes(
                    task,
                    "monica-infra-persistence/references/transactional-events.md",
                    "monica-infra-messaging/references/event-bus.md",
                )

    def test_schedule_independent_work(self) -> None:
        self.assert_task_routes("templates/job.md", "monica-infra-jobs/references/scheduler.md")

    def test_run_a_continuous_consumer(self) -> None:
        self.assert_task_routes("templates/hosted-service.md", "monica-infra-hosting/references/hosted-services.md")
