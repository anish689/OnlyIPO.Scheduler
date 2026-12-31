#!/usr/bin/env python3
"""One bounded API invocation. Never print credentials, response bodies or recipients."""
import json
import os
import sys
import urllib.error
import urllib.request
from enum import Enum

TARGETS = {
    "staging": "https://onlyipo-staging-api.onrender.com",
    "production": "https://youripo-production-api.onrender.com",
}


class Disposition(str, Enum):
    UNAVAILABLE = "unavailable"
    DISABLED = "disabled"
    INCONSISTENT = "inconsistent"
    DIAGNOSTIC = "diagnostic"
    BLOCKED = "blocked"
    QUIET = "quiet"
    INCOMPLETE = "incomplete"
    ELIGIBLE_PREFLIGHT = "eligible_preflight"
    ELIGIBLE_COMPLETION = "eligible_completion"


def disposition(result) -> Disposition:
    """Classify one validated response. No scheduler outcome grants a release."""
    categories = ("reminder", "announcement")
    for name in categories:
        counts = result[name]
        if not result[name + "Enabled"] and any(counts.values()):
            return Disposition.INCONSISTENT
    dry = result["mode"] == "dry-run"
    if any(result[name]["deferred"] or (dry and (result[name]["accepted"] or result[name]["suppressed"]))
           for name in categories):
        return Disposition.BLOCKED
    if any(result[name]["accepted"] > result[name]["planned"] for name in categories):
        return Disposition.INCONSISTENT
    if not result["reminderEnabled"]:
        return Disposition.DISABLED
    if result["reminderWindow"] != "in_window":
        return Disposition.DIAGNOSTIC
    if not dry and any(result[name]["suppressed"] or result[name]["planned"] != result[name]["accepted"]
                       for name in categories):
        return Disposition.INCOMPLETE
    if not result["reminder"]["planned"]:
        return Disposition.QUIET
    return Disposition.ELIGIBLE_PREFLIGHT if dry else Disposition.ELIGIBLE_COMPLETION


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def run(environment, mode, key, opener=None):
    if environment not in TARGETS or mode not in ("dry-run", "send") or not 48 <= len(key) <= 128:
        raise ValueError("Invalid dispatch configuration")
    request = urllib.request.Request(TARGETS[environment] + "/api/internal/notification-dispatch/" + mode,
        data=b"", method="POST", headers={"Accept": "application/json", "X-Notification-Dispatch-Key": key})
    opener = opener or urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    with opener.open(request, timeout=330) as response:
        if response.status != 200:
            raise ValueError("Dispatch did not complete")
        body = response.read(16385)
        if len(body) > 16384:
            raise ValueError("Unexpected dispatch response")
        value = json.loads(body)
    if value.get("dryRun") is not (mode == "dry-run"):
        raise ValueError("Unexpected dispatch mode")
    summary = {"environment": environment, "mode": mode}
    for category in ("reminder", "announcement"):
        if not isinstance(value.get(category + "Enabled"), bool):
            raise ValueError("Unexpected category state")
        counts = value.get(category, {})
        if any(type(counts.get(k)) is not int or counts[k] < 0 for k in ("planned", "accepted", "deferred", "suppressed")):
            raise ValueError("Unexpected dispatch counts")
        summary[category] = {k: counts[k] for k in ("planned", "accepted", "deferred", "suppressed")}
        summary[category + "Enabled"] = value[category + "Enabled"]
    window = value.get("reminderWindow", "unknown" if summary["reminderEnabled"] else "disabled")
    allowed = ("too_early", "in_window", "too_late", "unknown") if summary["reminderEnabled"] else ("disabled",)
    if window not in allowed:
        raise ValueError("Unexpected reminder window")
    summary["reminderWindow"] = window
    summary["disposition"] = disposition(summary)
    summary["releaseApproved"] = False
    return summary


def report(result):
    window = result["reminderWindow"]
    missed = window in ("too_early", "too_late", "unknown")
    outcome = result["disposition"]
    warning = None
    if outcome == Disposition.INCONSISTENT:
        warning = "Inconsistent category state or dispatch counts. Check both categories. No retry attempted."
    elif outcome == Disposition.BLOCKED:
        warning = ("Preflight blocked. Review suppressed, deferred and accepted counts. No retry attempted."
                   if result["mode"] == "dry-run" else "Dispatch deferred work. No retry attempted.")
    path = os.environ.get("GITHUB_STEP_SUMMARY")
    if path:
        with open(path, "a", encoding="utf-8") as output:
            print(f"### Reminder disposition `{outcome.value}` · No release approval", file=output)
            print(f"### Reminder window: `{window}` (10:17 to before 12:00 IST)", file=output)
            for category in ("reminder", "announcement"):
                state = "enabled" if result[category + "Enabled"] else "disabled"
                counts = ", ".join(f"{key} {value}" for key, value in result[category].items())
                print(f"- {category} ({state}): {counts}", file=output)
            if missed:
                print("Review timing and both categories before taking action. No retry attempted.", file=output)
            if warning:
                print(warning, file=output)
    print(json.dumps(result))
    if missed:
        print(f"::warning::Reminder window {window}. Review both categories. No retry attempted.")
    if warning:
        print(f"::error::{warning}")
    return bool(warning) or (missed and result["mode"] == "send")


def main():
    try:
        result = run(os.environ.get("DISPATCH_ENVIRONMENT", ""), os.environ.get("DISPATCH_MODE", "dry-run"),
            os.environ.get("NOTIFICATION_DISPATCH_KEY", ""))
        failed = report(result)
        # A normal send that safely suppressed a subscriber is not a retry signal.
        return 1 if failed else 0
    except Exception:
        # HTTP 503 can mean no category is ready, an expired approval, or other
        # failures. Do not infer a disabled category from an unvalidated body.
        print(json.dumps({"disposition": Disposition.UNAVAILABLE, "releaseApproved": False}))
        print("Notification dispatch failed; no retry was attempted. Check the API and private configuration.", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
