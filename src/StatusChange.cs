namespace AgentGlow
{
    internal sealed class StatusChange
    {
        public readonly string Key;
        public readonly string From;
        public readonly string To;
        public readonly double HeldSeconds;

        public StatusChange(string key, string from, string to, double heldSeconds)
        {
            Key = key;
            From = from;
            To = to;
            HeldSeconds = heldSeconds;
        }
    }
}
