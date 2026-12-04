using System.Management;
using System.Text.RegularExpressions;
using BrowseKit.Shell;

namespace BrowseKit.App.Services;

internal static class ChromeLocator
{
    public static int DebugPort => EndpointPorts.Chrome;

    public static long FindDedicatedWindow()
    {
        int port = DebugPort;
        string? profile = EndpointPorts.ChromeProfileDir;
        List<ChromeProcess> processes = QueryChromeProcesses();
        var roots = new List<int>();
        foreach (ChromeProcess process in processes)
        {
            if (IsDedicatedRoot(process, port, profile))
            {
                roots.Add(process.Pid);
            }
        }

        if (roots.Count > 0)
        {
            long rootWindow = ChromeWindows.FindMainWindow(roots.ToArray(), true);
            if (rootWindow != 0)
            {
                return rootWindow;
            }
        }

        int[] expanded = ExpandDescendants(processes, roots, profile);
        if (expanded.Length == 0)
        {
            return 0;
        }

        return ChromeWindows.FindMainWindow(expanded, true);
    }

    private static List<ChromeProcess> QueryChromeProcesses()
    {
        var processes = new List<ChromeProcess>();
        using var searcher = new ManagementObjectSearcher(
            "SELECT ProcessId, ParentProcessId, CommandLine FROM Win32_Process WHERE Name = 'chrome.exe'");
        using ManagementObjectCollection results = searcher.Get();
        foreach (ManagementBaseObject entry in results)
        {
            using ManagementObject process = (ManagementObject)entry;
            object? pidValue = process["ProcessId"];
            object? parentValue = process["ParentProcessId"];
            if (pidValue == null || parentValue == null)
            {
                continue;
            }

            processes.Add(new ChromeProcess(
                Convert.ToInt32(pidValue),
                Convert.ToInt32(parentValue),
                process["CommandLine"] as string ?? string.Empty));
        }

        return processes;
    }

    private static bool IsDedicatedRoot(ChromeProcess process, int port, string? profile)
    {
        if (Regex.IsMatch(process.CommandLine, @"(?i)(^|\s)--type="))
        {
            return false;
        }

        if (!HasExactDebugPort(process.CommandLine, port))
        {
            return false;
        }

        return profile == null || MatchesProfile(process.CommandLine, profile);
    }

    private static int[] ExpandDescendants(List<ChromeProcess> processes, List<int> roots, string? profile)
    {
        var ids = new HashSet<int>(roots);
        for (int guard = 0; guard < 20; guard++)
        {
            bool changed = false;
            foreach (ChromeProcess process in processes)
            {
                if (ids.Contains(process.Pid) || !ids.Contains(process.ParentPid))
                {
                    continue;
                }

                if (process.CommandLine.Contains(@"\Google\Chrome\User Data", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (profile != null && !MatchesProfile(process.CommandLine, profile))
                {
                    continue;
                }

                ids.Add(process.Pid);
                changed = true;
            }

            if (!changed)
            {
                break;
            }
        }

        return ids.Count == 0 ? Array.Empty<int>() : ids.ToArray();
    }

    private static bool HasExactDebugPort(string commandLine, int port)
    {
        string token = "--remote-debugging-port=" + port.ToString();
        int start = 0;
        while (start < commandLine.Length)
        {
            int index = commandLine.IndexOf(token, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return false;
            }

            int after = index + token.Length;
            if (after >= commandLine.Length || !char.IsDigit(commandLine[after]))
            {
                return true;
            }

            start = after;
        }

        return false;
    }

    private static bool MatchesProfile(string commandLine, string profileDir)
    {
        string command = commandLine.Replace('/', '\\');
        string[] markers =
        {
            "--user-data-dir=\"" + profileDir + "\"",
            "--user-data-dir='" + profileDir + "'",
            "--user-data-dir=" + profileDir
        };
        foreach (string marker in markers)
        {
            int start = 0;
            bool quoted = marker.EndsWith("\"", StringComparison.Ordinal) || marker.EndsWith("'", StringComparison.Ordinal);
            while (start < command.Length)
            {
                int index = command.IndexOf(marker, start, StringComparison.OrdinalIgnoreCase);
                if (index < 0)
                {
                    break;
                }

                int after = index + marker.Length;
                if (quoted || after >= command.Length)
                {
                    return true;
                }

                char next = command[after];
                if (next is '"' or '\'' || char.IsWhiteSpace(next))
                {
                    return true;
                }

                start = after;
            }
        }

        return false;
    }

    private readonly record struct ChromeProcess(int Pid, int ParentPid, string CommandLine);
}
