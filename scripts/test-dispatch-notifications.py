"""Network-free regression tests for the daily notification caller."""
import importlib.util
import io
import json
import unittest
import re
import tempfile
import urllib.error
from pathlib import Path
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("dispatch", Path(__file__).with_name("dispatch-notifications.py"))
dispatch = importlib.util.module_from_spec(spec)
spec.loader.exec_module(dispatch)


class Response(io.BytesIO):
    status = 200


class Opener:
    def __init__(self, value=None, fail=None):
        self.value, self.fail, self.calls = value, fail, []

    def open(self, request, timeout):
        self.calls.append((request, timeout))
        if self.fail:
            raise self.fail
        return Response(json.dumps(self.value).encode())


def valid():
    return {"dryRun": True, "reminderEnabled": True, "announcementEnabled": False,
            "reminder": {"planned": 0, "accepted": 0, "deferred": 0, "suppressed": 0},
            "announcement": {"planned": 0, "accepted": 0, "deferred": 0, "suppressed": 0}}


class DispatchTests(unittest.TestCase):
    key = "fictional-key-for-offline-tests-" + "x" * 32

    def test_fixed_target_single_post_and_counts_only(self):
        opener = Opener(valid())
        summary = dispatch.run("staging", "dry-run", self.key, opener)
        self.assertEqual(len(opener.calls), 1)
        request, timeout = opener.calls[0]
        self.assertEqual(request.full_url, "https://onlyipo-staging-api.onrender.com/api/internal/notification-dispatch/dry-run")
        self.assertEqual((request.method, request.data, timeout), ("POST", b"", 330))
        self.assertNotIn(self.key, json.dumps(summary))
        self.assertEqual(summary["reminder"]["accepted"], 0)
        self.assertIs(summary["disposition"], dispatch.Disposition.DIAGNOSTIC)
        self.assertIs(summary["releaseApproved"], False)

    def test_daily_cron_targets_planner_opening_minute_utc(self):
        workflow = (Path(__file__).resolve().parents[1] / ".github/workflows/notifications.yml").read_text()
        self.assertEqual(re.findall(r"^\s*- cron: '([^']+)'", workflow, re.M), ["47 4 * * *"])
        self.assertNotIn("timezone:", workflow)

    def test_window_report_and_independent_announcements_without_replay(self):
        for window, mode, failure in [("too_early", "send", True), ("too_late", "send", True),
                ("in_window", "send", False), ("disabled", "send", False), ("too_late", "dry-run", False),
                (None, "send", True)]:
            body = dict(valid(), dryRun=mode == "dry-run", reminderEnabled=window != "disabled", announcementEnabled=True)
            if window:
                body["reminderWindow"] = window
            body["announcement"].update(planned=1, accepted=int(mode == "send"))
            opener = Opener(body)
            with self.subTest(window=window, mode=mode), tempfile.TemporaryDirectory() as folder:
                path = Path(folder) / "summary"
                result = dispatch.run("staging", mode, self.key, opener)
                with patch.dict(dispatch.os.environ, GITHUB_STEP_SUMMARY=str(path)), patch("sys.stdout", new_callable=io.StringIO):
                    self.assertEqual(dispatch.report(result), failure)
                self.assertIn(window or "unknown", path.read_text())
                self.assertIn("announcement (enabled): planned 1", path.read_text())
                self.assertNotIn(self.key, path.read_text())
                self.assertEqual(len(opener.calls), 1)

    def test_invalid_or_inconsistent_window_is_rejected(self):
        for window in (self.key, None, "disabled"):
            with self.assertRaises(ValueError):
                dispatch.run("staging", "dry-run", self.key, Opener(dict(valid(), reminderWindow=window)))

    def test_invalid_inputs_never_contact_service(self):
        for env, mode, key in [("https://example.com", "send", self.key), ("production", "all", self.key), ("production", "send", "short")]:
            opener = Opener(valid())
            with self.assertRaises(ValueError):
                dispatch.run(env, mode, key, opener)
            self.assertEqual(opener.calls, [])

    def test_error_is_not_retried(self):
        for code in [301, 302, 307, 308, 429, 503]:
            opener = Opener(fail=urllib.error.HTTPError("https://example.test", code, "fixture", {}, None))
            with self.assertRaises(urllib.error.HTTPError):
                dispatch.run("production", "send", self.key, opener)
            self.assertEqual(len(opener.calls), 1)

    def test_redirect_cannot_forward_capability(self):
        self.assertIsNone(dispatch.NoRedirect().redirect_request(None, None, 307, "redirect", {}, "https://outside.example"))

    def test_unavailable_is_distinct_from_disabled_without_exposing_an_error_body(self):
        for opener in (Opener(fail=urllib.error.HTTPError("https://example.test", 503, self.key, {}, None)),
                       Opener(dict(valid(), reminderWindow=self.key))):
            with patch.dict(dispatch.os.environ, DISPATCH_MODE="dry-run", DISPATCH_ENVIRONMENT="production",
                            NOTIFICATION_DISPATCH_KEY=self.key, GITHUB_STEP_SUMMARY=""), \
                    patch.object(dispatch.urllib.request, "build_opener", return_value=opener), \
                    patch("sys.stdout", new_callable=io.StringIO) as out, patch("sys.stderr", new_callable=io.StringIO) as err:
                self.assertEqual(dispatch.main(), 1)
            self.assertEqual(len(opener.calls), 1)
            self.assertNotIn(self.key, out.getvalue() + err.getvalue())
            self.assertEqual(json.loads(out.getvalue()), {"disposition": "unavailable", "releaseApproved": False})

    def test_unexpected_or_secret_response_is_not_reported_as_success(self):
        for field, value in [("accepted", True), ("accepted", -1), ("accepted", "1")]:
            response = valid(); response["reminder"][field] = value
            with self.assertRaises(ValueError):
                dispatch.run("staging", "dry-run", self.key, Opener(response))
        response = valid(); response["dryRun"] = False
        with self.assertRaises(ValueError):
            dispatch.run("staging", "dry-run", self.key, Opener(response))
        response = valid(); response["secret"] = self.key
        self.assertNotIn(self.key, json.dumps(dispatch.run("staging", "dry-run", self.key, Opener(response))))

    def test_deferred_work_causes_visible_failure(self):
        body = dict(valid(), dryRun=False, reminderWindow="in_window")
        body["reminder"].update(planned=1, deferred=1)
        self.assert_outcome(body, "blocked", 1)

    def test_preflight_exit_status_and_summary_for_populated_counts(self):
        # Call the full entry point with a fake opener. No workflow or network.
        for mode, planned, accepted, deferred, suppressed, expected in [
            ("dry-run", 1, 0, 0, 1, 1),
            ("dry-run", 2, 0, 0, 1, 1),
            ("dry-run", 1, 0, 1, 0, 1),
            ("dry-run", 1, 1, 0, 0, 1),
            ("dry-run", 1, 0, 0, 0, 0),
            ("dry-run", 0, 0, 0, 0, 0),
            ("send", 1, 0, 0, 1, 0),
            ("send", 1, 1, 0, 0, 0),
        ]:
            with self.subTest(mode=mode, counts=(planned, accepted, deferred, suppressed)), tempfile.TemporaryDirectory() as folder:
                path = Path(folder) / "summary"
                body = dict(valid(), dryRun=mode == "dry-run", reminderWindow="in_window")
                body["reminder"].update(planned=planned, accepted=accepted, deferred=deferred, suppressed=suppressed)
                opener = Opener(body)
                with patch.dict(dispatch.os.environ, DISPATCH_MODE=mode, DISPATCH_ENVIRONMENT="production",
                                NOTIFICATION_DISPATCH_KEY=self.key, GITHUB_STEP_SUMMARY=str(path)), \
                        patch.object(dispatch.urllib.request, "build_opener", return_value=opener), \
                        patch("sys.stdout", new_callable=io.StringIO) as stdout:
                    self.assertEqual(dispatch.main(), expected)
                self.assertEqual(len(opener.calls), 1)
                self.assertIn(f"planned {planned}", path.read_text())
                self.assertIn(f"suppressed {suppressed}", path.read_text())
                self.assertNotIn(self.key, path.read_text() + stdout.getvalue())
                if expected and mode == "dry-run":
                    self.assertIn("Preflight blocked", path.read_text())
                    self.assertIn("Preflight blocked", stdout.getvalue())

    def test_ready_reminder_does_not_hide_blocked_second_category(self):
        body = dict(valid(), reminderWindow="in_window", announcementEnabled=True)
        body["reminder"]["planned"] = 1
        body["announcement"].update(planned=1, suppressed=1)
        opener = Opener(body)
        summary = dispatch.run("staging", "dry-run", self.key, opener)
        with patch.dict(dispatch.os.environ, GITHUB_STEP_SUMMARY=""), patch("sys.stdout", new_callable=io.StringIO) as out:
            self.assertTrue(dispatch.report(summary))
        self.assertIn("Preflight blocked", out.getvalue())
        self.assertEqual(len(opener.calls), 1)

    def assert_outcome(self, body, expected, code):
        mode = "dry-run" if body["dryRun"] else "send"
        # A provider-supplied decision must never become a release signal.
        opener = Opener(dict(body, disposition="approved", releaseApproved=True))
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "summary"
            with patch.dict(dispatch.os.environ, DISPATCH_MODE=mode, DISPATCH_ENVIRONMENT="production",
                            NOTIFICATION_DISPATCH_KEY=self.key, GITHUB_STEP_SUMMARY=str(path)), \
                    patch.object(dispatch.urllib.request, "build_opener", return_value=opener), \
                    patch("sys.stdout", new_callable=io.StringIO) as stdout:
                actual = dispatch.main()
            self.assertEqual(len(opener.calls), 1)
            self.assertEqual(actual, code)
            summary = json.loads(stdout.getvalue().splitlines()[0])
            self.assertEqual(summary["disposition"], expected)
            self.assertIs(summary["releaseApproved"], False)
            self.assertIn(f"`{expected}`", path.read_text())
            self.assertIn("No release approval", path.read_text())
            self.assertNotIn(self.key, stdout.getvalue() + path.read_text())

    def test_disabled_is_never_an_eligible_run_even_if_announcements_complete(self):
        for dry in (True, False):
            for announcements in (False, True):
                with self.subTest(dry=dry, announcements=announcements):
                    body = dict(valid(), dryRun=dry, reminderEnabled=False, announcementEnabled=announcements)
                    if announcements:
                        body["announcement"].update(planned=1, accepted=int(not dry))
                    self.assert_outcome(body, "disabled", 0)

    def test_any_work_in_a_disabled_category_fails_closed(self):
        for category in ("reminder", "announcement"):
            for counter in valid()[category]:
                for dry in (True, False):
                    with self.subTest(category=category, counter=counter, dry=dry):
                        body = dict(valid(), dryRun=dry, reminderEnabled=category != "reminder",
                                    announcementEnabled=category != "announcement")
                        body[category][counter] = 1
                        self.assert_outcome(body, "inconsistent", 1)

    def test_distinguishes_diagnostics_quiet_preflight_and_completed_send(self):
        for dry, window, planned, accepted, suppressed, expected, code in [
            (True, "too_early", 0, 0, 0, "diagnostic", 0),
            (True, "too_late", 1, 0, 0, "diagnostic", 0),
            (False, "too_late", 1, 1, 0, "diagnostic", 1),
            (True, "unknown", 1, 0, 0, "diagnostic", 0),
            (True, "in_window", 0, 0, 0, "quiet", 0),
            (False, "in_window", 0, 0, 0, "quiet", 0),
            (True, "in_window", 1, 0, 0, "eligible_preflight", 0),
            (True, "in_window", 2, 0, 1, "blocked", 1),
            (False, "in_window", 2, 1, 1, "incomplete", 0),
            (False, "in_window", 2, 1, 0, "incomplete", 0),
            (False, "in_window", 1, 2, 0, "inconsistent", 1),
            (False, "in_window", 1, 1, 0, "eligible_completion", 0),
        ]:
            with self.subTest(expected=expected, window=window, dry=dry):
                body = dict(valid(), dryRun=dry, reminderWindow=window)
                body["reminder"].update(planned=planned, accepted=accepted, suppressed=suppressed)
                self.assert_outcome(body, expected, code)

    def test_mixed_completed_announcements_cannot_mask_missed_or_quiet_reminders(self):
        body = dict(valid(), dryRun=False, reminderWindow="too_late", announcementEnabled=True)
        body["announcement"].update(planned=1, accepted=1)
        body["reminder"].update(planned=1, accepted=1)
        self.assert_outcome(body, "diagnostic", 1)
        body.update(reminderWindow="in_window", reminder=valid()["reminder"])
        self.assert_outcome(body, "quiet", 0)


if __name__ == "__main__":
    unittest.main()
