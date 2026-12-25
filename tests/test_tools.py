import datetime as dt
import json
import os
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "tools"))

import journal
import reconcile

START = dt.datetime(2026, 1, 31, 12, 0, 0, tzinfo=journal.LOCAL)


def at(seconds):
    return START + dt.timedelta(seconds=seconds)


def entry(seconds, cause, state=None, change=None, event=None, thread="aaaa1111"):
    line = {"at": at(seconds).isoformat(), "when": at(seconds), "cause": cause}
    if cause.startswith("claude"):
        line.update(source="claude", thread=thread, state=state, event=event or {"session_id": thread})
    if change:
        line["changes"] = [{"thread": thread, "from": change[0], "to": change[1], "held": change[2]}]
    return line


def kinds(*lines):
    return [found[1] for found in journal.find_suspicious(list(lines))]


class SummaryTest(unittest.TestCase):
    def test_usual_turn_is_not_suspicious(self):
        self.assertEqual([], kinds(
            entry(0, "claude UserPromptSubmit ", "work=Working", ("none", "Working", 0)),
            entry(5, "claude PostToolUse mcp__ccd_turn__wrap_up", "work=Working reply question", ("Working", "Question", 5)),
            entry(6, "claude Stop bg=0", "work=Done reply question"),
            entry(50, "claude UserPromptSubmit wake", "work=Working reply", ("Question", "Working", 45)),
            entry(60, "claude Stop bg=0", "work=Done reply question", ("Working", "Question", 10)),
            entry(900, "claude UserPromptSubmit ", "work=Working", ("Question", "Working", 840)),
            entry(5000, "claude Stop bg=0", "work=Done", ("Working", "Done", 4100))))

    def test_question_removed_by_other_event(self):
        self.assertEqual(["wrong"], kinds(
            entry(0, "claude Stop bg=0", "work=Done reply question"),
            entry(9, "claude UserPromptSubmit wake", "work=Working")))

    def test_question_removed_at_once(self):
        self.assertEqual(["quick"], kinds(
            entry(0, "claude PostToolUse mcp__ccd_turn__wrap_up", "work=Working reply question"),
            entry(1, "claude UserPromptSubmit ", "work=Working")))

    def test_long_statuses(self):
        self.assertEqual(["long"], kinds(entry(0, "claude PostToolUse Bash", "", ("Permission", "Working", 601))))
        self.assertEqual([], kinds(entry(0, "claude PostToolUse Bash", "", ("Permission", "Working", 599))))
        self.assertEqual(["timeout"], kinds(entry(0, "housekeeping", None, ("Working", "Idle", 1800))))
        self.assertEqual([], kinds(entry(0, "claude UserPromptSubmit ", "", ("Question", "Working", 9000))))
        self.assertEqual([], kinds(entry(0, "reset", None, ("Permission", "gone", 9000)))[1:])

    def test_permission_closed_by_turn_end(self):
        self.assertEqual(["wrong"], kinds(entry(0, "claude Stop bg=0", "", ("Permission", "Done", 30))))

    def test_blink(self):
        self.assertEqual(["blink"], kinds(entry(0, "opencode busy", None, ("Done", "Working", 0.2))))
        self.assertEqual([], kinds(entry(0, "claude Stop bg=0", "", ("Working", "Done", 0.2))))

    def test_lost_shell_is_reported_once(self):
        state = "work=Working permission=1 shell=unmarked+3s"
        self.assertEqual(["shell"], kinds(entry(0, "claude PostToolUse Read", state), entry(1, "claude PostToolUse Read", state)))

    def test_marks_tags_and_unparsed(self):
        self.assertEqual(["marked"], kinds(entry(0, "wrong status: status-1.json")))
        self.assertEqual(["reset"], kinds(entry(0, "reset")))
        self.assertEqual(["unparsed"], kinds({**entry(0, "claude unparsed"), "thread": ""}))
        self.assertEqual(["tag"], kinds(entry(0, "claude UserPromptSubmit ", "", None, {"prompt": "<new-wake "})))
        self.assertEqual(["tag"], kinds(entry(0, "claude UserPromptSubmit ", "", None, {"prompt": journal.REMINDER + "<new-wake>"})))
        self.assertEqual([], kinds(entry(0, "claude UserPromptSubmit ", "", None, {"prompt": "text"})))
        self.assertEqual([], kinds(entry(0, "claude UserPromptSubmit ", "", None, {"prompt": journal.REMINDER + "text"})))

    def test_question_ended_by_timeout_is_forgotten(self):
        self.assertEqual([], kinds(
            entry(0, "claude Stop bg=0", "work=Done reply question"),
            entry(7200, "housekeeping", None, ("Question", "Idle", 7200)),
            entry(7300, "claude UserPromptSubmit wake", "work=Working")))

    def test_files_are_read_in_order_and_broken_lines_skipped(self):
        with tempfile.TemporaryDirectory() as directory:
            for name, seconds in (("events.old.jsonl", 0), ("events.jsonl", 5)):
                with open(os.path.join(directory, name), "w", encoding="utf-8") as handle:
                    handle.write(json.dumps({"at": at(seconds).isoformat(), "cause": "reset"}) + "\n{broken\n")
            self.assertEqual([at(0), at(5)], [line["when"] for line in journal.load(directory)])
            self.assertEqual(1, len(journal.load(directory, at(1))))
            self.assertIn("Статусы сброшены вручную | 2", journal.render_summary(journal.load(directory), 7))
        self.assertIn("записей нет", journal.render_summary([], 7))


