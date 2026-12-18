using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using SW2URDF.UI;
using SW2URDF.URDF;
using SW2URDF.URDFExport;
using SW2URDF.URDFExport.CSV;

internal static class ExportChecks
{
    private static void Assert(bool ok, string test)
    {
        if (!ok) throw new Exception(test);
        Console.WriteLine("PASS " + test);
    }

    private static void Reject(Action work,string name)
    {
        try { work(); }
        catch (IOException) { Assert(true,name); return; }
        catch (InvalidDataException) { Assert(true,name); return; }
        throw new Exception("Unexpected success: " + name);
    }

    internal static void Run(string dir)
    {
        var test = Path.Combine(dir,"export-test-" + Guid.NewGuid());
        Directory.CreateDirectory(test);
        try
        {
            var node = new LinkNode();
            var j = node.Link.Joint;
            j.Name = "elbow"; j.Type = "revolute"; j.Parent.Name = "base"; j.Child.Name = "arm";
            j.Limit.Lower = j.Limit.Upper = j.Limit.Effort = j.Limit.Velocity = 0;
            var issues = JointReview.Check(node,j.Type,JointReview.Values(j)).ToList();
            Assert(issues.Count(i=>!i.Warning)==1 && issues.Count(i=>i.Warning)==3,"zero axis and three limit warnings");
            Assert(!JointReview.Check(node,"fixed",JointReview.Values(j)).Any(),"fixed joint exemption");
            Assert(!JointReview.Number("NaN",out _) && !JointReview.Number("1,4",out _) &&
                JointReview.Number("-5e-3",out _),"numeric input checks");
            Assert(ExportHelper.ResolveType("revolute","fixed")=="revolute" &&
                ExportHelper.ResolveType("Automatically Detect","continuous")=="continuous","manual joint type preserved");
            j.AxisName="Axis1";
            Assert(JointReview.Check(node,"fixed",JointReview.Values(j)).Single().Warning,"fixed joint with selected axis flagged");
            j.AxisName=null;
            using (var blank = new TextBox())
            {
                j.Limit.SetRequired(true);
                j.Limit.SetValues(blank,blank,blank,blank);
                Assert(j.Limit.ReviewValues().All(string.IsNullOrEmpty),"blank limits stay missing");
            }
            var unit = ExportHelper.AxisDirection(new double[]{0,0,-3,0,0,1});
            Assert(unit[2] == -1 && !JointReview.Direction(new double[3]),"axis normalization preserves sign");
            j.Axis.SetXYZ(unit);
            j.Limit.Lower = 1; j.Limit.Upper = -1;
            Assert(JointReview.Check(node,j.Type,JointReview.Values(j)).Any(i=>!i.Warning),"inverted bounds rejected");
            j.Limit.Lower = -1; j.Limit.Upper = 1; j.Limit.Effort = 2; j.Limit.Velocity = 0.3;
            Assert(!JointReview.Check(node,j.Type,JointReview.Values(j)).Any(),"valid joint");
            var robot = new Robot();
            robot.BaseLink.Name = "base"; node.Link.Name = "arm";
            robot.BaseLink.Children.Add(node.Link);
            string csv = Path.Combine(test,"robot.csv");
            ImportExport.WriteRobotToCSV(robot,csv);
            var rows = File.ReadAllLines(csv);
            int child = Array.IndexOf(rows[0].Split(','),"Child");
            Assert(child >= 0 && rows[2].Split(',')[child]=="arm","CSV child name");
            var yaml = new URDFPackage("testbot",test);
            yaml.CreateDirectories(false);
            yaml.CreateConfigYAML(robot.GetJointNames(false));
            Assert(File.ReadAllText(yaml.WindowsConfigYAML).Trim()=="controller_joint_names: ['elbow']","no empty controller name");
            string urdf=Path.Combine(test,"robot.urdf");
            string xml = "<robot name='robot'><link name='a'/><link name='b'/><joint name='j' type='revolute'><parent link='a'/><child link='b'/><axis xyz='0 0 1'/></joint></robot>";
            File.WriteAllText(urdf,xml);
            PackageOutput.Validate(urdf,test,true);
            File.WriteAllText(urdf,xml.Replace("0 0 1","0 0 0"));
            Reject(()=>PackageOutput.Validate(urdf,test,true),"zero direction in written URDF");
            File.WriteAllText(urdf,xml.Replace("child link='b'","child link='a'"));
            Reject(()=>PackageOutput.Validate(urdf,test,true),"disconnected cycle");
            File.WriteAllText(urdf,xml.Replace("<link name='a'/>","<link name='a'><mesh filename='package://robot/meshes/m.STL'/></link>"));
            Reject(()=>PackageOutput.Validate(urdf,test,true),"missing mesh");
            PackageOutput.Validate(urdf,test,false);
            var bytes = new byte[134]; bytes[80]=1;
            Directory.CreateDirectory(Path.Combine(test,"meshes"));
            var mesh = Path.Combine(test,"meshes","m.STL");
            File.WriteAllBytes(mesh,bytes);
            PackageOutput.Validate(urdf,test,true);
            File.WriteAllBytes(mesh,bytes.Take(90).ToArray());
            Reject(()=>PackageOutput.CheckMesh(mesh),"truncated STL");
            Reject(()=>PackageOutput.SafeName("../bad"),"unsafe mesh path");
            var folder = Directory.CreateDirectory(Path.Combine(test,"robot")).FullName;
            var a=Path.Combine(folder,"a"); var b=Path.Combine(folder,"b");
            File.WriteAllText(a,"previous");
            Directory.CreateDirectory(b);
            using (var batch = new PackageOutput(test,"robot"))
            {
                File.WriteAllText(Path.Combine(batch.Staging,"robot","a"),"new");
                File.WriteAllText(Path.Combine(batch.Staging,"robot","b"),"new");
                Reject(batch.Publish,"simulated interrupted package update");
            }
            Assert(File.ReadAllText(a)=="previous","restored previous output after failure");
            using (var batch = new PackageOutput(test,"robot"))
            {
                File.WriteAllText(Path.Combine(batch.Staging,"robot","a"),"updated");
                batch.Publish();
            }
            Assert(File.ReadAllText(a)=="updated" && Directory.Exists(b) &&
                Directory.GetDirectories(test,"robot.backup-*").Any(d=>File.Exists(Path.Combine(d,"a"))),
                "update keeps backup and unrelated content");
            RenderReview(dir);
        }
        finally { Directory.Delete(test,true); }
    }

