using System.Collections.Generic;

namespace AgentGlow.Sources.OpenCode
{
    internal static class GlowEventRecord
    {
        public static Dictionary<string, object> Of(GlowEvent glowEvent)
        {
            var record = new Dictionary<string, object>();
            record["kind"] = glowEvent.Kind;
            if (glowEvent.SessionId != null) record["sessionId"] = OpenCodeSource.ShortId(glowEvent.SessionId);
            if (glowEvent.ParentId != null) record["parentId"] = OpenCodeSource.ShortId(glowEvent.ParentId);
            if (glowEvent.RequestId != null) record["requestId"] = OpenCodeSource.ShortId(glowEvent.RequestId);
            if (glowEvent.ErrorName != null) record["errorName"] = glowEvent.ErrorName;
            if (glowEvent.ProcessId != 0) record["pid"] = glowEvent.ProcessId;
            if (glowEvent.RetryAtMs != 0) record["retryAt"] = glowEvent.RetryAtMs;
            if (glowEvent.PluginVersion != 0) record["pluginVersion"] = glowEvent.PluginVersion;
            return record;
        }
    }
}
