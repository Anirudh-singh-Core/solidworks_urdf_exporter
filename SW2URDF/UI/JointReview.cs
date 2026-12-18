using SW2URDF.URDF;
using SW2URDF.URDFExport;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Color = System.Drawing.Color;

namespace SW2URDF.UI
{
    internal sealed class JointIssue
    {
        internal readonly LinkNode Node;
        internal readonly string Message;
        internal readonly int Field;
        internal readonly bool Warning;
        internal JointIssue(LinkNode node, string message, int field, bool warning = false)
        {
            Node = node; Message = message; Field = field; Warning = warning;
        }
        public override string ToString()
        {
            return (Warning ? "Review" : "Fix") + "  /  " + Node.Link.Joint.Name + "  /  " + Message;
        }
    }

    internal static class JointReview
    {
        internal static bool UsesAxis(string type)
        {
            return type == "prismatic" || type == "continuous" || type == "revolute" || type == "planar";
        }

        internal static bool Number(string value, out double result)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                && !double.IsNaN(result) && !double.IsInfinity(result);
        }

        internal static bool Direction(double[] xyz)
        {
            if (xyz == null || xyz.Length != 3) return false;
            double length2 = xyz.Sum(v => v * v);
            return length2 > 1e-20 && !double.IsInfinity(length2);
        }

        internal static IEnumerable<JointIssue> Check(LinkNode node, string type, string[] fields)
        {
            if (!UsesAxis(type))
            {
                if (type == "fixed" && !string.IsNullOrWhiteSpace(node.Link.Joint.AxisName)
                    && node.Link.Joint.AxisName != "None" && node.Link.Joint.AxisName != "Automatically Generate"
                    && !node.IsBaseNode)
                    yield return new JointIssue(node, "Named axis on a fixed joint. Check type", -1, true);
                if (type != "fixed" && type != "floating")
                    yield return new JointIssue(node, "Choose a joint type", -1);
                yield break;
            }
            var axis = new double[3];
            bool valid = true;
            for (int i = 0; i < 3; ++i)
                if (!Number(fields[i], out axis[i]))
                {
                    yield return new JointIssue(node, "Enter a number for axis " + "XYZ"[i], i);
                    valid = false;
                    break;
                }
            if (valid && !Direction(axis))
                yield return new JointIssue(node, "Select an axis or enter a direction", 0);
            bool bounded = type == "prismatic" || type == "revolute";
            if (!bounded && (type != "continuous" ||
                (string.IsNullOrWhiteSpace(fields[5]) && string.IsNullOrWhiteSpace(fields[6])))) yield break;
            double lower, upper;
            if (bounded)
            {
                if (!Number(fields[3], out lower) || !Number(fields[4], out upper))
                    yield return new JointIssue(node, "Enter lower and upper limits", 3);
                else if (lower > upper)
                    yield return new JointIssue(node, "Lower limit exceeds upper limit", 3);
                else if (lower == upper)
                    yield return new JointIssue(node, "Equal limits leave no travel", 3, true);
            }
            for (int i = 5; i <= 6; i++)
            {
                string label = i == 5 ? "effort" : "velocity";
                if (!Number(fields[i], out double value) || value < 0)
                    yield return new JointIssue(node, "Enter nonnegative " + label, i);
                else if (value == 0)
                    yield return new JointIssue(node, "Zero " + label + " limit", i, true);
            }
        }

