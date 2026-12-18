using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

// Independent process. Only reads the event stream and Windows process counters.
internal sealed class Status : Form
{
    private readonly Label health, count, stage, detail, resources, last;
    private readonly Timer timer = new Timer { Interval = 350 };
    private readonly string file;
    private readonly StreamReader input;
    private readonly Process host;
    private DateTime seen = DateTime.UtcNow, sampled;
    private string pending = "", previous = "";
    private bool closed, error, dismissed;

    [STAThread]
    static void Main(string[] args)
    {
        int pid;
        if (args.Length != 2 || !int.TryParse(args[0], out pid)) return;
        Application.EnableVisualStyles();
        try { using (var window = new Status(pid, args[1])) Application.Run(window); }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    private Label Line(int x, int y, int width, int height, float size, bool bold)
    {
        var label = new Label {
            Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
            ForeColor = Color.FromArgb(221, 231, 242), AutoEllipsis = true,
            UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft
        };
        label.SetBounds(x, y, width, height);
        Controls.Add(label);
        return label;
    }

    internal Status(int pid, string path)
    {
        file = path;
        input = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite), Encoding.UTF8);
        try
        {
            host = Process.GetProcessById(pid);
            // Keep the Windows handle open so the exit code survives the host.
            GC.KeepAlive(host.Handle);
        }
        catch (ArgumentException) { host = null; }
        catch (InvalidOperationException) { host = null; }
        Text = "SW2URDF R3   /   Assembly monitor";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(23, 32, 46);
        ClientSize = new Size(372, 212);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        health = Line(16, 10, 218, 30, 11, true);
        count = Line(234, 10, 122, 30, 11, true);
        count.TextAlign = ContentAlignment.MiddleRight;
        count.Text = "— selected";
        stage = Line(16, 48, 340, 26, 11, true);
        detail = Line(16, 75, 340, 26, 10, false);
        resources = Line(16, 110, 340, 23, 9, false);
        last = Line(16, 133, 340, 23, 9, false);
        last.ForeColor = Color.LightSteelBlue;
        var link = new LinkLabel { Text = "Open session folder", LinkColor = Color.Turquoise,
            ActiveLinkColor = Color.White, Font = new Font("Segoe UI", 9), AutoSize = true,
            Location = new Point(16, 174) };
        link.LinkClicked += (s, e) => {
            try { using (Process.Start("explorer.exe", "/select,\"" + file + "\"")) { } }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
        };
        Controls.Add(link);
        var pin = new CheckBox { Checked = true, Text = "Always on top", AutoSize = true,
            ForeColor = Color.White, Font = new Font("Segoe UI", 9), Location = new Point(241, 173) };
        pin.CheckedChanged += (s, e) => TopMost = pin.Checked;
        Controls.Add(pin);
        Load += (s, e) => {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(area.Right - Width - 22, area.Bottom - Height - 22);
        };
        timer.Tick += Poll;
        timer.Start();
    }

    private void ReadEvents()
    {
        string chunk = input.ReadToEnd();
        if (chunk.Length == 0) return;
        var lines = (pending + chunk).Split('\n');
        pending = lines[lines.Length - 1];
        for (int i = 0; i < lines.Length - 1; ++i)
        {
            var fields = lines[i].TrimEnd('\r').Split('\t');
            if (fields.Length != 4) continue;
            DateTime stamp;
            if (!DateTime.TryParse(fields[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out stamp)) continue;
            seen = stamp;
            if (fields[1] == "Pulse") continue;
            if (fields[1] == "Closed") { closed = true; continue; }
            if (fields[1] == "Error") error = true;
            if (fields[1] == "Panel dismissed") dismissed = true;
            stage.Text = fields[1];
            detail.Text = fields[2];
            if (fields[3].Length > 0) count.Text = fields[3] + " selected";
            last.Text = "Last event   " + stamp.ToLocalTime().ToString("HH:mm:ss.fff");
        }
    }

    private void Poll(object sender, EventArgs args)
    {
        try
        {
            bool exited = host == null || host.HasExited;
            ReadEvents();
            var now = DateTime.UtcNow;
            int age = Math.Max(0, (int)(now - seen).TotalSeconds);
            string state = dismissed ? "Editor closed" : closed ? "Session ended" : exited ? "Host exited" :
                age >= 6 ? "UI pulse delayed" : error ? "Check session log" : "Monitoring";
            health.Text = state + (state == "UI pulse delayed" ? "   " + age + " s" : "");
            health.ForeColor = exited && !closed ? Color.Salmon :
                age >= 6 || error || dismissed ? Color.Gold : Color.Turquoise;
            if (previous != state || (now - sampled).TotalSeconds >= 5)
            {
                if (!exited)
                {
                    host.Refresh();
                    resources.Text = "Private memory   " + host.PrivateMemorySize64 / 1048576 +
                        " MB      Handles   " + host.HandleCount;
                }
                string exit = "";
                if (exited && host != null)
                {
                    try { exit = "\tExit code 0x" + host.ExitCode.ToString("X8"); }
                    catch (InvalidOperationException) { exit = "\tExit code unavailable"; }
                }
                try
                {
                    File.AppendAllText(Path.ChangeExtension(file, "health.log"), now.ToString("O") +
                        "\t" + state + "\tUI age " + age + "s\t" + resources.Text + exit + Environment.NewLine);
                }
                catch (Exception) { last.Text = "Unable to save health log"; }
                sampled = now;
                previous = state;
            }
            if (closed || exited)
            {
                timer.Stop();
                if (closed && !error && !dismissed) Close();
            }
        }
        catch (Exception ex)
        {
            health.ForeColor = Color.Gold;
            health.Text = "Monitor read failed";
            last.Text = ex.Message;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            input.Dispose();
            if (host != null) host.Dispose();
        }
        base.Dispose(disposing);
    }
}
