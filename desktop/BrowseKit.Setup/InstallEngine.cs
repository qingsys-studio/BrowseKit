using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace BrowseKit.Setup;

internal sealed class InstallEngine
{
    public string ExtractPayload(string setupExe, string tempRoot, IProgress<string>? progress)
    {
        if (!PayloadFooter.TryRead(setupExe, out var zipOffset, out var zipLength))
        {
            throw new InvalidOperationException("安装包不完整，没有找到内嵌程序文件。");
        }

        Directory.CreateDirectory(tempRoot);
        var zipPath = Path.Combine(tempRoot, "payload.zip");
        progress?.Report("正在读取安装包...");
        using (var input = new FileStream(setupExe, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var output = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            input.Seek(zipOffset, SeekOrigin.Begin);
            CopyBytes(input, output, zipLength);
        }

        var extractDir = Path.Combine(tempRoot, "payload");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        progress?.Report("正在解开程序文件...");
        ZipFile.ExtractToDirectory(zipPath, extractDir);
        return extractDir;
    }

    public string Install(string payloadDir, string prodRoot, IProgress<string>? progress)
    {
        var versionFile = Path.Combine(payloadDir, "VERSION");
        if (!File.Exists(versionFile)) throw new InvalidOperationException("安装包缺少 VERSION。");
        var version = File.ReadAllText(versionFile).Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(version, @"^v\d+\.\d+\.\d+$"))
        {
            throw new InvalidOperationException("安装包版本号无效：" + version);
        }

        foreach (var required in new[]
        {
            Path.Combine(payloadDir, "scripts", "Start-BrowseKit.ps1"),
            Path.Combine(payloadDir, "scripts", "Stop-BrowseKit.ps1"),
            Path.Combine(payloadDir, "app", "BrowseKit.App.exe"),
            Path.Combine(payloadDir, "mcp-host", "src", "cdp-router.mjs"),
            Path.Combine(payloadDir, "docker", "docker-compose.yml")
        })
        {
            if (!File.Exists(required)) throw new InvalidOperationException("安装包不完整：" + required);
        }

        Directory.CreateDirectory(prodRoot);
        EnsureDataLayout(prodRoot, payloadDir, progress);

        var target = Path.Combine(prodRoot, version);
        if (Directory.Exists(target))
        {
            throw new InvalidOperationException("生产目录里已经有 " + version + "，不会覆盖。请使用更高版本号重新打包。");
        }

        var currentFile = Path.Combine(prodRoot, "current.txt");
        var previous = File.Exists(currentFile) ? File.ReadAllText(currentFile).Trim() : "";

        progress?.Report("正在复制 " + version + " ...");
        CopyDirectory(payloadDir, target);

        foreach (var extra in new[] { "03_发布Prod.bat", "publish-prod.ps1", "confirm-yn.ps1" })
        {
            var extraPath = Path.Combine(target, "scripts", extra);
            if (File.Exists(extraPath)) File.Delete(extraPath);
        }

        if (!string.IsNullOrWhiteSpace(previous) && !string.Equals(previous, version, StringComparison.OrdinalIgnoreCase))
        {
            var stop = Path.Combine(prodRoot, previous, "scripts", "Stop-BrowseKit.ps1");
            if (File.Exists(stop))
            {
                progress?.Report("正在停止当前版本 " + previous + " ...");
                RunPowerShell(stop);
            }
        }

        progress?.Report("正在切换 current 入口...");
        SetCurrentJunction(prodRoot, target);
        File.WriteAllText(currentFile, version + "\r\n", new UTF8Encoding(false));

        var appExe = Path.Combine(prodRoot, "current", "app", "BrowseKit.App.exe");
        var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "BrowseKit.lnk");
        var startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "BrowseKit.lnk");
        ShortcutHelper.Create(desktop, appExe, Path.GetDirectoryName(appExe)!, "BrowseKit");
        ShortcutHelper.Create(startMenu, appExe, Path.GetDirectoryName(appExe)!, "BrowseKit");
        progress?.Report("已创建桌面和开始菜单快捷方式。");
        return appExe;
    }

    private static void EnsureDataLayout(string prodRoot, string payloadDir, IProgress<string>? progress)
    {
        var data = Path.Combine(prodRoot, "data");
        Directory.CreateDirectory(Path.Combine(data, "chrome-profile"));
        Directory.CreateDirectory(Path.Combine(data, "workspace", "inbox"));
        Directory.CreateDirectory(Path.Combine(data, ".run"));

        var envFile = Path.Combine(data, ".env");
        var example = Path.Combine(payloadDir, "docker", ".env.example");
        if (!File.Exists(envFile) && File.Exists(example))
        {
            File.Copy(example, envFile, false);
            progress?.Report("已生成 data\\.env，请按需填写密钥后再启动。");
        }
    }

    private static void SetCurrentJunction(string prodRoot, string targetVersionDir)
    {
        var junctionPath = Path.Combine(prodRoot, "current");
        if (Directory.Exists(junctionPath) || File.Exists(junctionPath))
        {
            var attrs = File.GetAttributes(junctionPath);
            if ((attrs & FileAttributes.ReparsePoint) == 0)
            {
                throw new InvalidOperationException("生产根目录的 current 已存在，且不是目录联接点：" + junctionPath);
            }
            Directory.Delete(junctionPath, false);
        }

        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c mklink /J \"" + junctionPath + "\" \"" + targetVersionDir + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法创建 current 联接点。");
        proc.WaitForExit();
        if (proc.ExitCode != 0 || !File.Exists(Path.Combine(junctionPath, "scripts", "Start-BrowseKit.ps1")))
        {
            throw new InvalidOperationException("current 联接点创建失败。");
        }
    }

    private static void RunPowerShell(string scriptPath)
    {
        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var psi = new ProcessStartInfo
        {
            FileName = powershell,
            Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + scriptPath + "\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法运行停止脚本。");
        proc.WaitForExit();
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        }
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, true);
        }
    }

    private static void CopyBytes(Stream input, Stream output, long count)
    {
        var buffer = new byte[1024 * 128];
        var remaining = count;
        while (remaining > 0)
        {
            var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read <= 0) throw new EndOfStreamException("安装包数据被截断。");
            output.Write(buffer, 0, read);
            remaining -= read;
        }
    }
}
