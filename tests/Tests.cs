using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Web.Script.Serialization;
using AgentGlow.Sources.Claude;
using AgentGlow.Sources.Generic;
using AgentGlow.Sources.OpenCode;

namespace AgentGlow
{
    internal static class Tests
    {
        private const string Secret = "zzsecret";
        private const int TestPort = 50123;

        private static int failures;
        private static int passed;
        private static string sandbox;
        private static string dataDirectory;
        private static string recordsDirectory;

        private static int Main(string[] arguments)
        {
            sandbox = Path.Combine(Path.GetTempPath(), "AgentGlowTests-" + Guid.NewGuid().ToString("N"));
            dataDirectory = Path.Combine(sandbox, "data");
            recordsDirectory = Path.GetFullPath(arguments[0]);
            Directory.CreateDirectory(sandbox);
            try
            {
                Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(sandbox, "claude"));
                Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(sandbox, "config"));
                Redirect(typeof(AppIdentity), "DataDirectory", dataDirectory);
                Redirect(typeof(SetupLog), "FilePath", Path.Combine(sandbox, "setup.log"));
                Redirect(typeof(SetupLog), "PreviousFilePath", Path.Combine(sandbox, "setup.old.log"));
                if (!IsSandboxed())
                {
                    Console.WriteLine("FAIL paths are not redirected to the temporary folder, nothing was run");
                    return 2;
                }
                RunAll();
            }
            finally
            {
                DeleteSandbox();
            }
            Console.WriteLine("passed " + passed + ", failed " + failures);
            return failures == 0 ? 0 : 1;
        }

        private static void Redirect(Type type, string field, string value)
        {
            type.GetField(field, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).SetValue(null, value);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsSandboxed()
        {
            string[] paths =
            {
                AppIdentity.DataDirectory,
                UserDataPaths.Directory,
                AppSettings.FilePath,
                AppLog.FilePath,
                Private(typeof(AppLog), "PreviousFilePath"),
                EventJournal.FilePath,
                Private(typeof(EventJournal), "PreviousFilePath"),
                StatusSnapshot.Directory,
                Private(typeof(StatusHistory), "FilePath"),
                Private(typeof(StatusHistory), "PreviousFilePath"),
                Private(typeof(Sources.Claude.SessionStore), "FilePath"),
                Private(typeof(Sources.OpenCode.SessionStore), "FilePath"),
                Private(typeof(CrashReportConsent), "FilePath"),
                Private(typeof(UsageConsent), "FilePath"),
                Private(typeof(UsageConsent), "CountersPath"),
                SetupLog.FilePath,
                SetupLog.PreviousFilePath,
                ClaudeHooks.SettingsPath,
                OpenCodePlugin.PluginPath
            };
            foreach (string path in paths)
            {
                if (!path.StartsWith(sandbox + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private static string Private(Type type, string field)
        {
            return (string)type.GetField(field, BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunAll()
        {
            var tests = new List<Action>
            {
                ParserFields,
                ParserPrompts,
                ParserReply,
                ParserInterrupt,
                ParserRejects,
                RecordHasNoTexts,
                RecordReplaysTheSame,
                FingerprintMarkers,
                UnknownShellIsReported,
                OpenCodeCrash,
                OpenCodeRecordHasNoDirectory,
                HistoryHeldTime,
                JournalLines,
                JournalRotation,
                SnapshotContent,
                SnapshotLimit,
                SettingsDefaults,
                SettingsSaveAndLoad,
                SettingsLimits,
                SettingsUnreadable,
                ProfileOptions,
                ProfileConsents,
                ProfileSources,
                ProfileUnreadableSettings,
                ProfileReset,
                ProfileIntegrations,
                HooksOfPreviousVersion
            };
            foreach (Action test in tests) Run(test.Method.Name, test);
            string[] records = Directory.GetFiles(recordsDirectory, "*.jsonl");
            Check(records.Length > 0, "records found in " + recordsDirectory);
            foreach (string path in records)
            {
                string record = path;
                Run(Path.GetFileName(record), () => Replay(record));
            }
        }

        private static void Run(string name, Action test)
        {
            try
            {
                DeleteTree(dataDirectory);
                DeleteTree(Path.Combine(sandbox, "claude"));
                DeleteTree(Path.Combine(sandbox, "config"));
                test();
            }
            catch (Exception error)
            {
                Check(false, name + " threw " + error.GetType().Name + ": " + error.Message);
            }
        }

        private static void DeleteSandbox()
        {
            try
            {
                DeleteTree(sandbox);
            }
            catch (IOException error)
            {
                Console.WriteLine("temporary folder left: " + sandbox + ", " + error.Message);
            }
            catch (UnauthorizedAccessException error)
            {
                Console.WriteLine("temporary folder left: " + sandbox + ", " + error.Message);
            }
        }

        private static void DeleteTree(string directory)
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        private static void Check(bool condition, string name)
        {
            if (condition) passed++;
            else
            {
                failures++;
                Console.WriteLine("FAIL " + name);
            }
        }

        private static void Equal(object actual, object expected, string name)
        {
            Check(object.Equals(actual, expected), name + ": got [" + (actual ?? "null") + "], expected [" + (expected ?? "null") + "]");
        }

        private static string Json(object value)
        {
            return new JavaScriptSerializer().Serialize(value);
        }

        private static void Replay(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            var probe = new FakeShellProbe();
            IAgentSource source = CreateSource(name, probe);
            var settings = new AppSettings();
            ProcessIdentity process = ProcessIdentity.TryCapture(Process.GetCurrentProcess().Id);
            DateTime now = DateTime.UtcNow;
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> step = JsonText.ParseObject(lines[i]);
                if (step.ContainsKey("about")) continue;
                now = now.AddSeconds(Convert.ToDouble(step["after"]));
                source.Housekeep(now, settings);
                if (step.ContainsKey("restart"))
                {
                    source.Save();
                    source = CreateSource(name, probe);
                    source.Load();
                }
                object shell;
                if (step.TryGetValue("shell", out shell)) probe.Start((string)shell, now);
                if (step.ContainsKey("processGone")) process = new ProcessIdentity(process.ProcessId, DateTime.MinValue);
                object body;
                if (step.TryGetValue("event", out body))
                {
                    source.Handle(new EventRequest { Body = Json(body), Context = process }, now);
                }
                else if (step.ContainsKey("processGone"))
                {
                    foreach (KeyValuePair<string, Sources.Claude.SessionState> pair in ClaudeTracker(source).Snapshot()) pair.Value.Process = process;
                }
                source.CheckLiveness(now);
                Equal(TopStatus(source), step["expect"], name + ", line " + (i + 1));
            }
        }

        private static IAgentSource CreateSource(string record, IShellProbe probe)
        {
            if (record.StartsWith("claude-")) return new ClaudeSource(probe);
            if (record.StartsWith("opencode-")) return new OpenCodeSource();
            return new GenericSource();
        }

        private static Sources.Claude.SessionTracker ClaudeTracker(IAgentSource source)
        {
            return (Sources.Claude.SessionTracker)typeof(ClaudeSource).GetField("tracker", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(source);
        }

        private static string TopStatus(IAgentSource source)
        {
            List<ThreadInfo> threads = source.Threads();
            if (threads.Count == 0) return "none";
            GlowStatus top = GlowStatus.Idle;
            foreach (ThreadInfo thread in threads)
            {
                if (thread.Status > top) top = thread.Status;
            }
            return top.ToString();
        }

        private static HookEvent Hook(string fields)
        {
            return HookEventParser.Parse("{\"session_id\":\"s\"," + fields + "}");
        }

        private static HookEvent Prompt(string prompt)
        {
            return Hook("\"hook_event_name\":\"UserPromptSubmit\",\"prompt\":" + Json(prompt));
        }

        private static void ParserFields()
        {
            HookEvent hookEvent = Hook("\"hook_event_name\":\"Stop\",\"cwd\":\"D:\\\\work\\\\app\",\"agent_id\":\"a1\",\"background_tasks\":[{},{}]");
            Equal(hookEvent.EventName, "Stop", "event name");
            Equal(hookEvent.Cwd, "D:\\work\\app", "folder");
            Equal(hookEvent.AgentId, "a1", "agent");
            Equal(hookEvent.BackgroundTaskCount, 2, "background tasks");
            Equal(Hook("\"hook_event_name\":\"PermissionRequest\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"ls\"}").ShellCommand, "ls", "shell command");
            Equal(Hook("\"hook_event_name\":\"PermissionRequest\",\"tool_name\":\"Edit\",\"tool_input\":{\"command\":\"ls\"}").ShellCommand, null, "command of another tool");
            Equal(HookEventParser.Parse("{\"session_id\":\"s\",\"hook_event_name\":\"Stop\",\"broken\":").EventName, "Stop", "cut json is still read");
        }

        private static void ParserPrompts()
        {
            string[] automatic =
            {
                "<task-notification>\n<task-id>1</task-id>",
                "<agent-message from=\"a\">text",
                "<cross-session-message from=\"local_1\" from-name=\"x\">text",
                "<scheduled-task name=\"x\">text",
                "<side-sessions-event>text",
                "<ci-monitor-event>text",
                "<system-reminder>one</system-reminder>\n<cross-session-message from=\"1\">text",
                "<system-reminder>one</system-reminder>\n\n<system-reminder>two</system-reminder>\n<task-notification>"
            };
            foreach (string prompt in automatic) Check(Prompt(prompt).IsAutomaticWake, "automatic: " + prompt);
            string[] human =
            {
                "",
                "hello",
                "look at <cross-session-message from=\"1\">",
                "<system-reminder>one</system-reminder>\nhello",
                "<cross-session-messages are odd",
                "<system-reminder>not closed <task-notification>"
            };
            foreach (string prompt in human) Check(!Prompt(prompt).IsAutomaticWake, "human: " + prompt);
            Equal(Prompt("hello <b>").PromptForm, "text", "form of a plain prompt");
            Equal(Prompt("<new-kind-of-wake id=\"7\">text").PromptForm, "<new-kind-of-wake ", "form keeps an unknown service tag");
            Equal(Prompt("<system-reminder>one</system-reminder>\nhello").PromptForm, "<system-reminder></system-reminder>text", "form keeps the reminder");
        }

        private static void ParserReply()
        {
            Func<string, bool> awaits = input => Hook("\"hook_event_name\":\"PostToolUse\",\"tool_name\":\"mcp__ccd_turn__wrap_up\",\"tool_input\":" + input).AwaitsUserReply;
            Check(awaits("{\"ask\":\"Which?\"}"), "question in the wrap-up");
            Check(awaits("{\"blocked\":true}"), "blocked wrap-up");
            Check(awaits("{\"blocked\":\"true\"}"), "blocked as text");
            Check(!awaits("{\"recap\":\"done\"}"), "wrap-up without a question");
            Check(!awaits("{\"ask\":\" \",\"blocked\":false}"), "empty question");
        }

        private static void ParserInterrupt()
        {
            Equal(Hook("\"hook_event_name\":\"Interrupt\",\"source\":\"user\",\"reason\":\"permission_denied\"").InterruptReason, "permission_denied", "reason of the interrupt");
            Equal(Hook("\"hook_event_name\":\"Interrupt\",\"reason\":\"Some text\"").InterruptReason, "unknown", "text is not a reason");
            Equal(Hook("\"hook_event_name\":\"Interrupt\"").InterruptReason, "unknown", "interrupt without a reason");
            Equal(Hook("\"hook_event_name\":\"SessionEnd\",\"reason\":\"other\"").InterruptReason, null, "reason of another event");
            var source = new ClaudeSource(new FakeShellProbe());
            source.Handle(new EventRequest { Body = "{\"session_id\":\"s\",\"hook_event_name\":\"Interrupt\",\"reason\":\"stop\"}" }, DateTime.UtcNow);
            Equal(source.LastEventLabel, "Interrupt stop", "label of the interrupt");
            Equal(source.LastTurnKey, "s", "interrupt ends the turn");
        }

        private static void ParserRejects()
        {
            Equal(HookEventParser.Parse(""), null, "empty body");
            Equal(HookEventParser.Parse("{\"hook_event_name\":\"Stop\"}"), null, "no session");
            Equal(HookEventParser.Parse("{\"session_id\":\"a\\nb\",\"hook_event_name\":\"Stop\"}"), null, "line break in the session id");
            Equal(HookEventParser.Parse("{\"session_id\":\"" + new string('a', 200) + "\",\"hook_event_name\":\"Stop\"}"), null, "long session id");
            Equal(GlowEventParser.Parse("[]"), null, "opencode: not an object");
            Equal(GlowEventParser.Parse("{\"sessionId\":\"a\"}"), null, "opencode: no kind");
            Equal(GenericEvent.Parse("{\"app\":\"a\",\"session\":\"b\"}"), null, "generic: no status");
        }

        private static void RecordHasNoTexts()
        {
            string[] bodies =
            {
                "\"hook_event_name\":\"UserPromptSubmit\",\"cwd\":\"D:\\\\zzsecret\",\"prompt\":\"zzsecret\"",
                "\"hook_event_name\":\"UserPromptSubmit\",\"prompt\":\"<cross-session-message from=\\\"zzsecret\\\">zzsecret\"",
                "\"hook_event_name\":\"UserPromptSubmit\",\"prompt\":\"<zzsecret>\"",
                "\"hook_event_name\":\"PermissionRequest\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"zzsecret\",\"description\":\"zzsecret\"}",
                "\"hook_event_name\":\"PostToolUse\",\"tool_name\":\"Edit\",\"tool_input\":{\"zzsecret\":\"zzsecret\"},\"tool_response\":\"zzsecret\"",
                "\"hook_event_name\":\"PostToolUse\",\"tool_name\":\"mcp__ccd_turn__wrap_up\",\"tool_input\":{\"ask\":\"zzsecret\",\"recap\":\"zzsecret\"}",
                "\"hook_event_name\":\"Notification\",\"message\":\"zzsecret\"",
                "\"hook_event_name\":\"Interrupt\",\"source\":\"zzsecret 1\",\"reason\":\"zzsecret 1\",\"transcript_path\":\"zzsecret\"",
                "\"hook_event_name\":\"Stop\",\"background_tasks\":[{\"command\":\"zzsecret\"}],\"last_assistant_message\":\"zzsecret\""
            };
            foreach (string body in bodies)
            {
                string record = Json(HookEventRecord.Of(Hook(body)));
                Check(record.IndexOf(Secret, StringComparison.Ordinal) < 0, "no texts in the record: " + record);
            }
            HookEvent longId = HookEventParser.Parse("{\"session_id\":\"0123456789abcdef\",\"hook_event_name\":\"Stop\"}");
            Equal(HookEventRecord.Of(longId)["session_id"], "01234567", "short session id");
        }

        private static void RecordReplaysTheSame()
        {
            string[] bodies =
            {
                "\"hook_event_name\":\"UserPromptSubmit\",\"prompt\":\"hello\"",
                "\"hook_event_name\":\"UserPromptSubmit\",\"prompt\":\"<system-reminder>a</system-reminder>\\n<cross-session-message from=\\\"1\\\">b\"",
                "\"hook_event_name\":\"PermissionRequest\",\"tool_name\":\"Bash\",\"agent_id\":\"a1\",\"tool_input\":{\"command\":\"ls\"}",
                "\"hook_event_name\":\"PostToolUse\",\"tool_name\":\"mcp__ccd_turn__wrap_up\",\"tool_input\":{\"ask\":\"Which?\"}",
                "\"hook_event_name\":\"Notification\",\"message\":\"Claude needs your permission\"",
                "\"hook_event_name\":\"Stop\",\"background_tasks\":[{},{}]",
                "\"hook_event_name\":\"Interrupt\",\"reason\":\"stop\""
            };
            foreach (string body in bodies)
            {
                HookEvent original = Hook(body);
                HookEvent replayed = HookEventParser.Parse(Json(HookEventRecord.Of(original)));
                Equal(replayed.EventName, original.EventName, "replayed name");
                Equal(replayed.IsAutomaticWake, original.IsAutomaticWake, "replayed wake: " + body);
                Equal(replayed.PromptForm, original.PromptForm, "replayed prompt form: " + body);
                Equal(replayed.InterruptReason, original.InterruptReason, "replayed interrupt: " + body);
                Equal(replayed.AwaitsUserReply, original.AwaitsUserReply, "replayed question: " + body);
                Equal(replayed.BackgroundTaskCount, original.BackgroundTaskCount, "replayed background tasks: " + body);
                Equal(replayed.AgentId, original.AgentId, "replayed agent: " + body);
                Equal(replayed.ShellCommand == null, original.ShellCommand == null, "replayed shell command: " + body);
                Equal(Sources.Claude.SessionTracker.NotificationType(replayed), Sources.Claude.SessionTracker.NotificationType(original), "replayed notification: " + body);
            }
            string call = "\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"ls\"}";
            Equal(Json(HookEventRecord.Of(Hook("\"hook_event_name\":\"PermissionRequest\"," + call))["tool_input"]),
                Json(HookEventRecord.Of(Hook("\"hook_event_name\":\"PostToolUse\"," + call))["tool_input"]), "one call has one alias");
        }

        private static void FingerprintMarkers()
        {
            string print = CommandFingerprint.OfCommand("git log --oneline 'a b'");
            Check(CommandFingerprint.ShellRuns("bash -c \"source x && eval 'git log --oneline '\\''a b'\\''' < /dev/null\"", print), "previous wrapper");
            Check(CommandFingerprint.ShellRuns("bash -c \"source x && _cc_keep=1 && { eval 'git log --oneline '\\''a b'\\''' < /dev/null; }\"", print), "current wrapper");
            Check(CommandFingerprint.ShellRuns("bash -c \"eval 'prepare' && eval 'git log --oneline '\\''a b'\\'''\"", print), "second eval");
            Check(!CommandFingerprint.ShellRuns("bash -c \"source x && { eval 'git status'; }\"", print), "another command");
            Check(!CommandFingerprint.ShellRuns("bash -c \"git log --oneline 'a b'\"", print), "no eval");
            Check(!CommandFingerprint.ShellRuns(null, print), "command line is not readable");
            Equal(CommandFingerprint.OfCommand("--- '' "), null, "nothing to compare");
        }

        private static void UnknownShellIsReported()
        {
            Check(StateAfterShell("bash.exe -c \"run 'c1'\"").Contains("shell=unmarked+9s"), "wrapper without eval is reported");
            Check(!StateAfterShell("bash.exe -c \"eval 'c2'\"").Contains("shell="), "another command is not reported");
            Check(!StateAfterShell("cmd.exe /c hook", "bash.exe -c \"eval 'c1'\"").Contains("shell="), "report is dropped once the command is recognized");
            Check(StateAfterShell("bash.exe -c \"eval 'c2'\"", "bash.exe -c \"run 'c1'\"").Contains("shell=unmarked+10s"), "another command does not hide a new wrapper");
            Check(StateAfterShell(new string[] { null }).Contains("shell=unreadable+9s"), "unreadable command line is reported");
            Check(!StateAfterShell("bash.exe -c \"eval 'c1'\"").Contains("shell="), "recognized command is not reported");
        }

        private static string StateAfterShell(params string[] commandLines)
        {
            var probe = new FakeShellProbe();
            var source = new ClaudeSource(probe);
            ProcessIdentity process = ProcessIdentity.TryCapture(Process.GetCurrentProcess().Id);
            DateTime now = DateTime.UtcNow;
            string session = "{\"session_id\":\"s\",\"hook_event_name\":";
            source.Handle(new EventRequest { Body = session + "\"PermissionRequest\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"c1\"}}", Context = process }, now);
            source.Handle(new EventRequest { Body = session + "\"Notification\",\"notification_type\":\"permission_prompt\"}", Context = process }, now.AddSeconds(6));
            for (int i = 0; i < commandLines.Length; i++)
            {
                probe.Start(commandLines[i], now.AddSeconds(14 + i));
                source.CheckLiveness(now.AddSeconds(15 + i));
            }
            return source.Threads()[0].Detail;
        }

        private static void OpenCodeCrash()
        {
            var tracker = new Sources.OpenCode.SessionTracker();
            DateTime now = DateTime.UtcNow;
            int self = Process.GetCurrentProcess().Id;
            tracker.Apply(new GlowEvent { Kind = GlowEventKinds.Busy, SessionId = "root", ProcessId = self }, now);
            Equal(tracker.MarkCrashed(self, "server", now), 1, "crash marks the thread");
            Equal(tracker.TopStatus, GlowStatus.Error, "crash is an error");
            Check(tracker.ForgetCrashedExcept(self + 1), "new server clears the crash");
            Equal(tracker.TopStatus, GlowStatus.Idle, "nothing left after the crash");
            Equal(tracker.MarkCrashed(self, "server", now), 0, "crash without threads");
            Equal(tracker.TopStatus, GlowStatus.Error, "crash without threads is shown too");
            Check(ServerProcessWatch.IsCrash(unchecked((int)0xC0000005)), "access violation is a crash");
            Check(!ServerProcessWatch.IsCrash(1) && !ServerProcessWatch.IsCrash(0) && !ServerProcessWatch.IsCrash(-1), "usual exits are not crashes");
        }

        private static void OpenCodeRecordHasNoDirectory()
        {
            GlowEvent glowEvent = GlowEventParser.Parse("{\"kind\":\"busy\",\"sessionId\":\"ses_0123456789\",\"directory\":\"D:\\\\zzsecret\",\"pid\":7}");
            string record = Json(GlowEventRecord.Of(glowEvent));
            Check(record.IndexOf(Secret, StringComparison.Ordinal) < 0, "no folder in the record: " + record);
            GlowEvent replayed = GlowEventParser.Parse(record);
            Equal(replayed.Kind, "busy", "replayed kind");
            Equal(replayed.SessionId, "23456789", "replayed session");
            Equal(replayed.ProcessId, 7, "replayed process");
        }

        private static List<ThreadInfo> Thread(GlowStatus status)
        {
            return new List<ThreadInfo> { new ThreadInfo { Key = "t1", Status = status, Source = "Claude Code", Project = Secret, Detail = "work=" + status } };
        }

        private static void HistoryHeldTime()
        {
            var history = new StatusHistory();
            DateTimeOffset start = DateTimeOffset.Now.AddMinutes(1);
            history.Stamp = start;
            List<StatusChange> changes = history.Record(Thread(GlowStatus.Working), "Working", "claude UserPromptSubmit text");
            Equal(changes.Count, 2, "first record: thread and shown");
            Equal(changes[0].HeldSeconds, 0.0, "nothing was held before");
            history.Stamp = start.AddSeconds(30);
            Equal(history.Record(Thread(GlowStatus.Working), "Working", "claude PostToolUse Read").Count, 0, "no change, no lines");
            history.Stamp = start.AddSeconds(42);
            changes = history.Record(Thread(GlowStatus.Done), "Done", "claude Stop bg=0");
            Equal(changes[0].From + ">" + changes[0].To + " " + changes[0].HeldSeconds, "Working>Done 42", "held time of the previous status");
            history.Stamp = start.AddSeconds(50);
            Equal(history.HeldSeconds("t1"), 8.0, "current status holds");
            changes = history.Record(new List<ThreadInfo>(), "Idle", "claude SessionEnd ");
            Equal(changes[0].To, "gone", "closed thread");
            Equal(history.HeldSeconds("t1"), 0.0, "closed thread is forgotten");
        }

        private static void JournalLines()
        {
            var source = new ClaudeSource(new FakeShellProbe());
            var history = new StatusHistory();
            var journal = new EventJournal();
            source.Handle(new EventRequest { Body = "{\"session_id\":\"0123456789\",\"cwd\":\"D:\\\\zzsecret\",\"hook_event_name\":\"UserPromptSubmit\",\"prompt\":\"zzsecret\"}" }, DateTime.UtcNow);
            journal.Event(DateTimeOffset.Now, source, source.Threads(), history.Record(source.Threads(), "Working", "x"));
            journal.Tick("liveness", new List<StatusChange>());
            source.Handle(new EventRequest { Body = "zzsecret" }, DateTime.UtcNow);
            journal.Event(DateTimeOffset.Now, source, source.Threads(), history.Record(source.Threads(), "Working", "x"));
            List<string> lines = EventJournal.Tail(10);
            Equal(lines.Count, 2, "a line for every event, none for an empty tick");
            Dictionary<string, object> line = JsonText.ParseObject(lines[0]);
            Equal(line["thread"], "01234567", "thread of the event");
            Equal(line["state"], "work=Working", "state of the thread");
            Check(line.ContainsKey("event") && line.ContainsKey("changes") && line.ContainsKey("shown"), "event, change and shown status");
            Equal(JsonText.ParseObject(lines[1])["cause"], "claude unparsed", "unparsed event is noted");
            foreach (string text in lines) Check(text.IndexOf(Secret, StringComparison.Ordinal) < 0, "no texts in the journal: " + text);
            Equal(EventJournal.Tail(1)[0], lines[1], "tail keeps the last lines");
        }

        private static void JournalRotation()
        {
            Directory.CreateDirectory(dataDirectory);
            File.WriteAllText(EventJournal.FilePath, new string('x', 8 * 1024 * 1024 + 1));
            new EventJournal().Mark("start", new List<StatusChange>());
            Check(new FileInfo(EventJournal.FilePath).Length < 1024, "full journal is moved away");
            Check(File.Exists(Path.Combine(dataDirectory, "events.old.jsonl")), "previous journal is kept");
        }

        private static void SnapshotContent()
        {
            var history = new StatusHistory();
            var journal = new EventJournal();
            List<ThreadInfo> threads = Thread(GlowStatus.Permission);
            journal.Tick("liveness", history.Record(threads, "Permission", "liveness"));
            string path = StatusSnapshot.Save(DateTime.Now, "Permission", threads, history);
            string text = File.ReadAllText(path, Encoding.UTF8);
            Check(text.IndexOf(Secret, StringComparison.Ordinal) < 0, "no project name in the snapshot");
            Dictionary<string, object> content = JsonText.ParseObject(text);
            Equal(content["version"], AppIdentity.Version, "snapshot version");
            Equal(content["shown"], "Permission", "snapshot shown status");
            var thread = (Dictionary<string, object>)((object[])content["threads"])[0];
            Equal(thread["thread"] + " " + thread["status"] + " " + thread["state"], "t1 Permission work=Permission", "snapshot thread");
            Equal(((object[])content["journal"]).Length, 1, "snapshot holds the journal tail");
        }

        private static void SnapshotLimit()
        {
            var history = new StatusHistory();
            DateTime start = new DateTime(2026, 1, 1, 12, 0, 0);
            for (int i = 0; i < 23; i++) StatusSnapshot.Save(start.AddMinutes(i), "Idle", new List<ThreadInfo>(), history);
            string[] files = Directory.GetFiles(StatusSnapshot.Directory);
            Array.Sort(files, StringComparer.Ordinal);
            Equal(files.Length, 20, "number of snapshots is limited");
            Equal(Path.GetFileName(files[0]), "status-20260101-120300.json", "the oldest snapshots are removed");
        }

        private static void WriteSettings(params string[] lines)
        {
            Directory.CreateDirectory(dataDirectory);
            File.WriteAllLines(AppSettings.FilePath, lines);
        }

        private static void SettingsDefaults()
        {
            AppSettings settings = AppSettings.Load();
            Check(!AppSettings.FileExists && settings.ReadError == null, "no file is not an error");
            Equal(settings.EventPort, 47651, "default port");
            Equal(string.Join(",", settings.EnabledSources.ToArray()), "claude,opencode,generic", "all sources by default");
            Equal(settings.WorkingTimeoutMinutes + "/" + settings.DoneTimeoutMinutes + "/" + settings.DarkAfterMinutes, "30/120/30", "default timeouts");
        }

        private static void SettingsSaveAndLoad()
        {
            var settings = new AppSettings { EventPort = 50000, WorkingTimeoutMinutes = 7, DoneTimeoutMinutes = 8, DarkAfterMinutes = 0, LaunchOpenRgb = false, OpenRgbPath = "D:\\rgb.exe" };
            settings.EnabledSources = new List<string> { "opencode" };
            settings.DeviceNames = new List<string> { "Плата", "Fan 2" };
            settings.FixedDeviceNames = new List<string> { "Fan 2" };
            settings.Effects[GlowStatus.Question] = new StatusEffect(EffectKind.Off, 0x123456, 2);
            Equal(settings.Save(), null, "settings saved");
            AppSettings loaded = AppSettings.Load();
            Equal(loaded.EventPort + "/" + loaded.WorkingTimeoutMinutes + "/" + loaded.DoneTimeoutMinutes + "/" + loaded.DarkAfterMinutes, "50000/7/8/0", "numbers survive");
            Equal(loaded.LaunchOpenRgb + " " + loaded.OpenRgbPath, "False D:\\rgb.exe", "OpenRGB choice survives");
            Equal(string.Join(",", loaded.EnabledSources.ToArray()), "opencode", "sources survive");
            Equal(string.Join("|", loaded.DeviceNames.ToArray()), "Плата|Fan 2", "devices survive");
            Equal(string.Join("|", loaded.FixedDeviceNames.ToArray()), "Fan 2", "fixed devices survive");
            foreach (GlowStatus status in StatusCatalog.ByPriority) Check(loaded.EffectFor(status).SameAs(settings.EffectFor(status)), "effect survives: " + status);
            Check(loaded.Clone().EffectFor(GlowStatus.Question).SameAs(settings.EffectFor(GlowStatus.Question)), "clone keeps effects");
        }

        private static void SettingsLimits()
        {
            WriteSettings("eventPort=80", "workingTimeoutMinutes=-5", "doneTimeoutMinutes=99999", "darkAfterMinutes=abc", "sources= Claude , unknown,claude", "devices= | ", "no separator", "=5", "effect.Unknown=1", "SOMETHING=1");
            AppSettings settings = AppSettings.Load();
            Equal(settings.EventPort, 1024, "low port is raised");
            Equal(settings.WorkingTimeoutMinutes, 0, "negative timeout");
            Equal(settings.DoneTimeoutMinutes, 1440, "large timeout");
            Equal(settings.DarkAfterMinutes, 30, "not a number");
            Equal(string.Join(",", settings.EnabledSources.ToArray()), "claude", "unknown and repeated sources");
            Equal(settings.DeviceNames, null, "empty device list means all devices");
        }

        private static void SettingsUnreadable()
        {
            WriteSettings("eventPort=50000");
            using (new FileStream(AppSettings.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                AppSettings settings = AppSettings.Load();
                Check(settings.ReadError != null && !settings.ReadDenied, "busy file is an error, not defaults");
                Check(settings.Save() != null, "busy file: save reports a problem");
            }
            Equal(AppSettings.Load().EventPort, 50000, "settings are intact afterwards");
        }

        private static InstallRequest Request(params string[] options)
        {
            var request = new InstallRequest();
            foreach (string option in options) request.CheckedOptions.Add(option);
            return request;
        }

        private static InstallRequest Before(params string[] options)
        {
            InstallRequest request = Request(options);
            SetupProfile.BeforeExtract(request, (percent, text) => { }, new List<string>());
            return request;
        }

        private static string CheckedOptions()
        {
            var keys = new List<string>();
            foreach (SetupOption option in SetupProfile.Options()) keys.Add(option.Key + (option.Checked ? "+" : "-"));
            return string.Join(" ", keys.ToArray());
        }

        private static void ProfileOptions()
        {
            Equal(CheckedOptions(), "resetSettings- source.claude+ source.opencode+ crashReports- usageStatistics+", "clean machine");
            WriteSettings("sources=claude,generic");
            CrashReportConsent.Set(true);
            UsageConsent.Set(false);
            Equal(CheckedOptions(), "resetSettings- source.claude+ source.opencode- crashReports+ usageStatistics-", "choices are kept on update");
        }

        private static void ProfileConsents()
        {
            Before("crashReports", "usageStatistics");
            Check(CrashReportConsent.IsGiven && UsageConsent.IsGiven, "both consents are written");
            Before();
            Check(!CrashReportConsent.IsGiven && !UsageConsent.IsGiven, "both consents are taken back");
        }

        private static void ProfileSources()
        {
            WriteSettings("eventPort=" + TestPort, "sources=claude,opencode", "effect.Question=" + new StatusEffect(EffectKind.Off, 0x123456, 2).Serialize());
            SetupProfile.SaveSettings(Before("source.opencode"));
            AppSettings settings = AppSettings.Load();
            Equal(string.Join(",", settings.EnabledSources.ToArray()), "opencode,generic", "unchecked source is off, the general one stays");
            Equal(settings.EventPort, TestPort, "update keeps the port");
            Equal(settings.EffectFor(GlowStatus.Question).Kind, EffectKind.Off, "update keeps effects");
        }

        private static void ProfileUnreadableSettings()
        {
            Directory.CreateDirectory(dataDirectory);
            Directory.CreateDirectory(AppSettings.FilePath);
            Equal(AppSettings.Load().ReadError, null, "a folder instead of the file is no settings");
            Directory.Delete(AppSettings.FilePath);
            WriteSettings("eventPort=" + TestPort);
            string denied = "*S-1-1-0:(R)";
            Icacls("/deny " + denied);
            try
            {
                Before();
                Check(false, "installer refuses unreadable settings");
            }
            catch (InvalidOperationException error)
            {
                Check(error.Message.Contains(AppSettings.FilePath) && error.Message.Contains("Нет доступа"), "refusal names the file and the reason: " + error.Message);
            }
            finally
            {
                Icacls("/remove:d *S-1-1-0");
            }
            Equal(AppSettings.Load().EventPort, TestPort, "refusal leaves the settings alone");
        }

        private static void Icacls(string arguments)
        {
            string program = Path.Combine(Environment.SystemDirectory, "icacls.exe");
            var start = new ProcessStartInfo(program, "\"" + AppSettings.FilePath + "\" " + arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (Process process = Process.Start(start))
            {
                process.StandardOutput.ReadToEnd();
                process.WaitForExit();
            }
        }

        private static void ProfileReset()
        {
            WriteSettings("eventPort=" + TestPort, "sources=claude");
            string kept = Path.Combine(dataDirectory, "sessions.txt");
            File.WriteAllText(kept, "kept");
            SetupProfile.SaveSettings(Before("resetSettings", "source.claude"));
            Equal(AppSettings.Load().EventPort, 47651, "reset returns the default port");
            Equal(File.ReadAllText(kept), "kept", "reset keeps thread statuses");
        }

        private static void ProfileIntegrations()
        {
            string foreign = "{\"model\":\"x\",\"hooks\":{\"Stop\":[{\"hooks\":[{\"type\":\"command\",\"command\":\"mine\"}]}]}}";
            Directory.CreateDirectory(Path.GetDirectoryName(ClaudeHooks.SettingsPath));
            File.WriteAllText(ClaudeHooks.SettingsPath, foreign);
            WriteSettings("eventPort=" + TestPort);
            var notes = new List<string>();
            SetupProfile.ApplyIntegrations(Before("source.claude", "source.opencode"), notes);
            Check(ClaudeHooks.AreInstalled(TestPort), "hooks are installed");
            Check(!ClaudeHooks.AreInstalled(TestPort + 1), "hooks of another port do not count");
            Check(OpenCodePlugin.IsInstalled(TestPort), "plugin is installed");
            Check(File.ReadAllText(OpenCodePlugin.PluginPath).IndexOf("{{PORT}}", StringComparison.Ordinal) < 0, "plugin knows the port");
            Check(File.ReadAllText(ClaudeHooks.SettingsPath).Contains("mine"), "foreign hook stays");
            Equal(notes.Count, 2, "a note for every integration");
            SetupProfile.ApplyIntegrations(Before(), notes);
            Check(!ClaudeHooks.AreInstalled(TestPort) && !File.Exists(OpenCodePlugin.PluginPath), "both integrations are removed");
            Equal(Json(JsonText.ParseObject(File.ReadAllText(ClaudeHooks.SettingsPath))), Json(JsonText.ParseObject(foreign)), "foreign settings are the same after removal");
        }

        private static void HooksOfPreviousVersion()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ClaudeHooks.SettingsPath));
            ClaudeHooks.Install(TestPort);
            Dictionary<string, object> root = JsonText.ParseObject(File.ReadAllText(ClaudeHooks.SettingsPath));
            string complete = Json(root);
            Check(((Dictionary<string, object>)root["hooks"]).Remove("Interrupt"), "interrupt hook is installed");
            File.WriteAllText(ClaudeHooks.SettingsPath, Json(root));
            Check(!ClaudeHooks.AreInstalled(TestPort), "hooks without the interrupt are incomplete");
            ClaudeHooks.Install(TestPort);
            Check(ClaudeHooks.AreInstalled(TestPort), "update adds the interrupt hook");
            Equal(File.ReadAllText(ClaudeHooks.SettingsPath).Split(new[] { ClaudeHooks.Url(TestPort) }, StringSplitOptions.None).Length,
                complete.Split(new[] { ClaudeHooks.Url(TestPort) }, StringSplitOptions.None).Length, "update does not repeat hooks");
        }
    }
}
