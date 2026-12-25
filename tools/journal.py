import argparse
import datetime as dt
import json
import os
import re
import sys
from collections import Counter

FILES = ("events.old.jsonl", "events.jsonl")
LOCAL = dt.datetime.now().astimezone().tzinfo
SHOWN_LIMITS = {"Permission": 600, "Working": 1800, "Error": 3600}
BLINK_SECONDS = 1.0
QUICK_ANSWER_SECONDS = 2.0
MAX_ROWS = 25
WRAP_UP = "mcp__ccd_turn__wrap_up"
REMINDER = "<system-reminder></system-reminder>"
SERVICE_TAG = re.compile("^(?:" + REMINDER + ")?<(?!system-reminder>)([a-z-]+)[ >]")
KNOWN_TAGS = ("task-notification", "agent-message", "cross-session-message", "scheduled-task", "side-sessions-event", "ci-monitor-event")
UNKNOWN_TAG = "unknown-tag"
LOST_SHELL = re.compile(r" shell=(unmarked|unreadable)")
EXPECTED_ENDS = ("start", "reset", "housekeeping", "display")
TITLES = {
    "marked": "Отмечено «Статус неверный»",
    "reset": "Статусы сброшены вручную",
    "long": "Долго висел",
    "timeout": "«Работаю» снят таймаутом: пропущен конец хода или прерывание",
    "blink": "Мигнул: держался меньше секунды",
    "wrong": "Снят не тем событием",
    "quick": "Вопрос снят сразу после показа: сообщение стояло в очереди",
    "shell": "Запуск команды после разрешения не узнан",
    "tag": "Незнакомое служебное сообщение принято за человека",
    "unparsed": "Событие не разобрано",
}


def data_directory():
    return os.path.join(os.environ.get("LOCALAPPDATA", ""), "AgentGlow")


def load(directory, since=None):
    lines = []
    for name in FILES:
        path = os.path.join(directory, name)
        if not os.path.exists(path):
            continue
        with open(path, encoding="utf-8", errors="replace") as handle:
            for text in handle:
                try:
                    line = json.loads(text)
                    line["when"] = dt.datetime.fromisoformat(line["at"])
                except (ValueError, KeyError, TypeError):
                    continue
                if since is None or line["when"] >= since:
                    lines.append(line)
    return lines


def is_human_prompt(line):
    return line["cause"].startswith("claude UserPromptSubmit") and not line["cause"].endswith(" wake")


def closes_reply(line):
    cause = line["cause"]
    return is_human_prompt(line) or cause.endswith(" " + WRAP_UP) or cause.startswith(("claude StopFailure", "claude SessionEnd"))


def suspicious_changes(line):
    cause = line["cause"]
    for change in line.get("changes", []):
        status, held, thread = change["from"], change["held"], change["thread"]
        if cause.startswith(EXPECTED_ENDS) and cause != "housekeeping":
            continue
        if cause == "housekeeping" and status == "Working" and change["to"] == "Idle":
            yield "timeout", thread, status, held
        elif held > SHOWN_LIMITS.get(status, float("inf")) and (status != "Working" or change["to"] == "gone"):
            yield "long", thread, status, held
        if status == "Permission" and change["to"] == "Done" and not cause.startswith("claude Interrupt "):
            yield "wrong", thread, status, held
        if 0 < held < BLINK_SECONDS and status not in ("none", "Idle", "Working"):
            yield "blink", thread, status, held


def find_suspicious(lines):
    awaiting = {}
    reported_shells = {}
    for line in lines:
        cause = line["cause"]
        thread = line.get("thread", "")
        state = line.get("state") or ""
        if cause.startswith("start "):
            awaiting.clear()
        if cause.startswith("wrong status"):
            yield line, "marked", "", cause.split(": ", 1)[-1], None
        elif cause == "reset":
            awaiting.clear()
            yield line, "reset", "", "", None
        elif cause.endswith(" unparsed"):
            yield line, "unparsed", "", cause, None
        for kind, changed, status, held in suspicious_changes(line):
            yield line, kind, changed, status, held
        if "source" not in line:
            for change in line.get("changes", []):
                if change["from"] == "Question":
                    awaiting.pop(change["thread"], None)
        if line.get("source") != "claude" or not thread:
            continue
        shell = LOST_SHELL.search(state)
        if shell and reported_shells.get(thread) != state[shell.start():]:
            yield line, "shell", thread, state[shell.start():].strip(), None
        reported_shells[thread] = state[shell.start():] if shell else None
        prompt = (line.get("event") or {}).get("prompt", "")
        if is_human_prompt(line) and SERVICE_TAG.match(prompt):
            yield line, "tag", thread, prompt, None
        if " reply" in state:
            awaiting.setdefault(thread, line["when"])
        elif thread in awaiting:
            shown_for = (line["when"] - awaiting.pop(thread)).total_seconds()
            if not closes_reply(line):
                yield line, "wrong", thread, "Question", shown_for
            elif is_human_prompt(line) and shown_for < QUICK_ANSWER_SECONDS:
                yield line, "quick", thread, "Question", shown_for


