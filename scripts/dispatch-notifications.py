#!/usr/bin/env python3
"""One bounded API invocation. Never print credentials, response bodies or recipients."""
import json
import os
import sys
import urllib.error
import urllib.request

TARGETS = {
    "staging": "https://onlyipo-staging-api.onrender.com",
    "production": "https://youripo-production-api.onrender.com",
}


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
    return summary


def report(result):
    window = result["reminderWindow"]
    missed = window in ("too_early", "too_late", "unknown")
    # Planned counts include blocked candidates. A dry-run must never accept mail.
    blocked = result["mode"] == "dry-run" and any(
        result[category][counter] for category in ("reminder", "announcement")
        for counter in ("suppressed", "deferred", "accepted"))
    warning = "Preflight blocked. Review suppressed, deferred and accepted counts. No retry attempted."
    print(json.dumps(result))
    path = os.environ.get("GITHUB_STEP_SUMMARY")
    if path:
        with open(path, "a", encoding="utf-8") as output:
            print(f"### Reminder window: `{window}` (10:17 to before 12:00 IST)", file=output)
            for category in ("reminder", "announcement"):
                state = "enabled" if result[category + "Enabled"] else "disabled"
                counts = ", ".join(f"{key} {value}" for key, value in result[category].items())
                print(f"- {category} ({state}): {counts}", file=output)
            if missed:
                print("Review timing and both categories before taking action. No retry attempted.", file=output)
            if blocked:
                print(warning, file=output)
    if missed:
        print(f"::warning::Reminder window {window}. Review both categories. No retry attempted.")
    if blocked:
        print(f"::error::{warning}")
    return blocked or (missed and result["mode"] == "send")


def main():
    try:
        result = run(os.environ.get("DISPATCH_ENVIRONMENT", ""), os.environ.get("DISPATCH_MODE", "dry-run"),
            os.environ.get("NOTIFICATION_DISPATCH_KEY", ""))
        failed = report(result)
        # A normal send that safely suppressed a subscriber is not a retry signal.
        return 1 if failed or any(result[c]["deferred"] for c in ("reminder", "announcement")) else 0
    except Exception:
        print("Notification dispatch failed; no retry was attempted. Check the API and private configuration.", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
