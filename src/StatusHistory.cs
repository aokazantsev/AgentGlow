using System;
using System.Collections.Generic;
using System.Globalization;

namespace AgentGlow
{
    internal sealed class StatusHistory
    {
        private const long MaxBytes = 4 * 1024 * 1024;
        private const string Absent = "none";
        private const string Removed = "gone";
        public const string ShownKey = "";

        private static readonly string FilePath = UserDataPaths.File("status-history.txt");
        private static readonly string PreviousFilePath = UserDataPaths.File("status-history.old.txt");

        private readonly Dictionary<string, GlowStatus> threads = new Dictionary<string, GlowStatus>();
        private readonly Dictionary<string, DateTimeOffset> since = new Dictionary<string, DateTimeOffset>();
        private string shown = Absent;

        public DateTimeOffset? Stamp;
        private DateTimeOffset lastWritten = DateTimeOffset.MinValue;

        public List<StatusChange> Record(List<ThreadInfo> current, string currentShown, string cause)
        {
            var changes = new List<StatusChange>();
            var seen = new HashSet<string>();
            foreach (ThreadInfo thread in current)
            {
                if (string.IsNullOrEmpty(thread.Key) || !seen.Add(thread.Key)) continue;
                GlowStatus previous;
                bool known = threads.TryGetValue(thread.Key, out previous);
                if (known && previous == thread.Status) continue;
                threads[thread.Key] = thread.Status;
                changes.Add(Change("thread", thread.Key, known ? previous.ToString() : Absent, thread.Status.ToString(), cause));
            }
            foreach (string key in new List<string>(threads.Keys))
            {
                if (seen.Contains(key)) continue;
                changes.Add(Change("thread", key, threads[key].ToString(), Removed, cause));
                threads.Remove(key);
                since.Remove(key);
            }
            if (currentShown == shown) return changes;
            changes.Add(Change("shown", ShownKey, shown, currentShown, cause));
            shown = currentShown;
            return changes;
        }

        public double HeldSeconds(string key)
        {
            DateTimeOffset started;
            return since.TryGetValue(key, out started) ? Seconds(started, Stamp ?? DateTimeOffset.Now) : 0;
        }

        private StatusChange Change(string kind, string key, string from, string to, string cause)
        {
            double held = HeldSeconds(key);
            since[key] = Write(kind, key, from, to, cause);
            return new StatusChange(key, from, to, held);
        }

        private static double Seconds(DateTimeOffset started, DateTimeOffset ended)
        {
            return Math.Max(0, Math.Round((ended - started).TotalSeconds, 1));
        }

        public void Event(string key, string cause)
        {
            Write("event", key, "", "", cause);
        }

        public void Mark(string text)
        {
            Write("mark", "", "", "", text);
        }

        private DateTimeOffset Write(string kind, string key, string from, string to, string cause)
        {
            DateTimeOffset moment = Stamp ?? DateTimeOffset.Now;
            if (moment < lastWritten) moment = lastWritten;
            lastWritten = moment;
            AppLog.AppendTo(FilePath, PreviousFilePath, MaxBytes,
                moment.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture) + "\t" + kind + "\t" + key + "\t" + from + "\t" + to + "\t" + cause);
            return moment;
        }
    }
}
