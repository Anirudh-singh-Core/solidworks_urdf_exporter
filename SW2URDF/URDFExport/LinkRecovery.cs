using SolidWorks.Interop.sldworks;
using SW2URDF.URDF;
using SW2URDF.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace SW2URDF.URDFExport
{
    // Data-only checkpoint. Do not write to the model during selection.
    internal static class LinkDraft
    {
        internal static string Key(string value)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                    value.ToUpperInvariant()))).Replace("-", "");
        }

        internal static void Write(string path, Link link)
        {
            string temp = path + "." + Guid.NewGuid() + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    new DataContractSerializer(typeof(Link)).WriteObject(stream, link);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static LinkNode Read(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                var link = (Link)new DataContractSerializer(typeof(Link)).ReadObject(stream);
                return new LinkNode(link.Clone());
            }
        }
    }

    public sealed partial class ExportPropertyManager
    {
        private string draftFile, journalFile;
        private Timer debounce;
        private int expectedCount = -1;
        private bool checkpointing, hasDraft, hasJournal;
        private readonly Dictionary<Component2, byte[]> ids = new Dictionary<Component2, byte[]>();

        private LinkNode OfferRecovery(LinkNode saved)
        {
            try
            {
                string path = ActiveSWModel.GetPathName();
                if (string.IsNullOrWhiteSpace(path)) return saved;
                string dir = Path.Combine(System.Environment.GetFolderPath(
                    System.Environment.SpecialFolder.LocalApplicationData), "SW2URDF", "Recovery");
                Directory.CreateDirectory(dir);
                string config = ActiveSWModel.ConfigurationManager.ActiveConfiguration.Name;
                draftFile = Path.Combine(dir, LinkDraft.Key(path + "\n" + config) + ".xml");
                journalFile = Path.Combine(dir, LinkDraft.Key(path) + ".picks");
                if (File.Exists(draftFile))
                {
                    string stamp = File.GetLastWriteTime(draftFile).ToString("g");
                    if (MessageBox.Show("Resume the local link draft from " + stamp +
                        " for this assembly and configuration?\n\nChoose No to use the model configuration.",
                        "Recover URDF links", MessageBoxButtons.YesNo) == DialogResult.Yes)
                    {
                        var recovered = LinkDraft.Read(draftFile);
                        hasDraft = true;
                        SessionTrace.Note("Draft loaded", stamp);
                        return recovered;
                    }
                }
                else if (saved == null && File.Exists(journalFile))
                {
                    // Optional one-time list from a previous session's SOLIDWORKS journal.
                    var names = File.ReadAllLines(journalFile);
                    if (names.Length == 0 || names.Length > 1000) return saved;
                    if (MessageBox.Show("Restore the previous base_link selections from the local journal?\n\n" +
                        string.Join(", ", names), "Recover URDF selections", MessageBoxButtons.YesNo)
                        != DialogResult.Yes) return saved;
                    var root = CreateEmptyNode(null);
                    foreach (string name in names)
                    {
                        Component2 component = ((AssemblyDoc)ActiveSWModel).GetComponentByName(name);
                        if (component == null) throw new InvalidDataException("Component missing: " + name);
                        root.Link.SWComponentPIDs.Add(PersistentId(component));
                    }
                    hasJournal = true;
                    SessionTrace.Note("Journal selections found", "base_link", names.Length);
                    return root;
                }
            }
            catch (Exception ex)
            {
                SessionTrace.Fail("Recovery unavailable", ex);
                logger.Warn("Cannot load draft. Using the model configuration.", ex);
                MessageBox.Show("Cannot load the local URDF draft. Using the model configuration.\n" + ex.Message);
            }
            return saved;
        }

        private byte[] PersistentId(Component2 component)
        {
            if (!ids.TryGetValue(component, out byte[] pid))
            {
                pid = CommonSwOperations.SaveSWComponent(ActiveSWModel, component);
                if (pid == null || pid.Length == 0) throw new InvalidDataException("Missing component ID");
                ids.Add(component, pid);
            }
            return pid;
        }

        private Link Snapshot(LinkNode node, Link parent)
        {
            var copy = new Link();
            copy.SetElement(node.Link);
            copy.Name = node.Name;
            copy.Parent = parent;
            copy.SWComponentPIDs = node.Link.SWComponents.ConvertAll(PersistentId);
            foreach (LinkNode child in node.Nodes) copy.Children.Add(Snapshot(child, copy));
            return copy;
        }

        private void BeginRecovery()
        {
            if (draftFile == null || pageClosed) return;
            debounce = new Timer { Interval = 450 };
            debounce.Tick += SaveDraft;
            if (hasJournal && previouslySelectedNode != null) QueueDraft(previouslySelectedNode.Link.SWComponents.Count);
        }

        private void QueueDraft(int count = -1)
        {
            if (debounce == null || pageClosed || automaticallySwitched || checkpointing) return;
            expectedCount = count;
            debounce.Stop();
            debounce.Start();
        }

        // Only timer ticks on the SOLIDWORKS UI thread may touch the COM objects here.
        private void SaveDraft(object sender, EventArgs args)
        {
            if (debounce == null) return;
            debounce.Stop();
            if (pageClosed || restoreFailed || automaticallySwitched || exporting ||
                checkpointing || previouslySelectedNode == null || Tree.Nodes.Count == 0) return;
            checkpointing = true;
            try
            {
                if (!ReferenceEquals(ActiveSWModel, (ModelDoc2)swApp.ActiveDoc)) return;
                if (expectedCount >= 0 && PMSelection.ItemCount != expectedCount)
                {
                    SessionTrace.Note("Draft skipped", "Selection changed before checkpoint");
                    return;
                }
                SaveActiveNode();
                int count = previouslySelectedNode.Link.SWComponents.Count;
                if (count != PMSelection.ItemCount) return;
                var draft = Snapshot((LinkNode)Tree.Nodes[0], null);
                LinkDraft.Write(draftFile, draft);
                hasDraft = true;
                SessionTrace.Note("Draft saved locally", activeLinkName, count);
            }
            catch (Exception ex)
            {
                SessionTrace.Fail("Saving local draft", ex);
                logger.Warn("Local checkpoint failed", ex);
            }
            finally { checkpointing = false; }
        }

        internal void StopRecovery()
        {
            if (debounce != null) debounce.Dispose();
            debounce = null;
            ids?.Clear();
        }

        private void ClearDraft()
        {
            try
            {
                if (hasDraft) File.Delete(draftFile);
                if (hasJournal) File.Delete(journalFile);
            }
            catch (Exception ex) { SessionTrace.Fail("Clearing local draft", ex); }
        }
    }
}
