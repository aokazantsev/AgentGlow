using System;
using System.Collections.Generic;

namespace AgentGlow.Sources.Claude
{
    internal sealed class SessionTracker
    {
        private const string AskUserQuestionTool = "AskUserQuestion";
        private const string MainThread = "";
        private const int MaxSessions = 200;
        private static readonly char[] PathSeparators = { '\\', '/' };
        private const string PermissionCandidatesKey = "\0permission";
        private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);
        private static readonly TimeSpan DoneIdleAfter = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan PermissionDialogDelay = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan OtherActorsWindow = TimeSpan.FromMinutes(5);

        private readonly Dictionary<string, SessionState> sessions = new Dictionary<string, SessionState>();
        private readonly IShellProbe shellProbe;

        public SessionTracker(IShellProbe shellProbe)
        {
            this.shellProbe = shellProbe;
        }

        public GlowStatus TopStatus
        {
            get
            {
                GlowStatus top = GlowStatus.Idle;
                foreach (SessionState session in sessions.Values)
                {
                    if (session.Status > top) top = session.Status;
                }
                return top;
            }
        }

        public DateTime LatestEventUtc
        {
            get
            {
                DateTime latest = DateTime.MinValue;
                foreach (SessionState session in sessions.Values)
                {
                    if (session.LastEventUtc > latest) latest = session.LastEventUtc;
                }
                return latest;
            }
        }

        public string StatusOf(string sessionId)
        {
            SessionState session;
            return sessions.TryGetValue(sessionId, out session) ? session.Status.ToString() : "removed";
        }


        public List<KeyValuePair<string, SessionState>> Snapshot()
        {
            return new List<KeyValuePair<string, SessionState>>(sessions);
        }

        public void Restore(List<KeyValuePair<string, SessionState>> saved)
        {
            foreach (KeyValuePair<string, SessionState> pair in saved)
            {
                sessions[pair.Key] = pair.Value;
            }
        }

        public void Clear()
        {
            sessions.Clear();
        }

        public bool Apply(HookEvent hookEvent, ProcessIdentity process, DateTime nowUtc)
        {
            if (hookEvent.EventName == "SessionEnd") return sessions.Remove(hookEvent.SessionId);
            bool created = !sessions.ContainsKey(hookEvent.SessionId);
            SessionState session = GetOrCreate(hookEvent.SessionId, nowUtc);
            session.LastEventUtc = nowUtc;
            if (!string.IsNullOrEmpty(hookEvent.Cwd)) session.Project = ProjectName(hookEvent.Cwd);
            if (process != null) session.Process = process;
            if (hookEvent.EventName == "Stop") session.BackgroundTaskCount = hookEvent.BackgroundTaskCount;
            if (hookEvent.EventName == "Stop" || hookEvent.EventName == "Interrupt") session.BackgroundTaskCountIsStale = hookEvent.EventName == "Interrupt";
            string before = Signature(session);
            ApplyAttention(session, hookEvent, nowUtc);
            TrackActivity(session, hookEvent);
            GlowStatus next = hookEvent.EventName == "Interrupt" ? InterruptedWorkStatus(session) : NextWorkStatus(session.WorkStatus, hookEvent);
            if (next != session.WorkStatus)
            {
                session.WorkStatus = next;
                session.StatusSinceUtc = nowUtc;
            }
            return created || Signature(session) != before;
        }

