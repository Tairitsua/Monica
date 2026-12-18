"""Check direct consumer routes and runnable application test excerpts."""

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

    def test_add_a_domain_and_command(self) -> None:
        entry = direct_targets(SKILLS / "monica-application/SKILL.md")
        architecture = "monica-application/references/03-unified-architecture.md"
        self.assertIn(f"{architecture}#physical-ownership", entry)
        self.assertIn(f"{architecture}#ownership-artifact-composition-and-compiled-metadata", entry)
        self.assertIn("monica-application-building-blocks/references/templates/operation.md#approve-an-order", entry)
        self.assert_task_routes(
            "templates/operation.md",
            "monica-application-building-blocks/references/templates/application-contract.md",
            "monica-infra-web/references/access-control.md#declare-and-enforce-a-permission",
        )

    def test_protect_a_product_page_and_its_command(self) -> None:
        page = "monica-application-ui/references/feature-development.md"
        permission = "monica-infra-web/references/access-control.md#declare-and-enforce-a-permission"
        for entry in ["monica-application", "monica-application-ui"]:
            self.assertIn(f"{page}#protect-a-product-page-and-command", direct_targets(SKILLS / entry / "SKILL.md"))
        targets = direct_targets(SKILLS / page)
        self.assertIn(permission, targets)
        self.assertIn("monica-application-building-blocks/references/templates/operation.md#approve-an-order", targets)

    def test_report_and_cancel_an_attempt(self) -> None:
        progress = "monica-infra-coordination/references/task-progress.md"
        self.assertIn(progress, direct_targets(SKILLS / "monica-application/SKILL.md"))
        self.assert_task_routes("scenarios/composition-by-semantics.md", progress)
        self.assertIn("monica-infra-jobs/references/scheduler-operations.md#enqueue-trigger-and-cancel",
                      direct_targets(SKILLS / progress))

    def test_verify_a_repository_write(self) -> None:
        scenario = "monica-application-unit-testing/references/templates.md"
        self.assertIn(f"{scenario}#repository-writes", direct_targets(SKILLS / "monica-application/SKILL.md"))
        self.assertIn("monica-application-unit-testing/references/database-isolation.md", direct_targets(SKILLS / scenario))

    def test_register_a_framework_module(self) -> None:
        registration = "monica-development/references/registration-runtime.md"
        self.assertIn(f"{registration}#declare-a-module", direct_targets(SKILLS / "monica-framework/SKILL.md"))
        owners = direct_targets(SKILLS / registration)
        self.assertIn("monica-architecture/references/module-layout.md", owners)
        self.assertIn("monica-unit-testing/references/standards.md#scenario-ownership", owners)

    def test_compose_cross_domain_transaction_and_invocation_semantics(self) -> None:
        self.assertIn(
            "monica-application-building-blocks/references/scenarios/composition-by-semantics.md#what-must-commit-together",
            direct_targets(SKILLS / "monica-application/SKILL.md"),
        )
        self.assert_task_routes(
            "scenarios/composition-by-semantics.md",
            "monica-infra-execution/references/invocation.md#application-hosts-placement-and-authority",
            "monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls",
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
        self.assertIn(f"{scenarios}#shared-local-calls", entry)
        self.assertIn(f"{scenarios}#remote-typed-calls", entry)
        self.assert_task_routes("scenarios/composition-by-semantics.md", f"{scenarios}#shared-local-calls")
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


class ApplicationExampleTests(unittest.TestCase):
    def test_scenario_snippets_are_excerpts_of_runnable_tests(self) -> None:
        tests = SKILLS.parent / "tests"
        reference = tests / "Test.Monica.Reference.Api/Composition"
        examples = {
            "Reference host": reference / "ReferenceApplicationTests.cs",
            "Typed operations": reference / "ReferenceApplicationTests.cs",
            "HTTP operations": reference / "ReferenceApplicationTests.cs",
            "Shared local calls": tests / "Test.Monica.Web/Application/TransactionBoundaryTests.cs",
            "Remote typed calls": reference / "InternalOperationTests.cs",
            "Repository writes": tests / "Test.Monica.Persistence/Repository/UnitOfWork/UnitOfWorkRepositoryCommitTests.cs",
        }
        page = SKILLS / "monica-application-unit-testing/references/templates.md"
        blocks = MarkdownIt("commonmark").parse(page.read_text(encoding="utf-8"))
        section = ""
        seen = set()

        def lines(source: str) -> str:
            return "\n".join(line.strip() for line in source.splitlines() if line.strip())

        for index, block in enumerate(blocks):
            if block.type == "heading_open" and block.tag == "h2":
                section = blocks[index + 1].content
            if block.type == "fence" and block.info == "csharp":
                with self.subTest(section=section):
                    self.assertIn(section, examples)
                    source = examples[section].read_text(encoding="utf-8-sig")
                    excerpt = lines(block.content)
                    self.assertTrue(excerpt)
                    self.assertTrue(excerpt in lines(source), f"Refresh {section} from {examples[section].name}")
                    seen.add(section)
        self.assertEqual(set(examples), seen)
