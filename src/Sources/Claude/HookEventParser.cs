using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace AgentGlow.Sources.Claude
{
    internal static class HookEventParser
    {
        private const int SerializerRecursionLimit = 1000;
        private const string ShellTool = "Bash";
        internal const string TurnWrapUpTool = "mcp__ccd_turn__wrap_up";
        private const int MaxIdLength = 128;
        private const int MaxNameLength = 256;
        private const int MaxPathLength = 1024;
        private static readonly string[] AutomaticPromptPrefixes =
        {
            "<task-notification>",
            "<agent-message ",
            "<cross-session-message ",
            "<scheduled-task ",
            "<side-sessions-event>",
            "<ci-monitor-event>"
        };
        private const string ReminderStart = "<system-reminder>";
        private const string ReminderEnd = "</system-reminder>";
        private const string PlainPromptForm = "text";
        private static readonly Regex ServiceTag = new Regex(@"\G<[a-z]+(?:-[a-z]+)+[ >]");
        private const int MaxServiceTagLength = 40;
        private static readonly Regex PlainReason = new Regex(@"^[a-z_]{1,24}\z");
        private const string UnknownReason = "unknown";

        public static HookEvent Parse(string json)
        {
            Dictionary<string, object> root = TryDeserialize(json);
            var hookEvent = new HookEvent();
            hookEvent.SessionId = Field(root, json, "session_id");
            hookEvent.EventName = Field(root, json, "hook_event_name");
            hookEvent.NotificationType = Field(root, json, "notification_type");
            hookEvent.Message = Field(root, json, "message");
            hookEvent.ToolName = Field(root, json, "tool_name");
            hookEvent.Cwd = Field(root, json, "cwd");
            hookEvent.AgentId = Field(root, json, "agent_id");
            hookEvent.BackgroundTaskCount = ListLength(root, "background_tasks");
            hookEvent.CallKey = CallKey(root, hookEvent);
            hookEvent.ShellCommand = ShellCommand(root, hookEvent);
            hookEvent.AwaitsUserReply = AwaitsUserReply(root, hookEvent);
            if (hookEvent.EventName == "UserPromptSubmit")
            {
                string prompt = Field(root, json, "prompt") ?? "";
                int start = AutomaticPrefixPosition(prompt);
                hookEvent.IsAutomaticWake = start >= 0;
                hookEvent.PromptForm = PromptForm(prompt, start >= 0 ? start : AfterReminders(prompt));
            }
            if (hookEvent.EventName == "Interrupt")
            {
                string reason = Field(root, json, "reason") ?? "";
                hookEvent.InterruptReason = PlainReason.IsMatch(reason) ? reason : UnknownReason;
            }
            if (string.IsNullOrEmpty(hookEvent.SessionId) || string.IsNullOrEmpty(hookEvent.EventName)) return null;
            if (!IsPlain(hookEvent.SessionId, MaxIdLength) || !IsPlain(hookEvent.EventName, MaxNameLength)) return null;
            if (hookEvent.AgentId != null && !IsPlain(hookEvent.AgentId, MaxIdLength)) return null;
            if (hookEvent.ToolName != null && !IsPlain(hookEvent.ToolName, MaxNameLength)) return null;
            if (hookEvent.Cwd != null && !IsPlain(hookEvent.Cwd, MaxPathLength)) hookEvent.Cwd = null;
            if (hookEvent.NotificationType != null && !IsPlain(hookEvent.NotificationType, MaxNameLength)) hookEvent.NotificationType = null;
            return hookEvent;
        }

        private static bool IsPlain(string value, int maxLength)
        {
            if (value.Length > maxLength) return false;
            foreach (char c in value)
            {
                if (char.IsControl(c)) return false;
            }
            return true;
        }

        private static string CallKey(Dictionary<string, object> root, HookEvent hookEvent)
        {
            object toolInput;
            if (root == null || hookEvent.ToolName == null || !root.TryGetValue("tool_input", out toolInput)) return null;
            var serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = int.MaxValue;
            serializer.RecursionLimit = SerializerRecursionLimit;
            return (hookEvent.AgentId ?? "") + "\n" + hookEvent.ToolName + "\n" + serializer.Serialize(toolInput);
        }

        private static string ShellCommand(Dictionary<string, object> root, HookEvent hookEvent)
        {
            object command;
            Dictionary<string, object> input = ToolInput(root, hookEvent, ShellTool);
            return input != null && input.TryGetValue("command", out command) ? command as string : null;
        }

        private static bool AwaitsUserReply(Dictionary<string, object> root, HookEvent hookEvent)
        {
            object blocked;
            object ask;
            Dictionary<string, object> input = ToolInput(root, hookEvent, TurnWrapUpTool);
            if (input == null) return false;
            if (input.TryGetValue("blocked", out blocked) && IsTrue(blocked)) return true;
            return input.TryGetValue("ask", out ask) && !string.IsNullOrWhiteSpace(ask as string);
        }

        private static string PromptForm(string prompt, int start)
        {
            Match tag = ServiceTag.Match(prompt, start);
            string form = tag.Success && tag.Length <= MaxServiceTagLength ? tag.Value : PlainPromptForm;
            return start == 0 ? form : ReminderStart + ReminderEnd + form;
        }

        private static int AfterReminders(string prompt)
        {
            int position = 0;
            while (string.CompareOrdinal(prompt, position, ReminderStart, 0, ReminderStart.Length) == 0)
            {
                int end = prompt.IndexOf(ReminderEnd, position, StringComparison.Ordinal);
                if (end < 0) return position;
                position = SkipWhiteSpace(prompt, end + ReminderEnd.Length);
            }
            return position;
        }

        private static int SkipWhiteSpace(string text, int position)
        {
            while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
            return position;
        }

        private static int AutomaticPrefixPosition(string prompt)
        {
            if (StartsWithAutomaticPrefix(prompt, 0)) return 0;
            if (!prompt.StartsWith(ReminderStart, StringComparison.Ordinal)) return -1;
            int end = prompt.IndexOf(ReminderEnd, StringComparison.Ordinal);
            while (end >= 0)
            {
                int position = SkipWhiteSpace(prompt, end + ReminderEnd.Length);
                if (StartsWithAutomaticPrefix(prompt, position)) return position;
                end = prompt.IndexOf(ReminderEnd, position, StringComparison.Ordinal);
            }
            return -1;
        }

        private static bool StartsWithAutomaticPrefix(string prompt, int start)
        {
            foreach (string prefix in AutomaticPromptPrefixes)
            {
                if (string.CompareOrdinal(prompt, start, prefix, 0, prefix.Length) == 0) return true;
            }
            return false;
        }

        private static Dictionary<string, object> ToolInput(Dictionary<string, object> root, HookEvent hookEvent, string toolName)
        {
            object toolInput;
            if (root == null || hookEvent.ToolName != toolName || !root.TryGetValue("tool_input", out toolInput)) return null;
            return toolInput as Dictionary<string, object>;
        }

        private static bool IsTrue(object value)
        {
            if (value is bool) return (bool)value;
            var text = value as string;
            return text != null && string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static Dictionary<string, object> TryDeserialize(string json)
        {
            var serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = int.MaxValue;
            serializer.RecursionLimit = SerializerRecursionLimit;
            try
            {
                return serializer.DeserializeObject(json) as Dictionary<string, object>;
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private static int ListLength(Dictionary<string, object> root, string name)
        {
            object value;
            if (root == null || !root.TryGetValue(name, out value)) return 0;
            var list = value as System.Collections.ICollection;
            return list == null ? 0 : list.Count;
        }

        private static string Field(Dictionary<string, object> root, string json, string name)
        {
            if (root != null)
            {
                object value;
                return root.TryGetValue(name, out value) ? value as string : null;
            }
            Match match = Regex.Match(json, "\"" + name + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!match.Success) return null;
            try
            {
                return Regex.Unescape(match.Groups[1].Value);
            }
            catch (ArgumentException)
            {
                return match.Groups[1].Value;
            }
        }
    }
}
