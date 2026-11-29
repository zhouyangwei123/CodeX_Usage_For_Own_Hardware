namespace CodexToolsHost.Model
{
    internal static class HudSizeLimits
    {
        internal const int MinimumScale = 40;
        internal const int MaximumScale = 125;

        internal static bool ContainsScale(int percent)
        {
            return percent >= MinimumScale && percent <= MaximumScale;
        }
    }
}
