namespace AgentGlow
{
    internal sealed class ThreadInfo
    {
        public string Source;
        public string Project;
        public string IdTail;
        public string Key;
        public GlowStatus Status;
        public string Detail;

        public string Label
        {
            get
            {
                string tail = string.IsNullOrEmpty(IdTail) ? "" : ", …" + IdTail;
                return Project + " (" + Source + tail + ") — " + StatusCatalog.DisplayName(Status);
            }
        }
    }
}
