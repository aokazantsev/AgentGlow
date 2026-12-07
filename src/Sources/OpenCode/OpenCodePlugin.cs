using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentGlow.Sources.OpenCode
{
    internal static class OpenCodePlugin
    {
        public const int CurrentVersion = 5;

        private const string ResourceName = "AgentGlow.Plugin.js";
        private const string PortToken = "{{PORT}}";
        private const string DirectoryName = "agentglow";
        private const string FileName = "index.ts";
        private static readonly Regex Header = new Regex(@"^// AgentGlow plugin version=(\d+) port=(\d+)", RegexOptions.CultureInvariant);

        public static string PluginDirectory
        {
            get { return Path.Combine(ConfigDirectory, "plugins", DirectoryName); }
        }

        public static string PluginPath
        {
            get { return Path.Combine(PluginDirectory, FileName); }
        }

        private static string LegacyPluginPath
        {
            get { return Path.Combine(Path.Combine(ConfigDirectory, "plugins"), "agentglow.js"); }
        }

        private static string ConfigDirectory
        {
            get
            {
                string baseDirectory = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                if (string.IsNullOrEmpty(baseDirectory))
                {
                    baseDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
                }
                try
                {
                    return Path.Combine(baseDirectory, "opencode");
                }
                catch (ArgumentException)
                {
                    throw new IOException("XDG_CONFIG_HOME - недопустимый путь: " + baseDirectory);
                }
            }
        }

        public static bool IsInstalled(int port)
        {
            try
            {
                Match header = ReadHeader();
                int version;
                int installedPort;
                return header != null
                    && int.TryParse(header.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out version)
                    && version == CurrentVersion
                    && int.TryParse(header.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out installedPort)
                    && installedPort == port;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        public static void Install(int port)
        {
            string path = PluginPath;
            if (File.Exists(path) && ReadHeader() == null)
            {
                throw new IOException(path + " - чужой файл, AgentGlow его не трогает");
            }
            Directory.CreateDirectory(PluginDirectory);
            string text = LoadTemplate().Replace(PortToken, port.ToString()).Replace("\r\n", "\n");
            File.WriteAllText(path, text, new UTF8Encoding(false));
            RemoveLegacyPlugin();
        }

        public static bool Uninstall()
        {
            bool removedLegacy = RemoveLegacyPlugin();
            string path = PluginPath;
            if (!File.Exists(path) || ReadHeader() == null) return removedLegacy;
            File.Delete(path);
            RemoveEmptyDirectory();
            return true;
        }

        private static bool RemoveLegacyPlugin()
        {
            string legacy = LegacyPluginPath;
            if (!File.Exists(legacy)) return false;
            if (ReadLegacyHeader() == null) return false;
            try
            {
                File.Delete(legacy);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static Match ReadLegacyHeader()
        {
            string legacy = LegacyPluginPath;
            try
            {
                if (!File.Exists(legacy)) return null;
                string firstLine;
                using (var reader = new StreamReader(legacy, Encoding.UTF8))
                {
                    firstLine = reader.ReadLine();
                }
                if (firstLine == null) return null;
                Match match = Header.Match(firstLine);
                return match.Success ? match : null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static void RemoveEmptyDirectory()
        {
            try
            {
                if (Directory.Exists(PluginDirectory) && Directory.GetFileSystemEntries(PluginDirectory).Length == 0)
                {
                    Directory.Delete(PluginDirectory);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static Match ReadHeader()
        {
            string path = PluginPath;
            if (!File.Exists(path)) return null;
            string firstLine;
            using (var reader = new StreamReader(path, Encoding.UTF8))
            {
                firstLine = reader.ReadLine();
            }
            if (firstLine == null) return null;
            Match match = Header.Match(firstLine);
            return match.Success ? match : null;
        }

        private static string LoadTemplate()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName))
            {
                if (stream == null) throw new InvalidOperationException("в программу не вшит файл плагина " + ResourceName);
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
        }
    }
}
