using System.Diagnostics;
using System.Text;

namespace BrowseKit.App.Services;

internal enum SidecarMode
{
    Unknown,
    Prod,
    Dev
}

internal sealed class SidecarManager
{
    private const int MaxLines = 200;
    private static readonly SidecarMode CachedMode = DetectMode();

    private readonly object _linesGate = new();
    private readonly Queue<string> _lines = new();
    private readonly string? _startScript;
    private readonly string _startSuffix;
    private readonly string? _stopScript;
    private readonly string _stopSuffix;
    private readonly string? _workingDirectory;
    private int _operation;

    public SidecarManager()
    {
        Mode = CachedMode;
        if (Mode == SidecarMode.Prod)
        {
            string scripts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "scripts"));
            _startScript = Path.Combine(scripts, "Start-BrowseKit.ps1");
            _startSuffix = " -NoTray";
            _stopScript = Path.Combine(scripts, "Stop-BrowseKit.ps1");
            _stopSuffix = "";
            _workingDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        }
        else if (Mode == SidecarMode.Dev)
        {
            string? devScript = FindDevScript();
            _startScript = devScript;
            _startSuffix = " -Action up";
            _stopScript = devScript;
            _stopSuffix = " -Action down";
            _workingDirectory = devScript == null
                ? null
                : Path.GetDirectoryName(Path.GetDirectoryName(devScript));
        }
        else
        {
            _startSuffix = "";
            _stopSuffix = "";
        }
    }

    public SidecarMode Mode { get; }

    public bool IsBusy => Volatile.Read(ref _operation) != 0;

    public event EventHandler<string>? LineReceived;

    public event EventHandler? BusyChanged;

    public static SidecarMode SharedMode => CachedMode;

    public static string? ProdWebViewDataDirectory
    {
        get
        {
            if (CachedMode != SidecarMode.Prod)
            {
                return null;
            }

            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "data", "app-shell-webview"));
        }
    }

    public async Task StartAsync()
    {
        if (!TryEnter("已有服务操作正在进行，已忽略重复启动"))
        {
            return;
        }

        try
        {
            if (_startScript == null)
            {
                Append("未识别运行布局，无法启动服务");
                return;
            }

            if (!File.Exists(_startScript))
            {
                Append("未找到启动脚本");
                return;
            }

            Append(Mode == SidecarMode.Prod ? "正在以生产模式启动服务" : "正在以开发模式启动服务");
            await RunAsync(_startScript, _startSuffix).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Append("启动服务失败：" + ex.Message);
        }
        finally
        {
            Leave();
        }
    }

    public async Task<bool> StopAsync()
    {
        if (!TryEnter("已有服务操作正在进行，已忽略重复停止"))
        {
            return false;
        }

        try
        {
            if (_stopScript == null)
            {
                Append("未识别运行布局，无法停止服务");
                return false;
            }

            if (!File.Exists(_stopScript))
            {
                Append("未找到停止脚本");
                return false;
            }

            Append(Mode == SidecarMode.Prod
                ? "正在停止服务（停止脚本不结束 chrome.exe）"
                : "正在停止开发环境");
            int code = await RunAsync(_stopScript, _stopSuffix).ConfigureAwait(false);
            return code == 0;
        }
        catch (Exception ex)
        {
            Append("停止服务失败：" + ex.Message);
            return false;
        }
        finally
        {
            Leave();
        }
    }

    public void AppendNote(string line)
    {
        Append(line);
    }

    public string[] SnapshotLines()
    {
        lock (_linesGate)
        {
            return _lines.ToArray();
        }
    }

    private bool TryEnter(string busyMessage)
    {
        if (Interlocked.CompareExchange(ref _operation, 1, 0) != 0)
        {
            Append(busyMessage);
            return false;
        }

        BusyChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void Leave()
    {
        Interlocked.Exchange(ref _operation, 0);
        BusyChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task<int> RunAsync(string scriptPath, string suffix)
    {
        string powershell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        if (!File.Exists(powershell))
        {
            Append("未找到 Windows PowerShell");
            return -1;
        }

        string inner = "& { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false; $OutputEncoding = [Console]::OutputEncoding; & "
            + QuotePs(scriptPath) + suffix + " }";
        var startInfo = new ProcessStartInfo
        {
            FileName = powershell,
            Arguments = "-NoProfile -ExecutionPolicy Bypass -Command \"" + inner + "\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        if (!string.IsNullOrWhiteSpace(_workingDirectory) && Directory.Exists(_workingDirectory))
        {
            startInfo.WorkingDirectory = _workingDirectory;
        }

        using var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                Append(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                Append(e.Data);
            }
        };

        if (!process.Start())
        {
            Append("无法启动 PowerShell");
            return -1;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync().ConfigureAwait(false);
        Append("脚本结束，退出码 " + process.ExitCode);
        return process.ExitCode;
    }

    private void Append(string line)
    {
        line = line.Replace("\r", "");
        if (line.Length > 2000)
        {
            line = line.Substring(0, 2000);
        }

        lock (_linesGate)
        {
            _lines.Enqueue(line);
            while (_lines.Count > MaxLines)
            {
                _lines.Dequeue();
            }
        }

        LineReceived?.Invoke(this, line);
    }

    private static SidecarMode DetectMode()
    {
        string prodStart = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "scripts", "Start-BrowseKit.ps1"));
        if (File.Exists(prodStart))
        {
            return SidecarMode.Prod;
        }

        if (FindDevScript() != null)
        {
            return SidecarMode.Dev;
        }

        return SidecarMode.Unknown;
    }

    private static string? FindDevScript()
    {
        DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            string candidate = Path.Combine(directory.FullName, "scripts", "Dev-BrowseKit.ps1");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static string QuotePs(string value)
    {
        return "'" + value.Replace("'", "''") + "'";
    }
}
