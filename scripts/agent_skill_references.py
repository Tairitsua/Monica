"""Bound task-selection entrypoints and check navigation and reference health."""

from __future__ import annotations

import re
from pathlib import Path
from urllib.parse import unquote, urlsplit

try:
    from markdown_it import MarkdownIt
except ImportError:  # The validator reports the required dependency explicitly.
    MarkdownIt = None


FRONTMATTER = re.compile(r"\A---\r?\n.*?\r?\n---(?:\r?\n|$)", re.DOTALL)
MARKDOWN_SUFFIXES = {".md", ".markdown"}
MAX_INFRA_ENTRYPOINT_WORDS = 500
MAX_TROUBLESHOOTING_ENTRYPOINT_WORDS = 600
REFERENCE_HEADING_REQUIRED_WORDS = 600
REFERENCE_MAX_PARAGRAPH_WORDS = 180
REFERENCE_SPLIT_WARNING_WORDS = 2500


def validate_entrypoint_budget(
    entrypoint: Path,
    *,
    max_words: int = MAX_INFRA_ENTRYPOINT_WORDS,
) -> list[str]:
    """Limit activation context by word count, excluding frontmatter and outer blank lines.

    Physical lines are intentionally uncapped so entrypoints can use section headings,
    blank lines, and one-decision-per-row tables for clear routing.
    """
    body = FRONTMATTER.sub("", entrypoint.read_text(encoding="utf-8-sig"), count=1).strip()
    actual = len(body.split())
    if actual > max_words:
        return [
            f"{entrypoint}: skill entrypoint has {actual} body words "
            f"(limit {max_words}); keep selection guidance here and move execution detail "
            "to its owning reference without compressing the prose"
        ]
    return []


def markdown_documents(root: Path) -> list[Path]:
    """Use the same Markdown file inventory for navigation and publication."""
    return sorted(
        path for path in root.rglob("*")
        if path.is_file() and path.suffix.lower() in MARKDOWN_SUFFIXES
    )


def github_heading_slugs(body: str) -> set[str]:
    """Compute GitHub-compatible heading anchors from Markdown body text."""
    if MarkdownIt is None:
        return set()
    parser = MarkdownIt("commonmark").enable("table")
    tokens = parser.parse(FRONTMATTER.sub("", body, count=1))
    counts: dict[str, int] = {}
    slugs: set[str] = set()
    index = 0
    while index < len(tokens):
        token = tokens[index]
        if token.type == "heading_open" and index + 1 < len(tokens):
            inline = tokens[index + 1]
            plain = "".join(
                child.content
                for child in (inline.children or [])
                if child.type in {"text", "code_inline"}
            )
            base = _gfm_slug(plain)
            if base:
                seen = counts.get(base, 0)
                counts[base] = seen + 1
                slugs.add(base if seen == 0 else f"{base}-{seen}")
        index += 1
    return slugs


def _gfm_slug(text: str) -> str:
    lowered = text.strip().lower()
    cleaned = re.sub(r"[^\w\s-]", "", lowered)
    return cleaned.replace(" ", "-")


def named_skill_targets(children):
    """Read inline routes such as `$monica-name` → `references/a.md` or `references/b.md`."""
    skill = None
    for token in children:
        if token.type == "code_inline":
            if re.fullmatch(r"\$monica-[a-z0-9-]+", token.content):
                skill = token.content[1:]
                continue
            if skill and token.content.startswith("references/"):
                path, _, fragment = token.content.partition("#")
                if Path(path).suffix.lower() in MARKDOWN_SUFFIXES:
                    yield skill, unquote(path), unquote(fragment).lower()
                    continue
        elif token.type == "softbreak":
            continue
        elif token.type == "text" and re.fullmatch(r"[\s(,:→]*(?:(?:and|or)\s+)?", token.content):
            continue
        skill = None


def validate_named_skill_references(skill_root: Path, repository_root: Path) -> tuple[list[str], list[str]]:
    """Resolve optional-skill routes in the canonical pool, independently of installed profiles."""
    if MarkdownIt is None:
        return ["The markdown-it-py package is required to validate named skill routes."], []
    errors: list[str] = []
    warnings: list[str] = []
    slug_cache: dict[Path, set[str]] = {}
    parser = MarkdownIt("commonmark").enable("table")
    for source in [skill_root / "SKILL.md", *markdown_documents(skill_root / "references")]:
        body = FRONTMATTER.sub("", source.read_text(encoding="utf-8-sig"), count=1)
        for block in parser.parse(body):
            for skill, path, fragment in named_skill_targets(block.children or []):
                owner = repository_root / "skills" / skill
                target = (owner / path).resolve()
                route = f"${skill} ({path})"
                if not target.is_relative_to((owner / "references").resolve()) or not target.is_file():
                    errors.append(f"{source.relative_to(repository_root)}: missing or nonlocal named skill reference: {route}")
                elif fragment:
                    if target not in slug_cache:
                        slug_cache[target] = github_heading_slugs(target.read_text(encoding="utf-8-sig"))
                    if fragment not in slug_cache[target]:
                        warnings.append(f"{source.relative_to(repository_root)}: missing heading anchor in named skill reference: {route}#{fragment}")
    return errors, warnings