        private static void ApplyAttention(SessionState session, HookEvent hookEvent, DateTime nowUtc)
        {
            string actor = AttentionActor(session, hookEvent);
            if (hookEvent.EventName != "Notification")
            {
                if (actor == MainThread) ForgetAgentQuestions(session);
                MarkOthersActive(session, actor);
                session.ActorSeenUtc[actor] = nowUtc;
            }
            switch (hookEvent.EventName)
            {
                case "StopFailure":
                    session.AwaitsReply = false;
                    ClearAttention(session);
                    break;
                case "UserPromptSubmit":
                    if (!hookEvent.IsAutomaticWake) session.AwaitsReply = false;
                    ForgetActor(session, MainThread);
                    break;
                case "Stop":
                    if (hookEvent.BackgroundTaskCount > 0) ForgetActor(session, MainThread);
                    else ClearAttention(session);
                    if (session.AwaitsReply) AskForReply(session, nowUtc);
                    break;
                case "Interrupt":
                    ClearAttention(session);
                    if (session.AwaitsReply) AskForReply(session, nowUtc);
                    break;
                case "PermissionRequest":
                    if (hookEvent.CallKey != null && hookEvent.ToolName != AskUserQuestionTool) session.OpenPermissionRequests[hookEvent.CallKey] = new PermissionRequestRecord(actor, nowUtc, CommandFingerprint.OfCommand(hookEvent.ShellCommand));
                    break;
                case "PostToolUse":
                case "PostToolUseFailure":
                case "PermissionDenied":
                    session.Pending.Remove(actor);
                    if (hookEvent.CallKey != null) ResolveCall(session, hookEvent.CallKey);
                    if (hookEvent.ToolName == HookEventParser.TurnWrapUpTool && actor == MainThread && hookEvent.EventName == "PostToolUse")
                    {
                        session.AwaitsReply = hookEvent.AwaitsUserReply;
                        if (session.AwaitsReply) AskForReply(session, nowUtc);
                    }
                    break;
                case "PreToolUse":
                    if (hookEvent.ToolName == AskUserQuestionTool) session.Pending[actor] = new PendingAttention(GlowStatus.Question, nowUtc);
                    break;
                case "Notification":
                    GlowStatus attention = NotificationAttention(hookEvent);
                    if (attention == GlowStatus.Permission && hookEvent.AgentId == null && session.OpenPermissionRequests.Count > 0)
                    {
                        AddPermissionCandidates(session, nowUtc);
                    }
                    else if (attention != GlowStatus.Idle && !AsksQuestion(session, actor))
                    {
                        var pending = new PendingAttention(attention, nowUtc);
                        pending.OthersActive = OthersSeenRecently(session, new[] { actor }, nowUtc);
                        session.Pending[actor] = pending;
                    }
                    break;
            }
        }

        public static void AskForReply(SessionState session, DateTime nowUtc)
        {
            session.Pending[MainThread] = new PendingAttention(GlowStatus.Question, nowUtc);
        }

        public static bool ShowsReplyQuestion(SessionState session)
        {
            PendingAttention pending;
            return session.Pending.TryGetValue(MainThread, out pending) && pending.Status == GlowStatus.Question;
        }

        private static bool AsksQuestion(SessionState session, string actor)
        {
            PendingAttention pending;
            return session.Pending.TryGetValue(actor, out pending) && pending.Status == GlowStatus.Question;
        }

        private static void AddPermissionCandidates(SessionState session, DateTime nowUtc)
        {
            PendingAttention existing;
            var candidates = RecentPermissionRequests(session, nowUtc);
            if (session.Pending.TryGetValue(PermissionCandidatesKey, out existing))
            {
                foreach (KeyValuePair<string, string> pair in existing.CallActors)
                {
                    candidates[pair.Key] = pair.Value;
                }
            }
            var permission = new PendingAttention(GlowStatus.Permission, nowUtc, candidates);
            permission.OthersActive = new HashSet<string>(candidates.Values).Count > 1
                || (existing != null && existing.OthersActive)
                || OthersSeenRecently(session, candidates.Values, nowUtc);
            if (existing == null) session.UnknownShell = null;
            session.Pending[PermissionCandidatesKey] = permission;
        }

        private static bool OthersSeenRecently(SessionState session, IEnumerable<string> actors, DateTime nowUtc)
        {
            var own = new HashSet<string>(actors);
            bool seen = false;
            foreach (KeyValuePair<string, DateTime> pair in new List<KeyValuePair<string, DateTime>>(session.ActorSeenUtc))
            {
                if (nowUtc - pair.Value > OtherActorsWindow) session.ActorSeenUtc.Remove(pair.Key);
                else if (!own.Contains(pair.Key)) seen = true;
            }
            return seen;
        }

        private static Dictionary<string, string> RecentPermissionRequests(SessionState session, DateTime nowUtc)
        {
            var all = new Dictionary<string, string>();
            var recent = new Dictionary<string, string>();
            foreach (KeyValuePair<string, PermissionRequestRecord> pair in session.OpenPermissionRequests)
            {
                all[pair.Key] = pair.Value.Actor;
                if (nowUtc - pair.Value.SinceUtc <= PermissionDialogDelay) recent[pair.Key] = pair.Value.Actor;
            }
            return recent.Count > 0 ? recent : all;
        }

