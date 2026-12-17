using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Security.Cryptography;
using System.Text;
using Arr;

namespace ArrTray;

/// <summary>arr-tray: an icon by the clock that watches the server. Right click for the web view, settings, folders, start and stop.</summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        args = Places.Take(args);
        Uri server;
        try
        {
            if (args.Length > 0)
                throw new Usage($"arr-tray takes only --server URL and --dev, not '{args[0]}'");
            server = Places.Server;
        }
        catch (Exception problem) when (problem is Usage or IOException)
        {
            MessageBox.Show(problem.Message, "arr-tray", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }
        // One tray for each server.
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{server}|{Places.ServerHome}".ToLowerInvariant())))[..16];
        using var only = new Mutex(true, $"Local\\arr-tray-{name}", out var first);
        if (!first)
            return 0;
        using var tray = new Tray(server);
        Application.Run();
        return 0;
    }
}

internal sealed class Tray : IDisposable
{
    private readonly Uri server;
    private readonly Remote remote;
    private readonly NotifyIcon icon = new();
    private readonly ToolStripMenuItem state = new() { Enabled = false };
    private readonly ToolStripMenuItem start, stop, restart;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 3000 };
    private readonly Icon running = Dot(Color.FromArgb(46, 160, 67)), stopped = Dot(Color.FromArgb(140, 140, 140)), changing = Dot(Color.FromArgb(210, 153, 34));
    private bool checking;

    public Tray(Uri server)
    {
        this.server = server;
        remote = new Remote(server);
        var folders = new ToolStripMenuItem("Open folder");
        foreach (var tool in new[] { Places.ServerName, "rememb-arr", "swarm-arr" })
            folders.DropDownItems.Add(tool, null, (_, _) => Show(Directory.CreateDirectory(Places.Home(tool)).FullName));
        var menu = new ContextMenuStrip();
        menu.Items.Add(state);
        menu.Items.Add(new ToolStripSeparator());
        var ui = new ToolStripMenuItem("Open UI", null, (_, _) => OpenUi()) { Font = new Font(menu.Font, FontStyle.Bold) };
        menu.Items.Add(ui);
        menu.Items.Add("Open settings", null, (_, _) => OpenSettings());
        menu.Items.Add(folders);
        menu.Items.Add(new ToolStripSeparator());
        start = new ToolStripMenuItem("Start server", null, async (_, _) => await Change(() => remote.Ensure()));
        stop = new ToolStripMenuItem("Stop server", null, async (_, _) => await Change(() => remote.Stop()));
        restart = new ToolStripMenuItem("Restart server", null, async (_, _) => await Change(async () => await remote.Stop() | await remote.Ensure()));
        menu.Items.AddRange([start, stop, restart, new ToolStripSeparator()]);
        menu.Items.Add("Exit", null, (_, _) =>
        {
            icon.Visible = false;
            Application.Exit();
        });
        icon.ContextMenuStrip = menu;
        icon.Icon = stopped;
        icon.Text = "arr-server";
        icon.Visible = true;
        icon.DoubleClick += (_, _) => OpenUi();
        timer.Tick += async (_, _) => await Refresh();
        timer.Start();
        _ = Refresh();
    }

    private async Task Refresh()
    {
        if (checking)
            return;
        checking = true;
        try
        {
            var status = await remote.Status();
            var up = (bool?)status["running"] == true;
            var dev = Places.Dev ? " (dev)" : "";
            state.Text = up
                ? $"arr-server{dev}: {server}, up {Since((long?)status["uptimeSeconds"] ?? 0)}, {(long?)status["commands"] ?? 0} commands"
                : $"arr-server{dev}: not running at {server}";
            var tip = $"arr-server{dev}: {(up ? "running" : "stopped")}";
            icon.Text = tip.Length > 63 ? tip[..63] : tip;
            icon.Icon = up ? running : stopped;
            start.Enabled = !up && remote.IsLocal;
            stop.Enabled = up;
            restart.Enabled = up && remote.IsLocal;
        }
        finally
        {
            checking = false;
        }
    }

    private async Task Change(Func<Task<bool>> change)
    {
        icon.Icon = changing;
        start.Enabled = stop.Enabled = restart.Enabled = false;
        await change();
        await Refresh();
    }

    private static string Since(long seconds) => seconds < 60 ? $"{seconds}s" : seconds < 3600 ? $"{seconds / 60}m" : $"{seconds / 3600}h{seconds % 3600 / 60:00}m";

    /// <summary>arr-ui finds or starts the server, serves the page and opens the browser; if one's already showing, it only opens that.</summary>
    private void OpenUi()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Places.Executable("arr-ui"), ["--server", server.ToString(), .. Places.Dev ? new[] { "--dev" } : []])
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Directory.CreateDirectory(Places.ServerHome).FullName,
            })?.Dispose();
        }
        catch (Exception problem) when (problem is IOException or Win32Exception)
        {
            MessageBox.Show(problem.Message, "arr-tray", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Opens settings.json, writing the defaults first if there isn't one. Changing the port needs a restart.</summary>
    private static void OpenSettings()
    {
        var path = Settings.Ensure();
        try
        {
            Show(path);
        }
        catch (Win32Exception)
        {
            Process.Start(new ProcessStartInfo("notepad.exe", [path]))?.Dispose(); // nothing opens .json files here
        }
    }

    private static void Show(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    /// <summary>A round icon in a colour, drawn rather than shipped.</summary>
    private static Icon Dot(Color colour)
    {
        using var picture = new Bitmap(32, 32);
        using (var draw = Graphics.FromImage(picture))
        {
            draw.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(colour);
            draw.FillEllipse(fill, 3, 3, 26, 26);
            using var edge = new Pen(Color.FromArgb(40, 40, 40), 2);
            draw.DrawEllipse(edge, 3, 3, 26, 26);
            using var letter = new Font("Segoe UI", 13, FontStyle.Bold, GraphicsUnit.Pixel);
            TextRenderer.DrawText(draw, "a", letter, new Rectangle(3, 2, 26, 26), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        return Icon.FromHandle(picture.GetHicon());
    }

    public void Dispose()
    {
        timer.Dispose();
        icon.Dispose();
        running.Dispose();
        stopped.Dispose();
        changing.Dispose();
    }
}
