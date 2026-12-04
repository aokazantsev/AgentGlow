using System;
using System.Collections.Generic;

namespace AgentGlow.Sources.OpenCode
{
    internal sealed class SessionState
    {
        public string Project;
        public ProcessIdentity Process;
        public GlowStatus WorkStatus;
        public bool TurnOpen;
        public DateTime TurnOpenedUtc;
        public DateTime LastEventUtc;
        public DateTime StatusSinceUtc;
        public DateTime? ErrorUntilUtc;
        public int CrashedProcessId;
        public readonly Dictionary<string, DateTime> RunningChildren = new Dictionary<string, DateTime>();
        public readonly Dictionary<string, PendingAttention> Pending = new Dictionary<string, PendingAttention>();
        public readonly HashSet<string> Retrying = new HashSet<string>();

        public GlowStatus Status
        {
            get
            {
                GlowStatus status = WorkStatus;
                foreach (PendingAttention attention in Pending.Values)
                {
                    if (attention.Status > status) status = attention.Status;
                }
                return status;
            }
        }
    }
}
