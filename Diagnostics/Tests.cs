using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using System.Runtime.Serialization;
using SW2URDF.Utilities;
using SW2URDF.URDF;

internal static class Tests
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static void Check(bool passed, string test)
    {
        if (!passed) throw new Exception(test);
        Console.WriteLine("PASS " + test);
    }

    static void Snapshots()
    {
        var list = new List<string> { "old" };
        foreach (string mode in new [] {"missing", "count change", "COM error", "bad count"})
        {
            int calls = 0;
            bool failed = false;
            try
            {
                SelectionSnapshot.Read(list, () => mode == "bad count" ? -1 :
                    mode == "count change" && ++calls > 1 ? 4 : 3, i => {
                    if (mode == "COM error" && i == 2) throw new System.Runtime.InteropServices.COMException();
                    return mode == "missing" && i == 3 ? null : i.ToString();
                });
            }
            catch (InvalidOperationException) { failed = true; }
            catch (System.Runtime.InteropServices.COMException) { failed = true; }
            Check(failed && list.Count == 1 && list[0] == "old", "preserve list on " + mode);
        }
        int reads = 0;
        SelectionSnapshot.Read(list, () => { reads++; return 10000; }, i => i.ToString());
        Check(reads == 2 && list.Count == 10000 && list[0] == "1" && list[9999] == "10000",
            "10,000 items, one-based indexing, two count queries");
        SelectionSnapshot.Read(list, () => 0, i => "unexpected");
        Check(list.Count == 0, "intentional clear");
    }

    [STAThread]
    static int Main()
    {
        try
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            Environment.SetEnvironmentVariable("HOMEDRIVE", Path.GetPathRoot(dir).TrimEnd('\\'));
            Environment.SetEnvironmentVariable("HOMEPATH", dir.Substring(2));
            Snapshots();
            ExportChecks.Run(dir);
            var assembly = Assembly.LoadFrom(Path.Combine(dir,"SW2URDF.dll"));
            var draft = assembly.GetType("SW2URDF.URDFExport.LinkDraft");
            var local = BindingFlags.NonPublic | BindingFlags.Static;
            var writeDraft = draft.GetMethod("Write", local);
            var readDraft = draft.GetMethod("Read", local);
            string checkpoint = Path.Combine(dir,Guid.NewGuid()+".xml");
            var root = new Link {Name = "base_link"};
            var leaf = new Link(root) { Name = "child" };
            root.Children.Add(leaf);
            for (byte i = 1; i <= 4; i++) root.SWComponentPIDs.Add(new byte[] { i, 11, 0, 19 });
            writeDraft.Invoke(null, new object[] {checkpoint,root});
            leaf.Name = "arm-2";
            writeDraft.Invoke(null, new object[] {checkpoint,root});
            var loaded = (LinkNode)readDraft.Invoke(null,new object[]{checkpoint});
            Check(loaded.Link.SWComponentPIDs.Count == 4 &&
                loaded.Link.SWComponentPIDs[3][0] == 4 && loaded.Nodes[0].Text == "arm-2",
                "local draft overwrite and recovery of four IDs and child link");
            File.Delete(checkpoint);
            var monitor = Assembly.LoadFrom(Path.Combine(dir,"SW2URDF.Status.exe")).GetType("Status");
            var trace = assembly.GetType("SW2URDF.Utilities.SessionTrace");
            var pageType = assembly.GetType("SW2URDF.URDFExport.ExportPropertyManager");
            MethodInfo option = pageType.GetMethod("OptionIndex",BindingFlags.NonPublic | BindingFlags.Static);
            string[] options = { "Automatic", "base", "None" };
            Check((short)option.Invoke(null, new object[]{options,"missing"}) == 0 &&
                (short)option.Invoke(null,new object[]{options,"None"}) == 2,"bounded option lookup");
            var page = FormatterServices.GetUninitializedObject(pageType);
            pageType.GetField("activeLinkName",Private).SetValue(page,"base_link");
            MethodInfo submit = null, change = null;
            foreach (var method in pageType.GetMethods(Private))
            {
                if (method.Name.EndsWith(".OnSubmitSelection")) submit = method;
                if (method.Name.EndsWith(".OnSelectionboxListChanged")) change = method;
            }
            string file = Path.Combine(dir, Guid.NewGuid() + ".tsv");
            string health = Path.ChangeExtension(file, "health.log");
            trace.GetMethod("OpenStream", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[]{file});
            var stopwatch = Stopwatch.StartNew();
            for (int i = 1; i <= 5000; i++)
            {
                if (!(bool)submit.Invoke(page, new object[]{3, null, 20, "Part\t\r\n" + i}))
                    throw new Exception("Unexpected selection rejection");
                change.Invoke(page, new object[]{3, i});
            }
            stopwatch.Stop();
            Console.WriteLine("10,000 callback invocations in " + stopwatch.ElapsedMilliseconds + " ms");
            Func<string> read = () => {
                using (var r = new StreamReader(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite)))
                    return r.ReadToEnd();
            };
            string[] rows = read().TrimEnd().Split(new[]{Environment.NewLine},StringSplitOptions.None);
            Check(rows.Length == 10000 && rows[9999].EndsWith("\t5000"), "events visible before host shutdown");
            Func<int,Form> open = pid => (Form)Activator.CreateInstance(monitor, Private, null, new object[]{pid,file}, null);
            Action<Form> poll = f => monitor.GetMethod("Poll", Private).Invoke(f, new object[]{null,EventArgs.Empty});
            Func<Form,string,string> label = (f,name) => ((Label)monitor.GetField(name,Private).GetValue(f)).Text;
            using (Form f = open(Process.GetCurrentProcess().Id))
            {
                poll(f);
                Check(label(f,"count") == "5000 selected" && label(f,"health") == "Monitoring","live count and monitor");
                f.Opacity = 0; f.ShowInTaskbar = false; f.Show(); Application.DoEvents();
                using(var bmp = new Bitmap(f.Width,f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
                    bmp.Save(Path.Combine(dir, "monitor.png"));
                }
                System.Threading.Thread.Sleep(7100);
                poll(f);
                Check(label(f,"health").Contains("delayed"), "UI stall detected");
                Application.DoEvents();
                poll(f);
                Check(label(f,"health") == "Monitoring" && read().Contains("\tPulse\t"),"UI recovers");
                using (Form gone = open(int.MaxValue))
                {
                    poll(gone);
                    Check(label(gone,"health") == "Host exited" && File.ReadAllText(health).Contains("Host exited"),"exit before close");
                }
                trace.GetMethod("Stop", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null,new object[]{"Done"});
                poll(f);
                Check(f.IsDisposed && File.ReadAllText(health).Contains("Session ended"), "clean shutdown");
            }
            MethodInfo onClose = null, afterClose = null;
            foreach (var method in pageType.GetMethods(Private))
            {
                if (method.Name.EndsWith(".OnClose")) onClose = method;
                if (method.Name.EndsWith(".AfterClose")) afterClose = method;
            }
            foreach (int reason in new int[] { -1, 0, 2, 3, 4, 5 })
            {
                var editor = FormatterServices.GetUninitializedObject(pageType);
                pageType.GetField("closeReason",Private).SetValue(editor,-1);
                pageType.GetField("hasDraft",Private).SetValue(editor,true);
                string session = file+"-"+reason+".tsv";
                pageType.GetField("draftFile",Private).SetValue(editor,checkpoint);
                writeDraft.Invoke(null,new object[]{checkpoint,root});
                trace.GetMethod("OpenStream",local).Invoke(null,new object[]{session});
                for(int i=1;i<=4;i++) change.Invoke(editor,new object[]{3,i});
                if (reason >= 0) onClose.Invoke(editor, new object[]{reason});
                afterClose.Invoke(editor, null);
                {
                    // Same input path as the actual monitor, with an isolated log per case.
                    using (Form replay = (Form)Activator.CreateInstance(monitor,Private,null,
                        new object[]{Process.GetCurrentProcess().Id,session},null))
                    {
                        poll(replay);
                        Check(reason == 2 ? replay.IsDisposed :
                            label(replay,"health") == "Editor closed" &&
                            label(replay,"count") == "4 selected" &&
                            label(replay,"detail").Contains("Draft available"),
                            "four-selection close reason " + reason);
                    }
                }
                Check(File.Exists(checkpoint) == (reason != 2), "draft retention for reason "+reason);
                File.Delete(checkpoint);
                File.Delete(session);
                File.Delete(Path.ChangeExtension(session,"health.log"));
            }
            File.Delete(file);
            File.Delete(health);
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