def render_summary(lines, days):
    found = {kind: [] for kind in TITLES}
    for line, kind, thread, detail, held in find_suspicious(lines):
        found[kind].append((line, thread, detail, held))
    out = ["# Журнал событий AgentGlow: подозрительное", ""]
    if not lines:
        return "\n".join(out + ["За " + str(days) + " дн. записей нет.", ""])
    sources = Counter(line["source"] for line in lines if "source" in line)
    out.append("Период: " + moment(lines[0]) + " — " + moment(lines[-1]) + ". Событий: "
               + (", ".join(name + " " + str(count) for name, count in sorted(sources.items())) or "нет") + ".")
    out += ["", "| Что | Сколько |", "|---|---|"]
    out += ["| " + TITLES[kind] + " | " + str(len(rows)) + " |" for kind, rows in found.items()]
    for kind, rows in found.items():
        if not rows:
            continue
        out += ["", "## " + TITLES[kind], "", "| Время | Тред | Что | Держался, с | Событие |", "|---|---|---|---|---|"]
        for line, thread, detail, held in rows[-MAX_ROWS:]:
            out.append("| " + " | ".join((moment(line), thread, detail, "" if held is None else format(held, ".1f"), line["cause"])) + " |")
        if len(rows) > MAX_ROWS:
            out += ["", "Показаны последние " + str(MAX_ROWS) + " из " + str(len(rows)) + "."]
    return "\n".join(out) + "\n"


def moment(line):
    return line["when"].astimezone(LOCAL).strftime("%m-%d %H:%M:%S")


class Aliases:
    def __init__(self, pattern):
        self.pattern = pattern
        self.known = {}

    def of(self, value):
        return self.known.setdefault(value, self.pattern(len(self.known) + 1))


def anonymous_prompt(form):
    tag = SERVICE_TAG.match(form)
    if not tag or tag.group(1) in KNOWN_TAGS:
        return form
    return form[:tag.start(1)] + UNKNOWN_TAG + form[tag.end(1):]


def anonymous(event, ids, calls):
    clean = {}
    for key, value in event.items():
        if key in ("pid", "retryAt", "pluginVersion"):
            continue
        if key in ("session_id", "agent_id", "sessionId", "parentId", "session"):
            clean[key] = ids.of(value)
        elif key == "requestId":
            clean[key] = calls.of(value)
        elif key == "prompt":
            clean[key] = anonymous_prompt(value)
        elif key == "app":
            clean[key] = "tool"
        elif key == "tool_name" and value.startswith("mcp__") and value != WRAP_UP:
            clean[key] = "mcp__tool"
        elif key == "tool_input":
            clean[key] = {name: calls.of(item) if isinstance(item, str) else item for name, item in value.items()}
        else:
            clean[key] = value
    return clean


def extract(lines, thread, begin, end, about):
    ids = Aliases(lambda number: str(number) * 8 if number < 10 else format(number, "08d"))
    calls = Aliases(lambda number: "c" + str(number))
    steps = [{"about": about}]
    status = "none"
    previous = None
    command = None
    source = None
    for line in lines:
        changed = [change for change in line.get("changes", []) if change["thread"] == thread]
        if changed:
            status = "none" if changed[-1]["to"] == "gone" else changed[-1]["to"]
        own = line.get("thread") == thread and "event" in line
        if own:
            source = line["source"]
        if own and line["event"].get("hook_event_name") == "PermissionRequest":
            command = line["event"].get("tool_input", {}).get("command")
        if not (own or changed) or not begin <= line["when"] <= end:
            continue
        if line["cause"] == "liveness" and status == "none" and source != "claude":
            break
        step = {"after": 0 if previous is None else round((line["when"] - previous).total_seconds(), 1)}
        previous = line["when"]
        if own:
            step["event"] = anonymous(line["event"], ids, calls)
        elif line["cause"] == "start":
            step["restart"] = True
        elif line["cause"] == "liveness" and status == "none":
            step["processGone"] = True
        elif line["cause"] == "liveness" and changed[-1]["from"] == "Permission":
            step["shell"] = "bash.exe -c \"eval '" + (calls.of(command) if command else "other") + "'\""
        step["expect"] = status
        steps.append(step)
    return "".join(json.dumps(step, ensure_ascii=False) + "\n" for step in steps)


def local_time(text):
    return dt.datetime.fromisoformat(text).replace(tzinfo=LOCAL)


def parse_args(arguments):
    parser = argparse.ArgumentParser(description="Разбор журнала событий AgentGlow")
    commands = parser.add_subparsers(dest="command", required=True)
    summary = commands.add_parser("summary", help="сводка подозрительного")
    summary.add_argument("--days", type=int, default=7)
    record = commands.add_parser("extract", help="обезличенная запись-тест одного треда")
    record.add_argument("--thread", required=True, help="короткий номер треда из сводки")
    record.add_argument("--begin", type=local_time, required=True, help="2026-01-31T12:00:00")
    record.add_argument("--end", type=local_time, required=True)
    record.add_argument("--about", required=True, help="какую ситуацию показывает запись")
    for command in (summary, record):
        command.add_argument("--data", default=data_directory())
        command.add_argument("--out")
    return parser.parse_args(arguments)


def main(arguments=None):
    args = parse_args(arguments)
    if args.command == "summary":
        text = render_summary(load(args.data, dt.datetime.now(LOCAL) - dt.timedelta(days=args.days)), args.days)
    else:
        text = extract(load(args.data), args.thread, args.begin, args.end, args.about)
    if args.out:
        with open(args.out, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
    else:
        sys.stdout.reconfigure(encoding="utf-8")
        sys.stdout.write(text)


if __name__ == "__main__":
    main()
