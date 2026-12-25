using System;
using System.Collections.Generic;
using System.Text;

namespace AgentGlow.Sources.Claude
{
    internal sealed class SessionState
    {
        public string Project;
        public ProcessIdentity Process;
        public GlowStatus WorkStatus;
        public DateTime LastEventUtc;
        public DateTime StatusSinceUtc;
        public int BackgroundTaskCount;
        public bool BackgroundTaskCountIsStale;
        public bool WaitsForBackgroundTasks;
        public bool AwaitsReply;
        public string LastAgentId;
        public string UnknownShell;
        public readonly Dictionary<string, PendingAttention> Pending = new Dictionary<string, PendingAttention>();
        public readonly Dictionary<string, PermissionRequestRecord> OpenPermissionRequests = new Dictionary<string, PermissionRequestRecord>();
        public readonly Dictionary<string, DateTime> ActorSeenUtc = new Dictionary<string, DateTime>();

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
                if (AwaitsReply) detail.Append(" reply");
                if (BackgroundTaskCount > 0) detail.Append(" bg=").Append(BackgroundTaskCount);
                if (OpenPermissionRequests.Count > 0) detail.Append(" requests=").Append(OpenPermissionRequests.Count);
                foreach (PendingAttention attention in Pending.Values)
                {
                    detail.Append(attention.Status == GlowStatus.Permission ? " permission" : " question");
                    if (attention.CallActors != null) detail.Append('=').Append(attention.CallActors.Count);
                    if (attention.OthersActive) detail.Append("+others");
                }
                if (UnknownShell != null) detail.Append(" shell=").Append(UnknownShell);
                return detail.ToString();
            }
        }
    }
}
