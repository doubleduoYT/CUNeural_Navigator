using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

internal sealed class Monitor : Form
{
    readonly ListBox events = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
    readonly Label status = new Label { Dock = DockStyle.Top, Height = 64, Padding = new Padding(8) };
    readonly Timer timer = new Timer { Interval = 250 };
    readonly LogReader reader = new LogReader();
    readonly string output = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CUNeural", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".log");
    readonly string path;

    Monitor(string file)
    {
        path = file;
        Text = "CUNeural   /   Local test monitor   0.1.0-alpha";
        ClientSize = new Size(900, 420);
        Font = new Font("Segoe UI", 10);
        events.BackColor = Color.FromArgb(19, 31, 47);
        events.ForeColor = Color.Aquamarine;
        Controls.Add(events);
        Controls.Add(status);
        timer.Tick += Poll;
        timer.Start();
    }

    void Poll(object sender, EventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            reader.Poll(path, msg => {
                string line = DateTime.UtcNow.ToString("O") + " | actual-log | " + msg;
                File.AppendAllText(output, line + Environment.NewLine);
                if (events.Items.Count >= 500) events.Items.RemoveAt(0);
                events.Items.Add(line);
                events.TopIndex = events.Items.Count - 1;
            });
            status.Text = "Watching " + path + "\nUTC receipt log   " + output;
        }
        catch (IOException ex) { status.Text = "Waiting for log   " + ex.Message; }
        catch (UnauthorizedAccessException ex) { status.Text = ex.Message; timer.Stop(); }
    }

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        using (var dialog = new OpenFileDialog { Title = "Select BepInEx LogOutput.log", Filter = "BepInEx log|LogOutput.log" })
            if (dialog.ShowDialog() == DialogResult.OK) Application.Run(new Monitor(dialog.FileName));
    }
}
