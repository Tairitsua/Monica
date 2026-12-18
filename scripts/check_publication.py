#!/usr/bin/env python3
"""Validate the content of a Git push before it leaves a publishing clone."""
import argparse
import hashlib
import os
from pathlib import PurePosixPath
import subprocess
import sys

MIB = 1024 * 1024
FILE_LIMIT = MIB
PUSH_LIMIT = 10 * MIB
PROJECT = "Tairitsua/Monica"
PRIVATE_DOCUMENTS = tuple(b"." + ext for ext in
                          b"doc docm docx xls xlsm xlsx ppt pptm pptx pdf".split())
RESTRICTED = set("""
    png jpg jpeg gif bmp webp avif ico svg svgz heic tiff tif psd ai eps
    mp4 mov webm avi mkv m4v mpg mpeg wmv flv mp3 wav flac ogg m4a aac
    woff woff2 otf ttf eot pdf doc docm docx xls xlsm xlsx ppt pptm pptx
    zip gz bz2 xz tar tgz 7z rar br nupkg snupkg jar war dll exe so dylib
    lib a o obj pdb wasm class pyc db sqlite sqlite3 bin iso bundle pack
    patchbak bak tmp temp part swp swo cache log dump dmp user binlog
""".split())
TEMP_DIRS = set("""
    .tmp tmp temp .cache __pycache__ .pytest_cache node_modules bin obj
    artifacts testresults .next .ui-design .vs .idea .playwright
""".split())


class Rejected(Exception):
    pass


def git(*args, data=None):
    return subprocess.run(["git", "--no-replace-objects", *args], input=data,
                          stdout=subprocess.PIPE, check=True).stdout


def resolve(revision):
    return git("rev-parse", "--verify", "--end-of-options", revision + "^{commit}").strip().decode()


def changes(commits):
    if not commits:
        return set()
    rows = git("diff-tree", "--stdin", "--root", "-r", "-m", "-z", "--raw",
               "--no-abbrev", "--no-renames", "--no-commit-id", "--diff-filter=AMT",
               data=b"\n".join(commits) + b"\n").split(b"\0")
    return {(path, meta.split()[3], meta.split()[1])
            for meta, path in zip(rows[0:-1:2], rows[1::2])}


def introduced(base, tip):
    rows = git("rev-list", "--parents", tip, "^" + base).splitlines()
    if any(b" " not in row for row in rows):
        raise Rejected("Outgoing commits introduce unrelated Git history.")
    touched = changes([row.split()[0] for row in rows])
    # A history rewrite can reproduce an already published (path, content, mode).
    # Subtract only the replaced side of the fork, never older unrelated history.
    if touched:
        replaced = git("rev-list", base, "^" + tip).splitlines()
        touched -= changes(replaced)
    return touched


def path_reasons(path):
    p = PurePosixPath(os.fsdecode(path).lower())
    if p.suffix.lstrip(".") in RESTRICTED:
        yield "media, binary or temporary extension"
    if (TEMP_DIRS.intersection(p.parts[:-1]) or p.name.endswith("~")
            or p.name in {".ds_store", "thumbs.db", ".env"} or p.name.startswith(("~$", ".#"))):
        yield "temporary or local-only path"


def restricted_content(content):
    if content.startswith(b"version https://git-lfs.github.com/spec/v1"):
        return True
    if any(c < 32 and c not in (9, 10, 13) for c in content):
        return True
    try:
        content.decode("utf-8")
    except UnicodeDecodeError:
        return True
    return False


def approval(ref, before, tip, remote):
    # An administrator sets a repository Actions variable outside the source tree.
    token = hashlib.sha256(f"{PROJECT}\n{ref}\n{before}\n{tip}\n".encode()).hexdigest()
    if remote is None and os.environ.get("GITHUB_ACTIONS") == "true":
        allowed = os.environ.get("MONICA_APPROVED_PUSH", "").strip()
    else:
        try:
            result = subprocess.run(["gh", "api", f"repos/{PROJECT}/actions/variables/MONICA_APPROVED_PUSH",
                                     "--jq", ".value"], capture_output=True, text=True, timeout=10)
            allowed = result.stdout.strip() if result.returncode == 0 else ""
        except (OSError, subprocess.TimeoutExpired):
            allowed = ""
    return token, token == allowed


