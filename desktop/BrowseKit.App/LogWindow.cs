using BrowseKit.App.Services;

namespace BrowseKit.App;

internal sealed class LogWindow : Form
{
    private readonly SidecarManager _sidecar;
    private readonly TextBox _box;

    public LogWindow(SidecarManager sidecar)
    {
        _sidecar = sidecar;
        Text = "BrowseKit 运行日志";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(760, 480);
        MinimizeBox = false;
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        _box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Both,
            Font = new Font("Consolas", 9F),
            WordWrap = false
        };
        Controls.Add(_box);
        _sidecar.LineReceived += OnLine;
        FormClosed += (_, _) => _sidecar.LineReceived -= OnLine;
        Shown += (_, _) => RenderSnapshot();
    }

    private void OnLine(object? sender, string line)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => OnLine(sender, line));
            return;
        }

        _box.AppendText(line + Environment.NewLine);
    }

    private void RenderSnapshot()
    {
        string[] lines = _sidecar.SnapshotLines();
        _box.Text = lines.Length == 0 ? "" : string.Join(Environment.NewLine, lines) + Environment.NewLine;
        _box.SelectionStart = _box.TextLength;
        _box.ScrollToCaret();
    }
}
