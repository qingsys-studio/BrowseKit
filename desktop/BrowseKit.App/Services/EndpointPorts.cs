namespace BrowseKit.App.Services;

internal static class EndpointPorts
{
    public static int WebUi => Read("BROWSEKIT_WEBUI_PORT", 3000, 3010);

    public static int Mcp => Read("BROWSEKIT_MCP_PORT", 8931, 8941);

    public static int Mcpo => Read("BROWSEKIT_MCPO_PORT", 8932, 8942);

    public static int Chrome => Read("BROWSEKIT_CDP_PORT", 8933, 8943);

    public static string? ChromeProfileDir
    {
        get
        {
            string? raw = Environment.GetEnvironmentVariable("BROWSEKIT_PROFILE_DIR");
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            return Path.GetFullPath(raw.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static int Read(string name, int prodFallback, int devFallback)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        if (int.TryParse(raw, out int port) && port > 0 && port <= 65535)
        {
            return port;
        }

        return SidecarManager.SharedMode == SidecarMode.Dev ? devFallback : prodFallback;
    }
}