    private static void RenderReview(string dir)
    {
        using (var form = new AssemblyExportForm())
        {
            // Exercise the actual designer and review controls without a CAD document.
            var flags = BindingFlags.Instance|BindingFlags.NonPublic;
            var type=typeof(AssemblyExportForm);
            var tree=(TreeView)type.GetField("treeViewJointTree",flags).GetValue(form);
            form.Load -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler),form,type.GetMethod("AssemblyExportFormLoad",flags));
            tree.AfterSelect -= (TreeViewEventHandler)Delegate.CreateDelegate(typeof(TreeViewEventHandler),form,type.GetMethod("TreeViewJointtreeAfterSelect",flags));
            form.Opacity = 0; form.ShowInTaskbar = false;
            form.Show(); Application.DoEvents();
            var n = new LinkNode { Text="elbow_joint" };
            n.Link.Joint.Name=n.Text; n.Link.Joint.Type="revolute";
            tree.Nodes.Add(n);
            tree.SelectedNode=n;
            type.GetField("previouslySelectedNode",flags).SetValue(form,n);
            form.AutoUpdatingForm=true;
            form.Controls["textBoxJointName"].Text=n.Text;
            form.Controls["comboBoxJointType"].Text="revolute";
            var fields=(TextBox[])type.GetField("motion",flags).GetValue(form);
            foreach(var box in fields) box.Text="0";
            form.AutoUpdatingForm=false;
            type.GetMethod("RefreshReview",flags).Invoke(form,null);
            var list=(ListBox)type.GetField("issueList",flags).GetValue(form);
            Assert(list.Items.Count==4 && list.Visible,"live joint checklist rendered");
            var panel=list.Parent;
            using(var bitmap=new Bitmap(panel.Width,panel.Height))
            {
                panel.DrawToBitmap(bitmap,panel.ClientRectangle);
                bitmap.Save(Path.Combine(dir,"checklist.png"));
            }
            fields[2].Text="1"; fields[3].Text="-1"; fields[5].Text="10"; fields[6].Text="0.5";
            Assert(list.Items.Count==0,"review clears after live edits");
        }
    }
}
