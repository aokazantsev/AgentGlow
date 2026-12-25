using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace AgentGlow
{
    internal sealed class EventJournal
    {
        private const long MaxBytes = 8 * 1024 * 1024;
        private const int TailBytes = 256 * 1024;

        public static readonly string FilePath = UserDataPaths.File("events.jsonl");
        private static readonly string PreviousFilePath = UserDataPaths.File("events.old.jsonl");

        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();

        public void Event(DateTimeOffset moment, IAgentSource source, List<ThreadInfo> threads, List<StatusChange> changes)
        {
            var line = new Dictionary<string, object>();
            line["cause"] = source.Id + " " + source.LastEventLabel;
            line["source"] = source.Id;
            if (source.LastThreadKey != null) line["thread"] = source.LastThreadKey;
            if (source.LastEventRecord != null) line["event"] = source.LastEventRecord;
            string state = StateOf(threads, source.LastThreadKey);
            if (state != null) line["state"] = state;
            Append(moment, line, changes);
        }

        public void Tick(string cause, List<StatusChange> changes)
        {
            if (changes.Count > 0) Mark(cause, changes);
        }

        public void Mark(string cause, List<StatusChange> changes)
        {
            var line = new Dictionary<string, object>();
            line["cause"] = cause;
            Append(DateTimeOffset.Now, line, changes);
        }

        public static List<string> Tail(int maxLines)
        {
            var lines = new List<string>();
            try
            {
                using (var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    bool cut = stream.Length > TailBytes;
                    if (cut) stream.Seek(-TailBytes, SeekOrigin.End);
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        if (cut) reader.ReadLine();
                        string line;
                        while ((line = reader.ReadLine()) != null) lines.Add(line);
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            if (lines.Count > maxLines) lines.RemoveRange(0, lines.Count - maxLines);
            return lines;
        }

        private void Append(DateTimeOffset moment, Dictionary<string, object> line, List<StatusChange> changes)
        {
            line["at"] = moment.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
            var threads = new List<object>();
            foreach (StatusChange change in changes)
            {
                var entry = new Dictionary<string, object>();
                entry["from"] = change.From;
                entry["to"] = change.To;
                entry["held"] = change.HeldSeconds;
                if (change.Key == StatusHistory.ShownKey)
                {
                    line["shown"] = entry;
                    continue;
                }
                entry["thread"] = change.Key;
                threads.Add(entry);
            }
            if (threads.Count > 0) line["changes"] = threads;
            AppLog.AppendTo(FilePath, PreviousFilePath, MaxBytes, serializer.Serialize(line));
        }

        private static string StateOf(List<ThreadInfo> threads, string key)
        {
            foreach (ThreadInfo thread in threads)
            {
                if (thread.Key == key) return thread.Detail;
            }
            return null;
        }
    }
}
