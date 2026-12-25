using System;
using System.Collections.Generic;
using System.Text;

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

        public string Detail
        {
            get
            {
                var detail = new StringBuilder("work=" + WorkStatus);
                if (TurnOpen) detail.Append(" turn");
                if (RunningChildren.Count > 0) detail.Append(" children=").Append(RunningChildren.Count);
                if (Retrying.Count > 0) detail.Append(" retrying=").Append(Retrying.Count);
                if (CrashedProcessId != 0) detail.Append(" crashed");
                foreach (PendingAttention attention in Pending.Values)
                {
                    detail.Append(attention.Status == GlowStatus.Permission ? " permission" : " question");
                }
                return detail.ToString();
            }
        }
    }
}
