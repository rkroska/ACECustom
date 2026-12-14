namespace ACE.Common
{
    /// <summary>
    /// The Claude API (Anthropic), used by the web portal's Player Reports page to turn a day of Discord messages into a
    /// ranked list of action items.
    /// </summary>
    public class AnthropicConfiguration
    {
        /// <summary>
        /// Anthropic API key (console.anthropic.com > API Keys). Empty = the ANTHROPIC_API_KEY environment variable is used;
        /// with neither, Player Reports can't run. Never shown on the portal and redacted from the startup log.
        /// </summary>
        public string ApiKey { get; set; }
    }
}
