using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace SW2URDF.Utilities
{
    // One assembly PropertyManager at a time. All calls (including the pulse) stay
    // on the SOLIDWORKS UI thread. Never access the model from diagnostics.
    internal static class SessionTrace
    {
        private static StreamWriter writer;
        private static Timer pulse;


        internal static void Start()
        {
            Stop("Reopened");
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "SW2URDF", "Sessions");
                Directory.CreateDirectory(folder);
                using (var host = Process.GetCurrentProcess())
                {
                    string file = Path.Combine(folder, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff",
                        CultureInfo.InvariantCulture) + "-" + host.Id + ".tsv");
                    OpenStream(file);
                    Note("Opening exporter", host.MainModule.FileVersionInfo.FileVersion);
                    var exe = Path.Combine(Path.GetDirectoryName(typeof(SessionTrace).Assembly.Location),
                        "SW2URDF.Status.exe");
                    using (Process.Start(new ProcessStartInfo(exe, host.Id + " \"" + file + "\"")
                        { UseShellExecute = false })) { }
                }
            }
            catch (Exception ex)
            {
                Fail("Starting diagnostics", ex);
                try { Logger.GetLogger().Warn("Live status unavailable", ex); } catch { }
            }
        }

        internal static void OpenStream(string path)
        {
            writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write,
                FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
            pulse = new Timer { Interval = 1000 };
            pulse.Tick += (sender, args) => Note("Pulse");
            pulse.Start();
        }

        internal static void Note(string stage, string detail = "", int count = -1)
        {
            if (writer == null) return;
            try
            {
                detail = detail ?? "";
                if (detail.Length > 320) detail = detail.Substring(0, 320);
                writer.WriteLine(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + "\t" +
                    stage + "\t" + detail.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ') +
                    "\t" + (count < 0 ? "" : count.ToString(CultureInfo.InvariantCulture)));
            }
            catch (Exception)
            {
                // A full disk or an inaccessible log must never break selection.
                CloseWriter();
            }
        }

        internal static void Fail(string stage, Exception ex)
        {
            Note("Error", stage + " | " + ex.GetType().Name + " 0x" +
                ex.HResult.ToString("X8") + " | " + ex.Message);
        }

        internal static void Stop(string reason)
        {
            if (pulse != null)
            {
                pulse.Dispose();
                pulse = null;
            }
            Note("Closed", reason);
            CloseWriter();
        }

        private static void CloseWriter()
        {
            var stream = writer;
            writer = null;
            try { if (stream != null) stream.Dispose(); } catch { }
        }
    }
}
