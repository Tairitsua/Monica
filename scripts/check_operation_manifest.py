"""Compare the operation contracts of two builds. Exit 1 on contract drift, 2 on invalid input."""

import argparse
import json
from pathlib import Path
import sys


# Implementations and callers can differ between hosts with the same public contract.
FIELDS = (
    "domainId", "roleId", "contract", "parameters", "result", "intent", "placement",
    "exposure", "httpBinding", "transaction", "authorization",
)


def contracts(path: Path) -> dict[str, dict]:
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(data, dict) or data.get("schemaVersion") != 2 or not isinstance(data.get("operations"), list):
        raise ValueError(f"{path}: expected an operation manifest with schemaVersion 2")
    catalog = {}
    for entry in data["operations"]:
        key = entry.get("operationId") if isinstance(entry, dict) else None
        if not isinstance(key, str) or not key.strip() or key in catalog:
            raise ValueError(f"{path}: missing or duplicate operation ID {key!r}")
        missing = set(FIELDS).difference(entry)
        if missing:
            raise ValueError(f"{path}: {key} is missing {', '.join(sorted(missing))}")
        binding = entry["httpBinding"]
        if entry["exposure"] == "LocalOnly":
            if binding is not None:
                raise ValueError(f"{path}: {key} must have a null httpBinding")
        elif not isinstance(binding, dict) or not {"method", "route", "transportBindingId", "binding"} <= binding.keys():
            raise ValueError(f"{path}: {key} must have a single httpBinding")
        if not isinstance(entry["parameters"], list) or any(
            not isinstance(p, dict) or p.get("source") not in
            ("Route", "Query", "QueryObject", "Body", "Form", "Local", "CancellationToken")
            for p in entry["parameters"]
        ):
            raise ValueError(f"{path}: {key} has an invalid parameter source")
        catalog[key] = {field: entry[field] for field in FIELDS}
    return catalog


def differences(before: dict, after: dict):
    for key in sorted(before.keys() | after.keys()):
        if key not in after:
            yield f"- {key}"
        elif key not in before:
            yield f"+ {key}"
        else:
            changed = [name for name in FIELDS if before[key][name] != after[key][name]]
            if changed:
                yield f"~ {key} ({', '.join(changed)})"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    parser.add_argument("candidate", type=Path)
    args = parser.parse_args()
    try:
        baseline, candidate = contracts(args.baseline), contracts(args.candidate)
    except (OSError, ValueError) as error:
        print(error, file=sys.stderr)
        return 2
    changes = list(differences(baseline, candidate))
    if changes:
        print(*changes, sep="\n")
        return 1
    print(f"Verified {len(candidate)} operation contracts.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
