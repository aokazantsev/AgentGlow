using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using AgentGlow.Sources.Claude;
using AgentGlow.Sources.OpenCode;

namespace AgentGlow
{
    internal static class Screenshots
    {
        private const int WmNcActivate = 0x0086;
        private const uint PrintFullContent = 2;
        private const int OffScreenLeft = -4000;

        private static string sandbox;

        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out Bounds bounds);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr window, IntPtr target, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnableWindow(IntPtr window, bool enabled);

        [STAThread]
        private static int Main(string[] arguments)
        {
            string output = Path.GetFullPath(arguments[0]);
            sandbox = Path.Combine(Path.GetTempPath(), "AgentGlowShots-" + Guid.NewGuid().ToString("N"));
            try
            {
                Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(sandbox, "claude"));
                Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(sandbox, "config"));
                Set(typeof(AppIdentity), null, "DataDirectory", Path.Combine(sandbox, "data"));
                Set(typeof(SetupLog), null, "FilePath", Path.Combine(sandbox, "setup.log"));
                Set(typeof(SetupLog), null, "PreviousFilePath", Path.Combine(sandbox, "setup.old.log"));
                if (!IsSandboxed())
                {
                    Console.WriteLine("paths are not redirected to the temporary folder, nothing was captured");
                    return 2;
                }
                Directory.CreateDirectory(output);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                CaptureSetup(Path.Combine(output, "setup.png"));
                CaptureMenu(Path.Combine(output, "tray-menu.png"));
                CaptureSettings(Path.Combine(output, "settings.png"));
                return 0;
            }
            finally
            {
                if (Directory.Exists(sandbox)) Directory.Delete(sandbox, true);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsSandboxed()
        {
            string[] paths =
            {
                UserDataPaths.Directory,
                AppSettings.FilePath,
                AppLog.FilePath,
                SetupLog.FilePath,
                Get<string>(typeof(Sources.Claude.SessionStore), null, "FilePath"),
                Get<string>(typeof(Sources.OpenCode.SessionStore), null, "FilePath"),
                Get<string>(typeof(UsageConsent), null, "FilePath"),
                Get<string>(typeof(CrashReportConsent), null, "FilePath"),
                ClaudeHooks.SettingsPath,
                OpenCodePlugin.PluginPath
            };
            foreach (string path in paths)
            {
                if (!path.StartsWith(sandbox + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private static void CaptureSetup(string path)
        {
            if (SetupProfile.Notice() != null) throw new InvalidOperationException("OpenRGB is not installed here: the installer would show a warning, capture on a machine that has it");
            using (var form = new SetupForm())
            {
                Get<TextBox>(typeof(SetupForm), form, "folderBox").Text = AppIdentity.DefaultInstallDirectory;
                Get<CheckBox>(typeof(SetupForm), form, "autostartBox").Checked = true;
                Capture(form, Get<Button>(typeof(SetupForm), form, "installButton"), path);
            }
        }

        private static void CaptureSettings(string path)
        {
            UsageConsent.Set(true);
            var lighting = new LightingController();
            var controllers = new List<RgbController>
            {
                new RgbController { Name = "NVIDIA GeForce RTX 4070", Type = RgbController.GpuType },
                new RgbController { Name = "ARGB Strip" },
                new RgbController { Name = "Gaming Mouse" },
                new RgbController { Name = "Motherboard" }
            };
            Set(typeof(LightingController), lighting, "controllers", controllers);
            using (var form = new SettingsForm(new AppSettings(), lighting, effect => { }))
            {
                Capture(form, (Control)form.AcceptButton, path);
            }
        }

        private static void Capture(Form form, Control focused, string path)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.LocationChanged += (sender, e) =>
            {
                if (form.Left != OffScreenLeft) form.Location = new Point(OffScreenLeft, 0);
            };
            form.Location = new Point(OffScreenLeft, 0);
            EnableWindow(form.Handle, false);
            form.Show();
            form.ActiveControl = focused;
            Settle();
            if (form.AutoScroll || HasScrollBar(form)) throw new InvalidOperationException(form.Text + " does not fit the screen and would be captured with a scroll bar");
            SendMessage(form.Handle, WmNcActivate, new IntPtr(1), IntPtr.Zero);
            Settle();
            Bounds bounds;
            GetWindowRect(form.Handle, out bounds);
            using (var bitmap = new Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, PixelFormat.Format32bppArgb))
            {
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    IntPtr target = graphics.GetHdc();
                    bool printed = PrintWindow(form.Handle, target, PrintFullContent);
                    graphics.ReleaseHdc(target);
                    if (!printed) throw new InvalidOperationException("PrintWindow failed for " + form.Text);
                }
                Save(bitmap, path);
            }
            form.Hide();
        }

        private static bool HasScrollBar(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                var scrollable = child as ScrollableControl;
                if (scrollable != null && scrollable.AutoScroll) return true;
                if (HasScrollBar(child)) return true;
            }
            return false;
        }

        private static void Settle()
        {
            for (int i = 0; i < 20; i++)
            {
                Application.DoEvents();
                Thread.Sleep(50);
            }
        }

        private static void CaptureMenu(string path)
        {
            var sources = SourceCatalog.Create(new AppSettings());
            foreach (IAgentSource source in sources.All)
            {
                if (source.Integration != null) source.Integration.Install(AppSettings.DefaultEventPort);
            }
            AddThreads(sources);

            var lighting = new LightingController();
            Set(typeof(LightingController), lighting, "client", new OpenRgbClient());

            var application = (TrayApplication)FormatterServices.GetUninitializedObject(typeof(TrayApplication));
            using (var icon = new NotifyIcon())
            using (var menu = new ContextMenuStrip())
            {
                icon.ContextMenuStrip = menu;
                Set(typeof(TrayApplication), application, "trayIcon", icon);
                Set(typeof(TrayApplication), application, "settings", new AppSettings());
                Set(typeof(TrayApplication), application, "sources", sources);
                Set(typeof(TrayApplication), application, "lighting", lighting);
                Set(typeof(TrayApplication), application, "integrationInstalled", new Dictionary<string, bool>());
                Set(typeof(TrayApplication), application, "lastActivityUtc", DateTime.UtcNow);
                Set(typeof(TrayApplication), application, "eventPort", AppSettings.DefaultEventPort);
                typeof(TrayApplication).GetMethod("OnMenuOpening", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(application, new object[] { menu, new CancelEventArgs() });
                foreach (ToolStripItem item in menu.Items)
                {
                    var menuItem = item as ToolStripMenuItem;
                    if (menuItem != null && menuItem.Text == "Запускать при входе в Windows") menuItem.Checked = true;
                }
                menu.CreateControl();
                menu.Size = menu.GetPreferredSize(Size.Empty);
                menu.PerformLayout();
                using (var bitmap = new Bitmap(menu.Width, menu.Height))
                {
                    menu.DrawToBitmap(bitmap, new Rectangle(Point.Empty, menu.Size));
                    Save(bitmap, path);
                }
            }
            GC.SuppressFinalize(application);
        }

        private static void AddThreads(SourceSet sources)
        {
            Send(sources, "/hook", Claude("7c1e-a1b2", "my-app", "UserPromptSubmit", null));
            Send(sources, "/hook", Claude("7c1e-a1b2", "my-app", "PreToolUse", "AskUserQuestion"));
            Send(sources, "/opencode", new Dictionary<string, object>
            {
                { "kind", GlowEventKinds.Busy },
                { "sessionId", "ses-9f3c" },
                { "directory", @"D:\demo\backend" }
            });
            Send(sources, "/hook", Claude("4b02-77d0", "docs", "UserPromptSubmit", null));
            Send(sources, "/hook", Claude("4b02-77d0", "docs", "Stop", null));
        }

        private static Dictionary<string, object> Claude(string session, string project, string name, string tool)
        {
            var body = new Dictionary<string, object>
            {
                { "session_id", session },
                { "cwd", @"D:\demo\" + project },
                { "hook_event_name", name }
            };
            if (name == "UserPromptSubmit") body["prompt"] = "text";
            if (tool != null) body["tool_name"] = tool;
            return body;
        }

        private static void Send(SourceSet sources, string route, Dictionary<string, object> body)
        {
            var request = new EventRequest { Body = new JavaScriptSerializer().Serialize(body) };
            sources.ByRoute(route).Handle(request, DateTime.UtcNow);
        }

        private static void Save(Bitmap bitmap, string path)
        {
            bitmap.Save(path, ImageFormat.Png);
            Console.WriteLine(Path.GetFileName(path) + " " + bitmap.Width + "x" + bitmap.Height);
        }

        private static T Get<T>(Type type, object target, string field)
        {
            return (T)Field(type, field).GetValue(target);
        }

        private static void Set(Type type, object target, string field, object value)
        {
            Field(type, field).SetValue(target, value);
        }

        private static FieldInfo Field(Type type, string field)
        {
            return type.GetField(field, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        }
    }
}