        internal static string[] Values(Joint j)
        {
            return j.Axis.GetXYZ().Select(x => x.ToString("R", CultureInfo.InvariantCulture))
                .Concat(j.Limit.ReviewValues()).ToArray();
        }
    }

    public partial class AssemblyExportForm
    {
        private readonly Dictionary<Joint, string[]> edits = new Dictionary<Joint, string[]>();
        private readonly List<JointIssue> issues = new List<JointIssue>();
        private readonly ListBox issueList = new ListBox();
        private readonly Label summary = new Label();
        private TextBox[] motion;
        private bool filling;

        private void SetupReview()
        {
            Text = "SW2URDF R3   /   Assembly export";
            var tree = treeViewJointTree;
            int height = tree.Height / 3;
            tree.Height -= height;
            tree.HideSelection = false;
            var panel = new Panel { BackColor = Color.FromArgb(241,246,250),
                Bounds = new Rectangle(tree.Left, tree.Bottom + 6, tree.Width, height - 6) };
            summary.SetBounds(8, 0, panel.Width - 16, 30);
            summary.Font = new Font("Segoe UI", 9, FontStyle.Bold);
            summary.TextAlign = ContentAlignment.MiddleLeft;
            issueList.SetBounds(8, 31, panel.Width - 16, panel.Height - 57);
            issueList.Font = new Font("Segoe UI", 9);
            issueList.BorderStyle = BorderStyle.None;
            issueList.DrawMode = DrawMode.OwnerDrawFixed;
            issueList.ItemHeight = Math.Max(22,issueList.Font.Height+6);
            issueList.DrawItem += DrawIssue;
            issueList.HorizontalScrollbar = true;
            issueList.IntegralHeight = false;
            issueList.ForeColor = Color.FromArgb(24,44,65);
            issueList.BackColor = panel.BackColor;
            issueList.Click += (s,e) => GoToIssue(issueList.SelectedItem as JointIssue);
            issueList.KeyDown += (s,e) => { if (e.KeyCode == Keys.Enter) GoToIssue(issueList.SelectedItem as JointIssue); };
            var hint = new Label { Text = "Select an issue to edit its joint. Axis directions are normalized on Next.",
                ForeColor = Color.FromArgb(65,85,104), TextAlign = ContentAlignment.MiddleLeft };
            hint.SetBounds(8,panel.Height-26,panel.Width-16,26);
            panel.Controls.AddRange(new Control[] {summary, issueList, hint});
            Controls.Add(panel);
            panel.SendToBack();

            motion = new[] {textBoxAxisX,textBoxAxisY,textBoxAxisZ,textBoxLimitLower,
                textBoxLimitUpper,textBoxLimitEffort,textBoxLimitVelocity};
            foreach (var field in motion) field.TextChanged += (s,e) => RefreshReview();
            textBoxJointName.TextChanged += (s,e) => RefreshReview();
            comboBoxJointType.DropDownStyle = ComboBoxStyle.DropDownList;
            comboBoxJointType.SelectedIndexChanged += (s,e) => {
                if (AutoUpdatingForm || filling) return;
                UpdateUnits(comboBoxJointType.Text);
                if (JointReview.UsesAxis(comboBoxJointType.Text) &&
                    motion.Take(3).All(f => string.IsNullOrWhiteSpace(f.Text) || f.Text == "0"))
                    ReadSelectedAxis();
                RefreshReview();
            };
        }

        private void DrawIssue(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= issueList.Items.Count) return;
            var issue = (JointIssue)issueList.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var rect = e.Bounds;
            e.Graphics.FillRectangle(selected ? Brushes.LightSteelBlue : Brushes.White, rect);
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            var severity = issue.Warning ? Color.FromArgb(147,83,0) : Color.Firebrick;
            TextRenderer.DrawText(e.Graphics,issue.Warning ? "Review" : "Fix", e.Font,
                new Rectangle(rect.Left+4,rect.Top,54,rect.Height),severity,flags);
            string name = issue.Node == previouslySelectedNode ? textBoxJointName.Text : issue.Node.Link.Joint.Name;
            TextRenderer.DrawText(e.Graphics,name,e.Font,new Rectangle(rect.Left+60,rect.Top,100,rect.Height),
                Color.FromArgb(28,57,95),flags);
            TextRenderer.DrawText(e.Graphics,issue.Message,e.Font,
                new Rectangle(rect.Left+162,rect.Top,Math.Max(20,rect.Width-164),rect.Height),Color.FromArgb(38,51,65),flags);
            e.DrawFocusRectangle();
        }

        private void GoToIssue(JointIssue issue)
        {
            if (issue == null) return;
            treeViewJointTree.SelectedNode = issue.Node;
            issue.Node.EnsureVisible();
            if (issue.Field < 0) (issue.Field == -2 ? (Control)textBoxJointName : comboBoxJointType).Focus();
            else { motion[issue.Field].Focus(); motion[issue.Field].SelectAll(); }
        }

        private IEnumerable<LinkNode> AllJoints(TreeNodeCollection nodes)
        {
            foreach (LinkNode n in nodes)
            {
                yield return n;
                foreach (var c in AllJoints(n.Nodes)) yield return c;
            }
        }

        private void RefreshReview()
        {
            if (motion == null || AutoUpdatingForm || filling || panelLinkProperties.Visible) return;
            issues.Clear();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var n in AllJoints(treeViewJointTree.Nodes))
            {
                Joint j = n.Link.Joint;
                bool active = n == previouslySelectedNode;
                string name = active ? textBoxJointName.Text : j.Name;
                if (string.IsNullOrWhiteSpace(name) || !names.Add(name))
                    issues.Add(new JointIssue(n, "Enter a unique joint name", -2));
                string[] values;
                if (active) values = motion.Select(t => t.Text).ToArray();
                else if (!edits.TryGetValue(j, out values)) values = JointReview.Values(j);
                var found = JointReview.Check(n,active ? comboBoxJointType.Text : j.Type,values);
                issues.AddRange(found);
            }
            int errors = issues.Count(i => !i.Warning);
            summary.Text = issues.Count == 0 ? "Joint checks   /   Ready" :
                "Joint checks   /   " + errors + " to fix     " + (issues.Count - errors) + " to review";
            summary.ForeColor = errors > 0 ? Color.Firebrick : issues.Count > 0 ? Color.SaddleBrown : Color.Teal;
            issueList.BeginUpdate();
            issueList.Items.Clear();
            issueList.Items.AddRange(issues.OrderBy(i => i.Warning).Cast<object>().ToArray());
            issueList.HorizontalExtent = issues.Count == 0 ? 0 : Math.Max(0,issues.Max(i =>
                TextRenderer.MeasureText(i.Message,issueList.Font).Width) + 168);
            issueList.EndUpdate();
            for (int i=0; i<motion.Length; ++i)
            {
                JointIssue issue = issues.FirstOrDefault(x => x.Node == previouslySelectedNode && x.Field == i);
                motion[i].BackColor = issue == null ? SystemColors.Window :
                    issue.Warning ? Color.LemonChiffon : Color.MistyRose;
            }
        }

        private bool ReviewBeforeNext()
        {
            RefreshReview();
            var first = issues.FirstOrDefault(i => !i.Warning);
            if (first != null) { GoToIssue(first); return false; }
            if (issues.Count > 0 && MessageBox.Show(this,
                "The checklist has unresolved warnings about joint motion. Continue with these values?",
                "Review joint limits", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                GoToIssue(issues[0]); return false;
            }
            return true;
        }
    }
}
