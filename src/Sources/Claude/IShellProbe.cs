using System.Collections.Generic;

namespace AgentGlow.Sources.Claude
{
    internal interface IShellProbe
    {
        List<ProcessIdentity> ShellChildren(int processId);
        string CommandLine(int processId);
    }
}