        private static void ResolveCall(SessionState session, string callKey)
        {
            session.OpenPermissionRequests.Remove(callKey);
            PendingAttention candidates;
            if (!session.Pending.TryGetValue(PermissionCandidatesKey, out candidates)) return;
            candidates.CallActors.Remove(callKey);
            if (candidates.CallActors.Count == 0) session.Pending.Remove(PermissionCandidatesKey);
        }

        private static void ForgetActor(SessionState session, string actor)
        {
            session.Pending.Remove(actor);
            var resolved = new List<string>();
            foreach (KeyValuePair<string, PermissionRequestRecord> pair in session.OpenPermissionRequests)
            {
                if (pair.Value.Actor == actor) resolved.Add(pair.Key);
            }
            foreach (string callKey in resolved)
            {
                ResolveCall(session, callKey);
            }
        }

        private static void ForgetAgentQuestions(SessionState session)
        {
            var unseen = new List<string>();
            foreach (KeyValuePair<string, PendingAttention> pair in session.Pending)
            {
                if (pair.Key != MainThread && pair.Value.Status == GlowStatus.Question) unseen.Add(pair.Key);
            }
            foreach (string actor in unseen)
            {
                session.Pending.Remove(actor);
            }
        }

        private static void ClearAttention(SessionState session)
        {
            session.Pending.Clear();
            session.OpenPermissionRequests.Clear();
        }

        private static void MarkOthersActive(SessionState session, string actor)
        {
            foreach (KeyValuePair<string, PendingAttention> pair in session.Pending)
            {
                if (!pair.Value.BelongsTo(pair.Key, actor)) pair.Value.OthersActive = true;
            }
        }

        private static string AttentionActor(SessionState session, HookEvent hookEvent)
        {
            if (hookEvent.AgentId != null) return hookEvent.AgentId;
            bool fromBackgroundAgent = hookEvent.EventName == "Notification"
                && session.WaitsForBackgroundTasks
                && session.LastAgentId != null;
            return fromBackgroundAgent ? session.LastAgentId : MainThread;
        }

        private static void TrackActivity(SessionState session, HookEvent hookEvent)
        {
            if (hookEvent.AgentId != null) session.LastAgentId = hookEvent.AgentId;
            else if (hookEvent.EventName == "Stop") session.WaitsForBackgroundTasks = hookEvent.BackgroundTaskCount > 0;
            else if (hookEvent.EventName != "Notification") session.WaitsForBackgroundTasks = false;
        }

        private static string Signature(SessionState session)
        {
            return session.WorkStatus + "|" + session.Status + "|" + session.Pending.Count;
        }

        public bool HasTrackedProcesses
        {
            get
            {
                foreach (SessionState session in sessions.Values)
                {
                    if (session.Process != null) return true;
                }
                return false;
            }
        }

        public bool HasPendingPermissions
        {
            get
            {
                foreach (SessionState session in sessions.Values)
                {
                    if (session.Process != null && HasPendingPermission(session)) return true;
                }
                return false;
            }
        }

        public bool PromoteApprovedPermissions(DateTime nowUtc)
        {
            bool changed = false;
            foreach (SessionState session in sessions.Values)
            {
                if (session.Process == null || !HasPendingPermission(session)) continue;
                List<ProcessIdentity> shells = shellProbe.ShellChildren(session.Process.ProcessId);
                if (shells.Count == 0) continue;
                bool approved = ResolveStartedCommands(session, shells, nowUtc);
                if (PromoteByNewShell(session, shells)) approved = true;
                if (!approved) continue;
                if (session.WorkStatus != GlowStatus.Error) session.WorkStatus = GlowStatus.Working;
                session.StatusSinceUtc = nowUtc;
                changed = true;
            }
            return changed;
        }

        private bool ResolveStartedCommands(SessionState session, List<ProcessIdentity> shells, DateTime nowUtc)
        {
            PendingAttention candidates;
            if (!session.Pending.TryGetValue(PermissionCandidatesKey, out candidates)) return false;
            var commandLines = new Dictionary<int, string>();
            var started = new List<string>();
            foreach (string callKey in candidates.CallActors.Keys)
            {
                PermissionRequestRecord record;
                if (!session.OpenPermissionRequests.TryGetValue(callKey, out record) || record.CommandFingerprint == null) continue;
                if (AnyShellRuns(shells, record, commandLines)) started.Add(callKey);
            }
            if (started.Count > 0) session.UnknownShell = null;
            else if (session.UnknownShell == null) session.UnknownShell = UnknownShell(candidates, shells, commandLines, nowUtc);
            foreach (string callKey in started)
            {
                ResolveCall(session, callKey);
            }
            return started.Count > 0;
        }

