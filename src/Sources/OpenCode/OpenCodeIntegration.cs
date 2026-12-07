using System.IO;

namespace AgentGlow.Sources.OpenCode
{
    internal sealed class OpenCodeIntegration : IIntegration
    {
        public string OptionText
        {
            get { return "OpenCode: подключить плагин"; }
        }

        public string OptionHint
        {
            get { return "Файл плагина кладётся в ~\\.config\\opencode\\plugins\\agentglow, настройки OpenCode не меняются. Плагин пересылает только состояние сессий. После установки перезапусти OpenCode."; }
        }

        public string Location
        {
            get
            {
                try
                {
                    return OpenCodePlugin.PluginPath;
                }
                catch (IOException error)
                {
                    return error.Message;
                }
            }
        }

        public bool IsInstalled(int port)
        {
            return OpenCodePlugin.IsInstalled(port);
        }

        public void Install(int port)
        {
            OpenCodePlugin.Install(port);
        }

        public bool Uninstall()
        {
            return OpenCodePlugin.Uninstall();
        }
    }
}
