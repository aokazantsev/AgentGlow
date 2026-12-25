namespace AgentGlow.Sources.Claude
{
    internal sealed class HookEvent
    {
        public string SessionId;
        public string EventName;
        public string NotificationType;
        public string Message;
        public string ToolName;
        public string CallKey;
        public string ShellCommand;
        public string Cwd;
        public string AgentId;
        public int BackgroundTaskCount;
        public bool AwaitsUserReply;
        public bool IsAutomaticWake;
        public string PromptForm;
        public string InterruptReason;
    }
}
