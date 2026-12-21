"""Compare two schema v3 operation manifests from the same host configuration.

Review changes to operation IDs, signatures, placement, both transport bindings,
transactions and authorization before updating the checked contract projection.
Exit 0 for a match, 1 for contract drift and 2 for invalid input.
"""

import argparse
import json
from pathlib import Path
import re
import sys


# Implementation symbols, requirements and static callers are outside this contract projection.
FIELDS = (
    "domainId", "roleId", "contract", "parameters", "result", "intent", "placement",
    "exposure", "publicHttpBinding", "internalRpcBinding", "transaction", "authorization",
)
POLICY_FIELDS = ("permission", "policy", "roles", "authenticationSchemes")
CANCELLATION = "System.Threading.CancellationToken"


def text(value) -> bool:
    return isinstance(value, str) and bool(value.strip())


def argument_count(parameters, location: str) -> int:
    if not isinstance(parameters, list):
        raise ValueError(f"{location} must declare a parameter list")
    names = set()
    for index, parameter in enumerate(parameters):
        if (not isinstance(parameter, dict) or not text(parameter.get("name")) or
                not text(parameter.get("type")) or "source" in parameter or parameter["name"] in names):
            raise ValueError(f"{location} has an invalid parameter at index {index}")
        names.add(parameter["name"])
        if parameter["type"] == CANCELLATION:
            if index != len(parameters) - 1:
                raise ValueError(f"{location} must declare cancellation last")
            return index
    return len(parameters)


def validate_bindings(entry: dict, location: str, transport_ids: set[str]) -> None:
    count = argument_count(entry["parameters"], location)
    public = entry["publicHttpBinding"]
    rpc = entry["internalRpcBinding"]
    if rpc is not None:
        exposure = "Internal, PublicHttp" if public is not None else "Internal"
    else:
        exposure = "PublicHttp" if public is not None else "LocalOnly"
    if (entry["exposure"] != exposure or "httpBinding" in entry or
            (entry["contract"] is None) != (exposure == "PublicHttp")):
        raise ValueError(f"{location} has inconsistent contract, exposure or bindings")

    for field in ("publicHttpBinding", "internalRpcBinding"):
        binding = entry[field]
        if binding is None:
            continue
        if not isinstance(binding, dict) or not all(text(binding.get(k)) for k in (
                "method", "route", "transportBindingId", "binding")):
            raise ValueError(f"{location} has an invalid {field}")
        identity = binding["transportBindingId"].casefold()
        if identity in transport_ids:
            raise ValueError(f"{location} has a duplicate transportBindingId")
        transport_ids.add(identity)
        sources = binding.get("parameterSources")
        if not isinstance(sources, list) or len(sources) != count:
            raise ValueError(f"{location} must have one {field} parameter source per argument excluding cancellation")
        method, route, mode = binding["method"], binding["route"], binding["binding"]
        if field == "internalRpcBinding":
            if (method != "POST" or route != f"_monica/internal/v1/{entry['operationId']}" or
                    mode != "Body" or sources != ["RpcArgument"] * count):
                raise ValueError(f"{location} has an invalid internalRpcBinding")
            continue
        if (method not in ("GET", "POST", "PUT", "PATCH", "DELETE") or
                route.casefold().startswith(("/", "_monica/")) or ".." in route or "//" in route or "\\" in route):
            raise ValueError(f"{location} has an invalid public HTTP method or route")
        remaining = [source for source in sources if source != "Route"]
        if not (
            mode == "Query" and (remaining == ["QueryObject"] or all(s == "Query" for s in remaining)) or
            mode == "Body" and remaining in ([], ["Body"]) or
            mode == "Form" and remaining == ["Form"] and entry["contract"] is None
        ):
            raise ValueError(f"{location} has invalid publicHttpBinding parameter sources for {mode}")


def validate_policy(entry: dict, location: str) -> None:
    transaction = entry["transaction"]
    if (not isinstance(transaction, dict) or transaction.get("mode") not in ("Inherit", "Automatic") or
            not text(transaction.get("isolation")) or not isinstance(transaction.get("contexts"), list) or
            not all(text(context) for context in transaction["contexts"])):
        raise ValueError(f"{location} has an invalid transaction")
    authorization = entry["authorization"]
    if (not isinstance(authorization, dict) or not isinstance(authorization.get("allowAnonymous"), bool) or
            not isinstance(authorization.get("policies"), list)):
        raise ValueError(f"{location} has invalid authorization")
    for policy in authorization["policies"]:
        if not isinstance(policy, dict) or not all(
            k in policy and (policy[k] is None or isinstance(policy[k], str)) for k in POLICY_FIELDS
        ):
            raise ValueError(f"{location} has an invalid authorization policy")


def contracts(path: Path) -> dict[str, dict]:
    """Validate an exported manifest or its reviewed projection and index the contracts by stable ID."""
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(data, dict) or data.get("schemaVersion") != 3 or not isinstance(data.get("operations"), list):
        raise ValueError(f"{path}: expected an operation manifest with schemaVersion 3")
    catalog = {}
    operation_ids = set()
    transport_ids = set()
    for entry in data["operations"]:
        key = entry.get("operationId") if isinstance(entry, dict) else None
        if not text(key) or not re.fullmatch(r"[\w-]+(?:\.[\w-]+)*", key) or key.casefold() in operation_ids:
            raise ValueError(f"{path}: invalid or duplicate operation ID {key!r}")
        operation_ids.add(key.casefold())
        location = f"{path}: {key}"
        missing = set(FIELDS).difference(entry)
        if missing:
            raise ValueError(f"{location} is missing {', '.join(sorted(missing))}")
        if (not all(text(entry[k]) for k in ("domainId", "roleId", "result")) or
                entry["contract"] is not None and not text(entry["contract"]) or
                entry["intent"] not in ("Command", "Query") or
                entry["placement"] not in ("LocalWhenAvailable", "ActiveOwner")):
            raise ValueError(f"{location} has invalid operation metadata")
        validate_bindings(entry, location, transport_ids)
        validate_policy(entry, location)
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
