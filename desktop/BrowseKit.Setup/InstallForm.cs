using System.Diagnostics;

namespace BrowseKit.Setup;

internal sealed class InstallForm : Form
{
    private readonly TextBox _pathBox;
    private readonly ListBox _checkList;
    private readonly Label _status;
    private readonly Button _installButton;
    private readonly CheckBox _launchBox;
    private readonly ProgressBar _progress;
    private PrerequisiteReport _report = new();

    public InstallForm()
    {
        Text = "BrowseKit 安装";
        Width = 640;
        Height = 460;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9F);

        var title = new Label
        {
            Text = "安装 BrowseKit",
            Left = 20,
            Top = 16,
            Width = 580,
            Height = 28,
            Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold)
        };
        var hint = new Label
        {
            Text = "将安装到生产根目录，并保留已有 data 登录态与工作区。安装完成后可用桌面快捷方式启动。",
            Left = 20,
            Top = 50,
            Width = 580,
            Height = 36
        };
        var pathLabel = new Label { Text = "安装位置", Left = 20, Top = 96, Width = 80, Height = 24 };
        _pathBox = new TextBox
        {
            Left = 100,
            Top = 92,
            Width = 500,
            Text = ResolveDefaultProdRoot()
        };
        var checkLabel = new Label { Text = "运行条件", Left = 20, Top = 130, Width = 80, Height = 24 };
        _checkList = new ListBox { Left = 100, Top = 128, Width = 500, Height = 100 };
        _launchBox = new CheckBox
        {
            Text = "安装完成后启动 BrowseKit",
            Left = 100,
            Top = 240,
            Width = 280,
            Checked = true
        };
        _progress = new ProgressBar { Left = 20, Top = 280, Width = 580, Height = 18, Style = ProgressBarStyle.Marquee, Visible = false };
        _status = new Label { Left = 20, Top = 308, Width = 580, Height = 48, Text = "正在检查运行条件..." };
        _installButton = new Button { Text = "安装", Left = 400, Top = 370, Width = 90, Height = 32 };
        var closeButton = new Button { Text = "关闭", Left = 510, Top = 370, Width = 90, Height = 32 };

        _installButton.Click += async (_, _) => await InstallAsync();
        closeButton.Click += (_, _) => Close();

        Controls.AddRange(new Control[]
        {
            title, hint, pathLabel, _pathBox, checkLabel, _checkList, _launchBox, _progress, _status, _installButton, closeButton
        });

        Load += (_, _) => RefreshChecks();
    }

    private void RefreshChecks()
    {
        _report = PrerequisiteCheck.Run();
        _checkList.Items.Clear();
        foreach (var line in _report.Lines) _checkList.Items.Add(line);
        _installButton.Enabled = _report.AllOk;
        _status.Text = _report.AllOk
            ? "运行条件已满足，可以安装。"
            : "请先安装缺失的运行条件，然后重新打开本安装程序。";
    }

    private async Task InstallAsync()
    {
        RefreshChecks();
        if (!_report.AllOk) return;

        var prodRoot = _pathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(prodRoot))
        {
            MessageBox.Show(this, "请填写安装位置。", "BrowseKit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _installButton.Enabled = false;
        _progress.Visible = true;
        var progress = new Progress<string>(text => _status.Text = text);
        var tempRoot = Path.Combine(Path.GetTempPath(), "browsekit-setup-" + Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new InstallEngine();
            var setupExe = Environment.ProcessPath ?? Application.ExecutablePath;
            var appExe = await Task.Run(() =>
            {
                var payload = engine.ExtractPayload(setupExe, tempRoot, progress);
                return engine.Install(payload, prodRoot, progress);
            });

            _status.Text = "安装完成。桌面快捷方式：BrowseKit";
            if (_launchBox.Checked && File.Exists(appExe))
            {
                Process.Start(new ProcessStartInfo { FileName = appExe, UseShellExecute = true });
            }
            MessageBox.Show(this, "安装完成。之后请双击桌面上的 BrowseKit 启动。", "BrowseKit", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            _status.Text = "安装失败。";
            MessageBox.Show(this, ex.Message, "BrowseKit 安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _installButton.Enabled = _report.AllOk;
        }
        finally
        {
            _progress.Visible = false;
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }

    private static string ResolveDefaultProdRoot()
    {
        var fromEnv = Environment.GetEnvironmentVariable("BROWSEKIT_PROD_ROOT");
        if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;
        return @"E:\01_Work\04_Prod\01_Personal\018-BrowseKit";
    }
}
