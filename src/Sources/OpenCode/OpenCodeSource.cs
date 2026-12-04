using System;
using System.Collections.Generic;

namespace AgentGlow.Sources.OpenCode
{
    internal sealed class OpenCodeSource : IAgentSource
    {
        private const string LogPrefix = "opencode: ";

        private readonly SessionTracker tracker = new SessionTracker();
        private readonly IIntegration integration = new OpenCodeIntegration();
        private readonly ServerProcessWatch servers = new ServerProcessWatch();
        private string lastEventLabel = "";

        public string Id
        {
            get { return "opencode"; }
        }

        public string DisplayName
        {
            get { return "OpenCode"; }
        }

        public string Route
        {
            get { return "/opencode"; }
        }

        public bool RequiresMarker
        {
            get { return true; }
        }

        public int MaxBodyBytes
        {
            get { return 64 * 1024; }
        }

        public IIntegration Integration
        {
            get { return integration; }
        }

        public DateTime LatestEventUtc
        {
            get { return tracker.LatestEventUtc; }
        }

        public string LastEventLabel
        {
            get { return lastEventLabel; }
        }

        public string LastTurnKey
        {
            get { return null; }
        }

        public int LivenessIntervalMs
        {
            get { return SourceSet.DefaultLivenessIntervalMs; }
        }

        public bool NeedsLivenessTimer
        {
            get { return tracker.HasTrackedProcesses || servers.Count > 0; }
        }

        public void OnReceive(EventRequest request)
        {
        }

        public bool Handle(EventRequest request, DateTime nowUtc)
        {
            GlowEvent glowEvent = GlowEventParser.Parse(request.Body);
            lastEventLabel = "unparsed";
            if (glowEvent == null)
            {
                AppLog.Append(LogPrefix + "unparsed event, " + request.Body.Length + " chars");
                return false;
            }
            lastEventLabel = Label(glowEvent);
            servers.Watch(glowEvent.ProcessId);
            if (glowEvent.Kind == GlowEventKinds.Hello)
            {
                bool forgotten = tracker.ForgetCrashedExcept(glowEvent.ProcessId);
                bool closed = tracker.CloseOpenTurns(glowEvent.ProcessId, nowUtc);
                if (forgotten || closed) AppLog.Append(LogPrefix + "server restarted"
                    + (forgotten ? ", crash errors cleared" : "") + (closed ? ", stale turns cleared" : "")
                    + " -> " + tracker.TopStatus);
                AppLog.Append(LogPrefix + "plugin connected, pid=" + glowEvent.ProcessId + ", plugin version=" + glowEvent.PluginVersion
                    + ", project=" + ProjectOf(glowEvent.Directory)
                    + (glowEvent.PluginVersion < OpenCodePlugin.CurrentVersion ? " (outdated)" : ""));
                if (forgotten || closed) Save();
                return forgotten || closed;
            }
            bool changed = tracker.Apply(glowEvent, nowUtc);
            AppLog.Append(LogPrefix + glowEvent.Kind
                + " session=" + ShortId(glowEvent.SessionId ?? "-")
                + (glowEvent.ParentId == null ? "" : " parent=" + ShortId(glowEvent.ParentId))
                + " pid=" + glowEvent.ProcessId
                + (glowEvent.RequestId == null ? "" : " request=" + ShortId(glowEvent.RequestId))
                + (glowEvent.ErrorName == null ? "" : " error=" + glowEvent.ErrorName)
                + " session:" + tracker.StatusOf(glowEvent.SessionId ?? "")
                + " -> " + tracker.TopStatus);
            Save();
            return changed;
        }

        public List<ThreadInfo> Threads()
        {
            var threads = new List<ThreadInfo>();
            foreach (KeyValuePair<string, SessionState> pair in tracker.Snapshot())
            {
                var thread = new ThreadInfo();
                thread.Source = DisplayName;
                thread.Project = pair.Value.Project;
                thread.IdTail = Tail(pair.Key);
                thread.Key = "opencode/" + ShortId(pair.Key);
                thread.Status = pair.Value.Status;
                threads.Add(thread);
            }
            return threads;
        }

        public bool CheckLiveness(DateTime nowUtc)
        {
            bool changed = false;
            foreach (KeyValuePair<int, int> exited in servers.TakeExited())
            {
                string code = "0x" + exited.Value.ToString("X8");
                if (ServerProcessWatch.IsCrash(exited.Value))
                {
                    int affected = tracker.MarkCrashed(exited.Key, "сервер OpenCode упал", nowUtc);
                    AppLog.Append(LogPrefix + "server pid=" + exited.Key + " crashed, exit code " + code + ", threads marked as error: " + affected + " -> " + tracker.TopStatus);
                }
                else
                {
                    tracker.RemoveProcess(exited.Key);
                    AppLog.Append(LogPrefix + "server pid=" + exited.Key + " exited, exit code " + code + " -> " + tracker.TopStatus);
                }
                changed = true;
            }
            if (tracker.RemoveEndedProcesses())
            {
                AppLog.Append(LogPrefix + "process ended -> " + tracker.TopStatus);
                changed = true;
            }
            if (changed) Save();
            return changed;
        }

        public bool Housekeep(DateTime nowUtc, AppSettings settings)
        {
            bool changed = tracker.Expire(nowUtc, settings.WorkingTimeoutMinutes, settings.DoneTimeoutMinutes);
            if (changed)
            {
                AppLog.Append(LogPrefix + "timeouts -> " + tracker.TopStatus);
                Save();
            }
            return changed;
        }

        public void Clear()
        {
            tracker.Clear();
            servers.Dispose();
        }

        public void Load()
        {
            tracker.Restore(SessionStore.Load());
        }

        public void Save()
        {
            SessionStore.Save(tracker.Snapshot());
        }

        private static string Label(GlowEvent glowEvent)
        {
            return glowEvent.Kind
                + (glowEvent.ErrorName == null ? "" : " " + glowEvent.ErrorName)
                + (glowEvent.RequestId == null ? "" : " " + glowEvent.RequestId);
        }

        private static string ProjectOf(string directory)
        {
            if (directory == null) return "?";
            string trimmed = directory.TrimEnd('\\', '/');
            int separator = trimmed.LastIndexOfAny(new[] { '\\', '/' });
            return separator >= 0 ? trimmed.Substring(separator + 1) : trimmed;
        }

        private static string ShortId(string value)
        {
            return value.Length > 8 ? value.Substring(value.Length - 8) : value;
        }

        private static string Tail(string value)
        {
            return value.Length > 4 ? value.Substring(value.Length - 4) : value;
        }
    }
}
