namespace QuotaRadar
{
    /// <summary>
    /// Every upstream link used by Quota Radar lives here so it can be audited or
    /// replaced without touching the quota logic. No credentials or account
    /// identifiers belong in this file.
    /// </summary>
    public static class QuotaLinks
    {
        public const string ChatGptUsage = "https://chatgpt.com/backend-api/wham/usage";
        public const string ChatGptResetCredits = "https://chatgpt.com/backend-api/wham/rate-limit-reset-credits";
        public const string ChatGptUsagePage = "https://chatgpt.com/settings/usage?tab=overview";

        public const string OpenCodeUsage = "https://opencode.ai/zen/go/v1/usage";
        public const string OpenCodeHome = "https://opencode.ai/";

        public const string TiboForecast = "https://codex-reset.com/api/forecast";
        public const string TiboFeed = "https://codex-reset.com/api/feed?locale=zh";
        public const string TiboHome = "https://codex-reset.com/";
        public const string TiboProfile = "https://x.com/thsottiaux";
    }
}
