using System.Collections.Generic;

namespace AgentGlow.Sources.Claude
{
    internal sealed class ProcessShellProbe : IShellProbe
    {
        public List<ProcessIdentity> ShellChildren(int processId)
        {
            return ProcessTree.ShellChildren(processId);
        }

        public string CommandLine(int processId)
        {
            return ProcessCommandLine.TryRead(processId);
        }
    }
}