class ExtractTest(unittest.TestCase):
    def test_record_is_anonymous_and_ordered(self):
        call = {"session_id": "aaaa1111", "agent_id": "bbbb2222", "tool_name": "mcp__private__tool", "tool_input": {"call": "deadbeef"}}
        lines = [
            entry(0, "claude UserPromptSubmit ", "", ("none", "Working", 0), {"session_id": "aaaa1111", "prompt": "text"}),
            entry(3, "claude PostToolUse mcp__private__tool", "", None, call),
            entry(4, "claude Stop bg=0", "", ("Working", "Done", 4), thread="cccc3333"),
            entry(64, "housekeeping", None, ("Working", "DoneIdle", 60)),
            entry(70, "start", None, ("DoneIdle", "gone", 6)),
            entry(900, "claude Stop bg=0", "")]
        text = journal.extract(lines, "aaaa1111", at(0), at(100), "ход")
        steps = [json.loads(line) for line in text.splitlines()]
        self.assertEqual({"about": "ход"}, steps[0])
        self.assertEqual([0, 3, 61, 6], [step["after"] for step in steps[1:]])
        self.assertEqual(["Working", "Working", "DoneIdle", "none"], [step["expect"] for step in steps[1:]])
        self.assertTrue(steps[4]["restart"])
        self.assertEqual("mcp__tool", steps[2]["event"]["tool_name"])
        for secret in ("aaaa1111", "bbbb2222", "cccc3333", "deadbeef", "private"):
            self.assertNotIn(secret, text)

    def test_permission_ended_by_the_process_can_be_replayed(self):
        request = {"session_id": "aaaa1111", "hook_event_name": "PermissionRequest", "tool_input": {"command": "deadbeef"}}
        lines = [
            entry(0, "claude PermissionRequest Bash", "", None, request),
            entry(6, "claude Notification ", "", ("Working", "Permission", 6)),
            entry(20, "liveness", None, ("Permission", "Working", 14)),
            entry(90, "liveness", None, ("Working", "gone", 70))]
        steps = [json.loads(line) for line in journal.extract(lines, "aaaa1111", at(0), at(100), "x").splitlines()][1:]
        self.assertEqual(steps[0]["event"]["tool_input"]["command"], "c1")
        self.assertIn("eval 'c1'", steps[2]["shell"])
        self.assertTrue(steps[3]["processGone"])

    def test_record_of_other_sources_stops_before_the_process_ends(self):
        busy = {**entry(0, "opencode busy", None, ("none", "Working", 0)), "source": "opencode", "thread": "aaaa1111", "event": {"kind": "busy"}}
        text = journal.extract([busy, entry(9, "liveness", None, ("Working", "gone", 9))], "aaaa1111", at(0), at(100), "x")
        self.assertEqual(["x", "Working"], [step.get("about", step.get("expect")) for step in map(json.loads, text.splitlines())])

    def test_pasted_tag_does_not_leak(self):
        self.assertEqual("<unknown-tag ", journal.anonymous_prompt("<acme-card "))
        self.assertEqual(journal.REMINDER + "<unknown-tag>", journal.anonymous_prompt(journal.REMINDER + "<acme-card>"))
        for form in ("text", journal.REMINDER + "text", "<cross-session-message "):
            self.assertEqual(form, journal.anonymous_prompt(form))


class TranscriptTest(unittest.TestCase):
    def events(self, *records):
        with tempfile.TemporaryDirectory() as directory:
            path = os.path.join(directory, "t.jsonl")
            with open(path, "w", encoding="utf-8") as handle:
                handle.writelines(json.dumps(record) + "\n" for record in records)
            return [event[1:3] for event in reconcile.load_transcript(path, at(-10))]

    def test_queued_message_follows_the_question_it_was_delivered_after(self):
        wrap_up = {"type": "tool_use", "name": reconcile.WRAP_UP, "input": {"ask": "Which?"}}
        queued = {"type": "queued_command", "origin": {"kind": "human"}}
        self.assertEqual([("wrap_up", "Question/ask"), ("queued_prompt", None)], self.events(
            {"type": "assistant", "timestamp": at(5).isoformat(), "message": {"content": [wrap_up]}},
            {"type": "attachment", "timestamp": at(2).isoformat(), "attachment": queued},
            {"type": "attachment", "timestamp": at(6).isoformat(), "attachment": {"type": "queued_command", "origin": {"kind": "peer"}}}))

    def test_error_without_transcript_has_no_data(self):
        actual = reconcile.Actual()
        actual.errors = [(at(0), "known", "x"), (at(0), "absent", "x")]
        report = reconcile.Report()
        reconcile.check_errors(report, actual, {"known": [at(-1)]})
        self.assertEqual((1, 1, 0), (report.checks["E"]["ok"], report.checks["E"]["skipped"], len(report.checks["E"]["bad"])))


if __name__ == "__main__":
    unittest.main()
