using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Forms;

internal static class Patch
{
    private const string Title = "SW2URDF R3  |  SOLIDWORKS 2025";
    private const string Dll = "SW2URDF.dll", Pdb = "SW2URDF.pdb", Monitor = "SW2URDF.Status.exe";
    private const string R2 = "151A25981FD63D0270CC214FFBB58DBBE306B447C905DC6EE7D442A3B47F88D5";
    private const string R2Symbols = "C23AE508D43F87036F63DDAC261FD81C19C4911747BFB8E4CB554195101B3510";
    private const string R2Monitor = "8EBE6D26E1800D343D4B06C4FDA1679D0DDF292ADA74EEEDC8282F6B8F666941";
    private const string Backup = ".working-R2";

    private static byte[] Payload(string name)
    {
        using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using (var data = new MemoryStream())
        {
            input.CopyTo(data);
            return data.ToArray();
        }
    }

    private static string Hash(byte[] data)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
    }

    private static void Verify(string path, string hash)
    {
        if (!File.Exists(path) || Hash(File.ReadAllBytes(path)) != hash)
            throw new IOException("Unexpected file or version. This patch requires the matching SW2URDF R2 installation.\n" + path);
    }

    private static void Replace(string path, byte[] data)
    {
        string temp = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                output.Write(data, 0, data.Length);
            Verify(temp, Hash(data));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void BackupFile(string file, string expected)
    {
        if (!File.Exists(file + Backup)) File.Copy(file, file + Backup);
        Verify(file + Backup, expected);
    }

    internal static bool IsPatched(string folder)
    {
        string dll = Path.Combine(folder, Dll);
        if (File.Exists(dll) && Hash(File.ReadAllBytes(dll)) == Hash(Payload(Dll))) return true;
        Verify(dll, R2);
        return false;
    }

    internal static void Apply(string folder, bool restore)
    {
        string dll = Path.Combine(folder, Dll), pdb = Path.Combine(folder, Pdb), status = Path.Combine(folder, Monitor);
        if (IsPatched(folder) != restore) throw new IOException("The installation changed. Reopen this tool.");
        var files = new[] { status, pdb, dll };
        var expected = new[] { R2Monitor, R2Symbols, R2 };
        var previous = new byte[3][];
        var next = new byte[3][];
        for (int i=0; i<files.Length; i++)
        {
            string path = files[i];
            byte[] update = Payload(Path.GetFileName(path));
            Verify(path, restore ? Hash(update) : expected[i]);
            if (!restore) BackupFile(path, expected[i]);
            Verify(path + Backup, expected[i]);
            previous[i] = File.ReadAllBytes(path);
            next[i] = restore ? File.ReadAllBytes(path + Backup) : update;
        }
        int done = 0;
        try
        {
            for (; done < files.Length; done++) Replace(files[done],next[done]);
        }
        catch
        {
            while (done > 0) { --done; Replace(files[done],previous[done]); }
            throw;
        }
    }

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "SOLIDWORKS Corp", "SOLIDWORKS", "URDFExporter");
            bool restore = IsPatched(folder);
            string question = restore ? "Restore your working R2 exporter from its verified backup?" :
                "Install R3 with joint checks and protected package updates?\n\nYour working R2 files will be backed up. Run this same tool again to restore R2.";
            if (MessageBox.Show(question + "\n\n" + folder, Title, MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (Process.GetProcessesByName("SLDWORKS").Length != 0 ||
                Process.GetProcessesByName("SW2URDF.Status").Length != 0)
                throw new IOException("Close SOLIDWORKS and the assembly monitor before running the patch.");
            Apply(folder, restore);
            MessageBox.Show(restore ? "R2 restored." :
                "Installed. Open an assembly copy in SOLIDWORKS and choose Tools > Export as URDF. The monitor opens with the link editor.",
                Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
