using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace AgentGlow.Sources.Claude
{
    internal static class HookEventRecord
    {
        private const int CallAliasBytes = 5;
        private const int MaxBackgroundTasks = 99;
        private static readonly string Salt = Guid.NewGuid().ToString("N");

        public static Dictionary<string, object> Of(HookEvent hookEvent)
        {
            var record = new Dictionary<string, object>();
            record["session_id"] = ClaudeSource.ShortId(hookEvent.SessionId);
            record["hook_event_name"] = hookEvent.EventName;
            if (hookEvent.AgentId != null) record["agent_id"] = ClaudeSource.ShortId(hookEvent.AgentId);
            if (hookEvent.EventName == "Notification") record["notification_type"] = SessionTracker.NotificationType(hookEvent);
            if (hookEvent.ToolName != null) record["tool_name"] = hookEvent.ToolName;
            if (hookEvent.CallKey != null) record["tool_input"] = ToolInput(hookEvent);
            if (hookEvent.BackgroundTaskCount > 0) record["background_tasks"] = new int[Math.Min(hookEvent.BackgroundTaskCount, MaxBackgroundTasks)];
            if (hookEvent.InterruptReason != null) record["reason"] = hookEvent.InterruptReason;
            if (hookEvent.PromptForm != null) record["prompt"] = hookEvent.PromptForm;
            return record;
        }

        private static Dictionary<string, object> ToolInput(HookEvent hookEvent)
        {
            var input = new Dictionary<string, object>();
            input[hookEvent.ShellCommand == null ? "call" : "command"] = Alias(hookEvent.CallKey);
            if (hookEvent.AwaitsUserReply) input["blocked"] = true;
            return input;
        }

        private static string Alias(string callKey)
        {
            using (SHA256 hash = SHA256.Create())
            {
                byte[] digest = hash.ComputeHash(Encoding.UTF8.GetBytes(Salt + callKey));
                return BitConverter.ToString(digest, 0, CallAliasBytes).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