        private static string UnknownShell(PendingAttention candidates, List<ProcessIdentity> shells, Dictionary<int, string> commandLines, DateTime nowUtc)
        {
            foreach (ProcessIdentity shell in shells)
            {
                string commandLine;
                if (shell.StartTimeUtc <= candidates.SinceUtc || !commandLines.TryGetValue(shell.ProcessId, out commandLine)) continue;
                if (CommandFingerprint.HasCommand(commandLine)) continue;
                return (commandLine == null ? "unreadable" : "unmarked") + "+" + (int)(nowUtc - candidates.SinceUtc).TotalSeconds + "s";
            }
            return null;
        }

        private bool AnyShellRuns(List<ProcessIdentity> shells, PermissionRequestRecord record, Dictionary<int, string> commandLines)
        {
            foreach (ProcessIdentity shell in shells)
            {
                if (shell.StartTimeUtc <= record.SinceUtc) continue;
                string commandLine;
                if (!commandLines.TryGetValue(shell.ProcessId, out commandLine))
                {
                    commandLine = shellProbe.CommandLine(shell.ProcessId);
                    commandLines[shell.ProcessId] = commandLine;
                }
                if (CommandFingerprint.ShellRuns(commandLine, record.CommandFingerprint)) return true;
            }
            return false;
        }

        private static bool PromoteByNewShell(SessionState session, List<ProcessIdentity> shells)
        {
            var approved = new List<string>();
            foreach (KeyValuePair<string, PendingAttention> pair in session.Pending)
            {
                if (pair.Value.Status != GlowStatus.Permission || pair.Value.OthersActive || AwaitsKnownCommands(session, pair.Value)) continue;
                if (AnyStartedAfter(shells, pair.Value.SinceUtc)) approved.Add(pair.Key);
            }
            foreach (string key in approved)
            {
                session.Pending.Remove(key);
            }
            return approved.Count > 0;
        }

        private static bool AwaitsKnownCommands(SessionState session, PendingAttention attention)
        {
            if (attention.CallActors == null) return false;
            foreach (string callKey in attention.CallActors.Keys)
            {
                PermissionRequestRecord record;
                if (!session.OpenPermissionRequests.TryGetValue(callKey, out record) || record.CommandFingerprint == null) return false;
            }
            return true;
        }

        private static bool AnyStartedAfter(List<ProcessIdentity> shells, DateTime sinceUtc)
        {
            foreach (ProcessIdentity shell in shells)
            {
                if (shell.StartTimeUtc > sinceUtc) return true;
            }
            return false;
        }

        private static bool HasPendingPermission(SessionState session)
        {
            foreach (PendingAttention attention in session.Pending.Values)
            {
                if (attention.Status == GlowStatus.Permission) return true;
            }
            return false;
        }

        public bool RemoveEndedProcesses()
        {
            var ended = new List<string>();
            foreach (KeyValuePair<string, SessionState> pair in sessions)
            {
                if (pair.Value.Process != null && !pair.Value.Process.IsAlive()) ended.Add(pair.Key);
            }
            foreach (string id in ended)
            {
                sessions.Remove(id);
            }
            return ended.Count > 0;
        }

