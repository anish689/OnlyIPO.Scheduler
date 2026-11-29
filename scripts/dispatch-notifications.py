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
    return summary


def main():
    try:
        result = run(os.environ.get("DISPATCH_ENVIRONMENT", ""), os.environ.get("DISPATCH_MODE", "dry-run"),
            os.environ.get("NOTIFICATION_DISPATCH_KEY", ""))
        print(json.dumps(result))
        # Deferrals need operator review. Suppressed subscribers correctly receive no mail.
        return 1 if any(result[c]["deferred"] for c in ("reminder", "announcement")) else 0
    except Exception:
        print("Notification dispatch failed; no retry was attempted. Check the API and private configuration.", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
