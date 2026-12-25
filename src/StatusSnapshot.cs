using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AgentGlow
{
    internal static class StatusSnapshot
    {
        private const int MaxFiles = 20;
        private const int JournalLines = 300;
        private const string Prefix = "status-";
        private const string Extension = ".json";

        public static readonly string Directory = UserDataPaths.File("snapshots");

        public static string Save(DateTime now, string shown, List<ThreadInfo> threads, StatusHistory history)
        {
            var content = new Dictionary<string, object>();
            content["version"] = AppIdentity.Version;
            content["at"] = now.ToString("yyyy-MM-ddTHH:mm:sszzz");
            content["shown"] = shown;
            content["shownHeld"] = history.HeldSeconds(StatusHistory.ShownKey);
            var entries = new List<object>();
            foreach (ThreadInfo thread in threads)
            {
                var entry = new Dictionary<string, object>();
                entry["thread"] = thread.Key;
                entry["source"] = thread.Source;
                entry["status"] = thread.Status.ToString();
                entry["held"] = history.HeldSeconds(thread.Key);
                entry["state"] = thread.Detail;
                entries.Add(entry);
            }
            content["threads"] = entries;
            content["journal"] = EventJournal.Tail(JournalLines);
            System.IO.Directory.CreateDirectory(Directory);
            string path = Path.Combine(Directory, Prefix + now.ToString("yyyyMMdd-HHmmss") + Extension);
            File.WriteAllText(path, JsonText.Write(content), new UTF8Encoding(false));
            RemoveOld();
            return path;
        }

        private static void RemoveOld()
        {
            string[] files = System.IO.Directory.GetFiles(Directory, Prefix + "*" + Extension);
            Array.Sort(files, StringComparer.Ordinal);
            for (int i = 0; i < files.Length - MaxFiles; i++) File.Delete(files[i]);
        }
    }
}
