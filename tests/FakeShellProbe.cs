using System;
using System.Collections.Generic;
using AgentGlow.Sources.Claude;

namespace AgentGlow
{
    internal sealed class FakeShellProbe : IShellProbe
    {
        private readonly List<ProcessIdentity> shells = new List<ProcessIdentity>();
        private readonly Dictionary<int, string> commandLines = new Dictionary<int, string>();

        public void Start(string commandLine, DateTime nowUtc)
        {
            int processId = shells.Count + 1;
            shells.Add(new ProcessIdentity(processId, nowUtc));
            commandLines[processId] = commandLine;
        }

        public List<ProcessIdentity> ShellChildren(int processId)
        {
            return shells;
        }

        public string CommandLine(int processId)
        {
            return commandLines[processId];
        }
    }
}