def validate_reference_navigation(skill_root: Path, repository_root: Path) -> list[str]:
    """Require existing relative Markdown targets and locally reachable references.

    Cross-skill and repository-source links are checked for existence, but only
    links within this skill establish reachability from its entrypoint. Markdown
    examples in code blocks and inline code are not navigation. Heading fragments
    are audited separately as non-blocking warnings.
    """
    if MarkdownIt is None:
        return ["The markdown-it-py package is required; install scripts/requirements-agent-skills.txt."]

    repository_root = repository_root.resolve()
    skill_root = skill_root.resolve()
    entrypoint = skill_root / "SKILL.md"
    references = set(markdown_documents(skill_root / "references"))
    documents = {entrypoint, *references}
    edges: dict[Path, set[Path]] = {path: set() for path in documents}
    errors: list[str] = []
    parser = MarkdownIt("commonmark").enable("table")

    for source in sorted(documents):
        label = source.relative_to(repository_root).as_posix()
        if not source.resolve().is_relative_to(skill_root) or not source.is_file():
            errors.append(f"{label}: missing or nonlocal skill document")
            continue
        body = FRONTMATTER.sub("", source.read_text(encoding="utf-8-sig"), count=1)
        for block in parser.parse(body):
            for token in block.children or []:
                if token.type != "link_open":
                    continue
                href = token.attrGet("href") or ""
                url = urlsplit(href)
                relative = Path(unquote(url.path))
                if relative.suffix.lower() not in MARKDOWN_SUFFIXES:
                    continue
                if re.match(r"^[a-zA-Z]:[/\\]", unquote(href)) or url.scheme.lower() == "file":
                    errors.append(f"{label}: Markdown link must stay relative to the repository: {href}")
                    continue
                if url.scheme or url.netloc or not url.path:
                    continue
                target = (source.parent / relative).resolve()
                if relative.is_absolute() or not target.is_relative_to(repository_root):
                    errors.append(f"{label}: Markdown link must stay relative to the repository: {href}")
                elif not target.is_file():
                    errors.append(f"{label}: missing Markdown target: {href}")
                elif target in documents:
                    edges[source].add(target)

    reached: set[Path] = set()
    pending = [entrypoint]
    while pending:
        source = pending.pop()
        if source not in reached:
            reached.add(source)
            pending.extend(edges[source] - reached)
    for reference in sorted(references - reached):
        errors.append(
            f"{reference.relative_to(repository_root).as_posix()}: "
            "reference is unreachable from SKILL.md; add a task-specific Markdown link"
        )
    return errors


def audit_reference_health(skill_root: Path, repository_root: Path) -> list[str]:
    """Emit non-blocking maintainability warnings for references and fragment anchors."""
    if MarkdownIt is None:
        return []

    repository_root = repository_root.resolve()
    skill_root = skill_root.resolve()
    entrypoint = skill_root / "SKILL.md"
    references = sorted(markdown_documents(skill_root / "references"))
    documents = [entrypoint, *references] if entrypoint.is_file() else references
    parser = MarkdownIt("commonmark").enable("table")
    slug_cache: dict[Path, set[str]] = {}
    warnings: list[str] = []

    def slugs_for(path: Path) -> set[str]:
        resolved = path.resolve()
        if resolved not in slug_cache:
            slug_cache[resolved] = github_heading_slugs(resolved.read_text(encoding="utf-8-sig"))
        return slug_cache[resolved]

    for source in documents:
        label = source.relative_to(repository_root).as_posix()
        raw_body = FRONTMATTER.sub("", source.read_text(encoding="utf-8-sig"), count=1)
        tokens = parser.parse(raw_body)

        for block in tokens:
            for token in block.children or []:
                if token.type != "link_open":
                    continue
                href = token.attrGet("href") or ""
                url = urlsplit(href)
                if url.scheme or url.netloc or not url.fragment:
                    continue
                fragment = unquote(url.fragment).lower()
                if not url.path:
                    target = source
                else:
                    relative = Path(unquote(url.path))
                    if relative.suffix.lower() not in MARKDOWN_SUFFIXES:
                        continue
                    target = (source.parent / relative).resolve()
                    if not target.is_relative_to(repository_root) or not target.is_file():
                        continue
                if fragment not in slugs_for(target):
                    warnings.append(f"{label}: missing heading anchor in link: {href}")


    for reference in references:
        label = reference.relative_to(repository_root).as_posix()
        body = FRONTMATTER.sub("", reference.read_text(encoding="utf-8-sig"), count=1)
        tokens = parser.parse(body)
        word_count = len(body.split())
        h2_count = sum(1 for token in tokens if token.type == "heading_open" and token.tag == "h2")

        if word_count > REFERENCE_SPLIT_WARNING_WORDS:
            warnings.append(
                f"{label}: reference has {word_count} words "
                f"(advisory threshold {REFERENCE_SPLIT_WARNING_WORDS}); consider splitting by task"
            )
        if word_count > REFERENCE_HEADING_REQUIRED_WORDS and h2_count == 0:
            warnings.append(
                f"{label}: reference has {word_count} words with no '##' headings; "
                "add task-oriented sections for direct lookup"
            )

        max_para_words = 0
        index = 0
        while index < len(tokens):
            if tokens[index].type == "paragraph_open" and index + 1 < len(tokens):
                para_text = tokens[index + 1].content or ""
                max_para_words = max(max_para_words, len(para_text.split()))
            index += 1
        if max_para_words > REFERENCE_MAX_PARAGRAPH_WORDS:
            warnings.append(
                f"{label}: longest prose paragraph has {max_para_words} words "
                f"(advisory limit {REFERENCE_MAX_PARAGRAPH_WORDS}); prefer shorter paragraphs, lists, or tables"
            )

    return warnings