        public bool Expire(DateTime nowUtc, int workingTimeoutMinutes, int doneTimeoutMinutes)
        {
            bool changed = false;
            var expired = new List<string>();
            foreach (KeyValuePair<string, SessionState> pair in sessions)
            {
                SessionState session = pair.Value;
                if (nowUtc - session.LastEventUtc > SessionLifetime)
                {
                    expired.Add(pair.Key);
                    continue;
                }
                bool workingStale = session.WorkStatus == GlowStatus.Working
                    && (session.BackgroundTaskCount == 0 || session.BackgroundTaskCountIsStale)
                    && session.Pending.Count == 0
                    && IsOlder(session.LastEventUtc, nowUtc, workingTimeoutMinutes);
                bool doneStale = (session.WorkStatus == GlowStatus.Done || session.WorkStatus == GlowStatus.DoneIdle)
                    && IsOlder(session.StatusSinceUtc, nowUtc, doneTimeoutMinutes);
                if (doneStale && session.AwaitsReply)
                {
                    session.AwaitsReply = false;
                    session.Pending.Remove(MainThread);
                }
                if (workingStale || doneStale)
                {
                    session.WorkStatus = GlowStatus.Idle;
                    session.StatusSinceUtc = nowUtc;
                    changed = true;
                }
                else if (session.WorkStatus == GlowStatus.Done && nowUtc - session.StatusSinceUtc >= DoneIdleAfter)
                {
                    session.WorkStatus = GlowStatus.DoneIdle;
                    changed = true;
                }
            }
            foreach (string id in expired)
            {
                sessions.Remove(id);
            }
            return changed || expired.Count > 0;
        }

        private static GlowStatus InterruptedWorkStatus(SessionState session)
        {
            return session.WorkStatus == GlowStatus.Working && session.BackgroundTaskCount == 0 ? GlowStatus.Done : session.WorkStatus;
        }

        private static GlowStatus NextWorkStatus(GlowStatus current, HookEvent hookEvent)
        {
            switch (hookEvent.EventName)
            {
                case "UserPromptSubmit":
                    return GlowStatus.Working;
                case "PostToolUse":
                case "PostToolUseFailure":
                case "PermissionDenied":
                case "PermissionRequest":
                case "PreToolUse":
                    return current == GlowStatus.Error ? current : GlowStatus.Working;
                case "Stop":
                    if (current == GlowStatus.Error) return current;
                    return hookEvent.BackgroundTaskCount > 0 ? GlowStatus.Working : GlowStatus.Done;
                case "StopFailure":
                    return GlowStatus.Error;
                case "Notification":
                    bool idle = NotificationType(hookEvent) == "idle_prompt";
                    return idle && current == GlowStatus.Done ? GlowStatus.DoneIdle : current;
                default:
                    return current;
            }
        }

        private static GlowStatus NotificationAttention(HookEvent hookEvent)
        {
            string type = NotificationType(hookEvent);
            if (type == "permission_prompt") return GlowStatus.Permission;
            return type == "elicitation_dialog" ? GlowStatus.Question : GlowStatus.Idle;
        }

        public static string NotificationType(HookEvent hookEvent)
        {
            return hookEvent.NotificationType ?? GuessNotificationType(hookEvent.Message);
        }

        private static string GuessNotificationType(string message)
        {
            if (string.IsNullOrEmpty(message)) return null;
            if (message.IndexOf("permission", StringComparison.OrdinalIgnoreCase) >= 0) return "permission_prompt";
            if (message.IndexOf("waiting for your input", StringComparison.OrdinalIgnoreCase) >= 0) return "idle_prompt";
            return null;
        }

        private SessionState GetOrCreate(string sessionId, DateTime nowUtc)
        {
            SessionState session;
            if (sessions.TryGetValue(sessionId, out session)) return session;
            RemoveOldestIfFull();
            session = new SessionState();
            session.WorkStatus = GlowStatus.Idle;
            session.StatusSinceUtc = nowUtc;
            session.Project = "?";
            sessions[sessionId] = session;
            return session;
        }

        private void RemoveOldestIfFull()
        {
            if (sessions.Count < MaxSessions) return;
            string oldestKey = null;
            DateTime oldest = DateTime.MaxValue;
            foreach (KeyValuePair<string, SessionState> pair in sessions)
            {
                if (pair.Value.LastEventUtc < oldest)
                {
                    oldest = pair.Value.LastEventUtc;
                    oldestKey = pair.Key;
                }
            }
            if (oldestKey != null) sessions.Remove(oldestKey);
        }

        private static bool IsOlder(DateTime sinceUtc, DateTime nowUtc, int minutes)
        {
            return minutes > 0 && nowUtc - sinceUtc >= TimeSpan.FromMinutes(minutes);
        }

        private static string ProjectName(string cwd)
        {
            string trimmed = cwd.TrimEnd('\\', '/');
            string name = trimmed.Substring(trimmed.LastIndexOfAny(PathSeparators) + 1);
            return string.IsNullOrEmpty(name) ? trimmed : name;
        }
    }
}
