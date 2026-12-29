using System.Diagnostics;
using Microsoft.Win32;

namespace BrowseKit.Setup;

internal sealed class PrerequisiteReport
{
    public bool DockerOk { get; init; }
    public bool NodeOk { get; init; }
    public bool ChromeOk { get; init; }
    public bool DesktopRuntimeOk { get; init; }
    public List<string> Lines { get; init; } = new();
    public bool AllOk => DockerOk && NodeOk && ChromeOk && DesktopRuntimeOk;
}

internal static class PrerequisiteCheck
{
    public static PrerequisiteReport Run()
    {
        var lines = new List<string>();
        var docker = CommandExists("docker.exe") || File.Exists(@"C:\Program Files\Docker\Docker\Docker Desktop.exe");
        var node = CommandExists("node.exe");
        var chrome = FindChrome() != null;
        var desktop = HasDesktopRuntime10();

        lines.Add(Mark(docker) + " Docker Desktop");
        lines.Add(Mark(node) + " Node.js");
        lines.Add(Mark(chrome) + " Google Chrome");
        lines.Add(Mark(desktop) + " .NET 10 桌面运行时");

        return new PrerequisiteReport
        {
            DockerOk = docker,
            NodeOk = node,
            ChromeOk = chrome,
            DesktopRuntimeOk = desktop,
            Lines = lines
        };
    }

    private static string Mark(bool ok) => ok ? "[就绪]" : "[缺失]";

    private static bool CommandExists(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (File.Exists(Path.Combine(dir.Trim('"'), fileName))) return true;
            }
            catch
            {
                // ignore bad PATH entries
            }
        }
        return false;
    }

    private static string? FindChrome()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("BROWSEKIT_CHROME_EXE"),
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
        };
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static bool HasDesktopRuntime10()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App");
            if (key != null)
            {
                foreach (var name in key.GetValueNames())
                {
                    if (name.StartsWith("10.", StringComparison.Ordinal)) return true;
                }
            }
        }
        catch
        {
            // fall through to filesystem probe
        }

        var shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"dotnet\shared\Microsoft.WindowsDesktop.App");
        if (!Directory.Exists(shared)) return false;
        return Directory.GetDirectories(shared).Any(dir => Path.GetFileName(dir).StartsWith("10.", StringComparison.Ordinal));
    }
}
