"""Install and diagnose an AgentMemory profile in the service interpreter."""

import argparse
import asyncio
import json
import sys
import tempfile
from pathlib import Path

from speech_mds import cli as mds
from speech_mds.api import resolved_settings
from speech_mds.profiles import binding_path, deploy, location, read, selected_profile, write
from speech_mds.registry import normalized

from . import configuration, describe
from .health import install_model, live_checks


def mds_command(argv):
    args, unknown = mds.parser().parse_known_args(argv)
    if unknown:
        raise ValueError("The installed MDS CLI lacks the private setup option")
    return mds.run(args, argv)


def report(checks, **values):
    ok = all(c["status"] != "fail" for c in checks)
    return {
        "schema_version": 1,
        "status": "pass" if ok else "fail",
        "python": sys.executable,
        **values,
        "checks": checks,
    }


def setup(args, prefix):
    settings = read(args.owners)
    settings["config_env"] = args.config_env
    if args.canary:
        settings["canary"] = read(args.canary)
    if args.warmup is not None:
        settings["warmup"] = args.warmup
    if args.keep_warm is not None:
        settings["keep_warm"] = args.keep_warm
    # MDS merges settings when updating an existing profile. Clear omitted
    # optional fields so the exact configuration verified below is activated.
    settings.setdefault("canary", None)
    settings.setdefault("warmup", False)
    settings.setdefault("keep_warm", False)
    resolved_settings(describe(), settings, args.owners.parent)
    config, owners = configuration(settings)
    if not owners or any(tenant != args.tenant for tenant, _, _ in owners):
        raise ValueError("Owner mappings must belong to the selected tenant")
    if not mds.validate_host():
        raise ValueError("Missing speech host hook")
    model = install_model(config["embedding"]) if args.install_models else "not_requested"
    # Setup verifies connectivity before selecting anything. The live doctor separately
    # measures recall within the actual operator-selected serving deadline.
    checks = asyncio.run(live_checks(settings, 5000))
    if any(c["status"] == "fail" for c in checks):
        return report(checks, activated=False, model_provisioning=model)
    policy = {
        "scope": {"mode": "private", "tenant": args.tenant},
        "authentication": {"distribution": args.auth_distribution, "entry": args.auth_entry},
    }
    with tempfile.TemporaryDirectory() as tmp:
        s, p = Path(tmp) / "settings.json", Path(tmp) / "policy.json"
        write(s, settings)
        write(p, policy)
        activation = [
            *prefix,
            "providers",
            "add",
            "--installed",
            "agentmemory-mds",
            "--non-interactive",
            "--profile",
            args.profile,
            "--provider",
            "agentmemory",
            "--settings",
            str(s),
            "--deployment-policy",
            str(p),
        ]
        try:
            receipt = mds_command(activation)
        except (ValueError, KeyError, OSError, ImportError) as error:
            return report(
                [
                    *checks,
                    {
                        "name": "activation",
                        "status": "fail",
                        "code": type(error).__name__,
                        "hint": "Check the installed MDS version and authentication entry. Use a separate binding for a different tenant or a shared deployment.",
                    },
                ],
                activated=False,
                model_provisioning=model,
            )
    static = mds_command([*prefix, "doctor", "--json"])
    return report(
        checks, activated=True, model_provisioning=model, **receipt, prepare_timeout_ms=static["prepare_timeout_ms"]
    )


def doctor(args, prefix):
    static = mds_command([*prefix, "doctor", "--json"])
    active = (
        normalized(static["distribution"]) == "agentmemory-mds"
        and static["binding_enabled"]
        and static["host_hook_installed"]
    )
    private = static["scope_mode"] == "private" and static["authentication_configured"]
    checks = [
        {
            "name": "binding",
            "status": "pass" if active and private else "fail",
            "code": "private_agentmemory_active" if active and private else "private_agentmemory_required",
        }
    ]
    if args.live and active and private:
        data = deploy(location(binding_path(), args.config))
        profile = selected_profile(data)
        if (
            data["active"] != static["active"]
            or data["scope"]["mode"] != "private"
            or normalized(profile["distribution"]) != "agentmemory-mds"
            or profile["provider"] != "agentmemory"
        ):
            raise ValueError("Active profile changed during diagnostics")
        checks.extend(asyncio.run(live_checks(profile["settings"], static["prepare_timeout_ms"], args.require_canary)))
    return report(checks, **static)


def main(argv=None):
    parser = argparse.ArgumentParser(prog="agentmemory-mds")
    parser.add_argument("--config", help="MDS deployment file")
    subs = parser.add_subparsers(dest="action", required=True)
    add = subs.add_parser("setup")
    add.add_argument("--owners", required=True, type=Path)
    add.add_argument("--tenant", required=True)
    add.add_argument("--auth-distribution", required=True)
    add.add_argument("--auth-entry", required=True)
    add.add_argument("--config-env", default="AGENTMEMORY_CONFIG_JSON")
    add.add_argument("--profile", default="agentmemory")
    add.add_argument("--canary", type=Path)
    add.add_argument("--warmup", action=argparse.BooleanOptionalAction, default=None)
    add.add_argument(
        "--keep-warm", action=argparse.BooleanOptionalAction, default=None,
        help="Send a small synthetic embedding request at startup and every 90 seconds while serving",
    )
    add.add_argument("--install-models", action="store_true")
    diag = subs.add_parser("doctor")
    diag.add_argument("--live", action="store_true")
    diag.add_argument("--require-canary", action="store_true")
    for command in (add, diag):
        command.add_argument("--json", action="store_true")
    args = parser.parse_args(argv)
    if args.action == "doctor" and args.require_canary and not args.live:
        parser.error("--require-canary requires --live")
    prefix = ["--config", args.config] if args.config else []
    try:
        data = setup(args, prefix) if args.action == "setup" else doctor(args, prefix)
        code = 0 if data["status"] == "pass" else 1
    except Exception as error:
        # Native errors and validation failures can include connection details or input values.
        data = report(
            [
                {
                    "name": args.action,
                    "status": "fail",
                    "code": type(error).__name__,
                    "hint": "Check the service binding, private authentication entry, native config and owner/canary settings.",
                }
            ]
        )
        code = 2
    if args.json:
        print(json.dumps(data, indent=2))
    else:
        print(f"AgentMemory {args.action}: {data['status']}")
        for c in data["checks"]:
            print(
                f"  {c['name']}: {c['status']} ({c['code']})"
                + (f" {c['elapsed_ms']:.1f} ms" if "elapsed_ms" in c else "")
            )
            if "hint" in c:
                print("   ", c["hint"])
        for key in ("active", "config", "prepare_timeout_ms", "restart_required"):
            if key in data:
                print(f"  {key}: {data[key]}")
    return code


if __name__ == "__main__":
    raise SystemExit(main())