def check(updates, remote):
    entries = set()
    normalized = []
    metadata = set()
    for ref, base_spec, tip_spec in updates:
        base, tip = resolve(base_spec), resolve(tip_spec)
        if PROJECT == "Tairitsua/Monica":
            paths = git("ls-tree", "-r", "-z", "--name-only", tip).split(b"\0")
            if any(p.lower().endswith(PRIVATE_DOCUMENTS) for p in paths):
                raise Rejected("Office documents and PDFs belong in private storage.")
        added = introduced(base, tip)
        if PROJECT == "Tairitsua/Monica" and any(p.lower().endswith(PRIVATE_DOCUMENTS) for p, _, _ in added):
            raise Rejected("Office documents and PDFs belong in private storage.")
        metadata.update(git("rev-list", "--objects", "--no-object-names", tip_spec, "^" + base).splitlines())
        entries.update(added)
        normalized.append((ref, base, tip_spec))
    issues = set()
    blobs = set()
    for path, oid, mode in entries:
        issues.update(path_reasons(path))
        if mode == b"160000":
            issues.add("submodule update")
        else:
            blobs.add(oid)
    total = 0
    if metadata:
        meta = git("cat-file", "--batch-check=%(objecttype) %(objectsize)",
                   data=b"\n".join(sorted(metadata)) + b"\n")
        for row in meta.splitlines():
            kind, size = row.split()
            if kind != b"blob":
                total += int(size)
                if int(size) > FILE_LIMIT:
                    issues.add("individual Git metadata object exceeds 1 MiB")
    if blobs:
        ordered = sorted(blobs)
        sizes = git("cat-file", "--batch-check=%(objectsize)", data=b"\n".join(ordered) + b"\n").splitlines()
        small = []
        for oid, size in zip(ordered, map(int, sizes), strict=True):
            total += size
            if size > FILE_LIMIT:
                issues.add("individual file exceeds 1 MiB")
            else:
                small.append(oid)
        # Bound memory for oversized pushes. Size alone already requires approval.
        if total <= PUSH_LIMIT and small:
            data = git("cat-file", "--batch", data=b"\n".join(small) + b"\n")
            pos = 0
            for oid in small:
                end = data.index(b"\n", pos)
                actual, kind, length = data[pos:end].split()
                if actual != oid or kind != b"blob":
                    raise Rejected("Unexpected Git object.")
                pos = end + 1
                if restricted_content(data[pos:pos + int(length)]):
                    issues.add("binary content or Git LFS pointer")
                    break
                pos += int(length) + 1
    if total > PUSH_LIMIT:
        issues.add("combined Git payload exceeds 10 MiB")
    if issues:
        size_mb = total / 1_000_000
        size = f"{size_mb:.2f}" if size_mb >= 0.01 else "<0.01"
        why = ", ".join(sorted(issues)) + f". Checked {size} MB before compression"
        if len(normalized) != 1:
            raise Rejected(why + ". Submit restricted refs individually for human review.")
        ref, before, tip = normalized[0]
        token, granted = approval(ref, before, tip, remote)
        if not granted:
            raise Rejected(f"{why}. Human approval required for {ref}. Approval ID {token}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--pre-push", metavar="REMOTE")
    mode.add_argument("--base")
    parser.add_argument("--remote-url", help="Actual push destination supplied by Git.")
    parser.add_argument("--tip", default="HEAD")
    parser.add_argument("--ref", default="refs/heads/dev")
    args = parser.parse_args()
    try:
        if git("rev-parse", "--is-shallow-repository").strip() == b"true":
            raise Rejected("Publication requires a full Git clone.")
        if args.pre_push:
            updates = []
            for row in sys.stdin:
                _, tip, ref, before = row.split()
                if tip.strip("0"):
                    base = before if before.strip("0") else f"refs/remotes/{args.pre_push}/dev"
                    if not before.strip("0") and args.remote_url:
                        advertised = git("ls-remote", "--exit-code", "--refs", "--", args.remote_url, "refs/heads/dev")
                        base = advertised.split()[0].decode()
                    updates.append((ref, base, tip))
        else:
            base = args.base if args.base.strip("0") else "refs/remotes/origin/dev"
            tip = git("rev-parse", "--verify", "--end-of-options", args.tip).strip().decode()
            updates = [(args.ref, base, tip)]
        check(updates, args.pre_push)
        return 0
    except (Rejected, subprocess.CalledProcessError, ValueError) as error:
        print(f"Publication check failed. {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
