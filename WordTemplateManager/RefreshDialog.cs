using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace WordTemplateManager
{
    public class RefreshSelection
    {
        public List<RelationshipInfo> Relationships;
        public HashSet<string> ExcludedNew;
        public HashSet<string> Removed;
        public int AddedRelationships;
        public int RemovedRelationships;
    }

    public class RefreshDialog : Form
    {
        const int MaxFieldLines = 15;

        static readonly Color Green = Color.FromArgb(16, 124, 16);
        static readonly Color Red = Color.FromArgb(196, 43, 28);
        static readonly Color Blue = Color.FromArgb(0, 95, 184);
        static readonly Color Gray = Color.FromArgb(110, 110, 110);

        /// <summary>One piece of a rich line: text drawn in its own colour and style.</summary>
        class Seg
        {
            public string Text; public Color Color; public FontStyle Style;
            public Seg(string t, Color c, FontStyle s = FontStyle.Regular) { Text = t; Color = c; Style = s; }
        }

        class Line
        {
            public string Icon; public Seg[] Segs;
            public override string ToString() => string.Concat(Segs.Select(s => s.Text));
        }

        readonly string entity;
        readonly List<FieldChange> changes;
        readonly string repair;
        readonly List<RelationshipInfo> rels;
        readonly HashSet<RelationshipInfo> checkedRels;
        readonly HashSet<RelationshipInfo> initial;
        readonly ImageList icons = new ImageList { ImageSize = new Size(26, 18), ColorDepth = ColorDepth.Depth32Bit };
        readonly ListBox fieldList = new ListBox { Dock = DockStyle.Top, SelectionMode = SelectionMode.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 20, BorderStyle = BorderStyle.FixedSingle };
        readonly TreeView relTree = new TreeView { Dock = DockStyle.Fill, CheckBoxes = true, HideSelection = false, DrawMode = TreeViewDrawMode.OwnerDrawText, ItemHeight = 22, ShowLines = false, FullRowSelect = false, ShowNodeToolTips = true };
        readonly TextBox filter = new TextBox { Dock = DockStyle.Top };
        readonly Panel relHeader;
        readonly FlowLayoutPanel relSummary;
        readonly FlowLayoutPanel buttons;
        readonly List<Control> fixedTop = new List<Control>();
        readonly Dictionary<FontStyle, Font> fonts = new Dictionary<FontStyle, Font>();
        bool updating;
        readonly bool createMode;

        public RefreshDialog(string entity, List<FieldChange> changes, List<RelationshipInfo> rels, HashSet<RelationshipInfo> existing, string repair = null, bool createMode = false)
        {
            this.createMode = createMode;
            this.entity = entity;
            this.changes = changes;
            this.rels = rels;
            this.repair = repair;
            checkedRels = new HashSet<RelationshipInfo>(existing);
            initial = new HashSet<RelationshipInfo>(existing);

            Text = createMode ? $"Create template - {entity}" : $"Refresh metadata - {entity}";
            Width = 860; StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9f);
            BackColor = Color.White;
            BuildIcons();

            var mine = changes.Where(c => c.Element == entity).ToList();
            var fieldHeader = createMode
                ? Header("Fields", entity, Note("every field of the table is included"))
                : Header("Fields", entity,
                    Chip("added", mine.Count(c => c.IsNew), Green), Chip("removed", mine.Count(c => !c.IsNew), Red),
                    Note("all changes are applied"));
            relSummary = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            relHeader = Header("Relationships", "checked ones are included; their fields follow the related table", relSummary);
            filter.Margin = new Padding(0, 4, 0, 4);
            SetCue(filter, "Filter by table, lookup or relationship name...");
            var gap = new Panel { Dock = DockStyle.Top, Height = 10 };

            var ok = new Button { Text = createMode ? "Create" : "Regenerate", DialogResult = DialogResult.OK, Width = 120, Height = 32, BackColor = Blue, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            ok.FlatAppearance.BorderSize = 0;
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90, Height = 32 };
            buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 46, Padding = new Padding(8), BackColor = Color.FromArgb(243, 243, 243) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            AcceptButton = ok; CancelButton = cancel;

            relTree.ImageList = icons;
            relTree.BorderStyle = BorderStyle.FixedSingle;

            // Last added docks outermost, so add bottom-up.
            var legend = BuildLegend();
            Controls.Add(relTree);
            Controls.Add(filter);
            Controls.Add(relHeader);
            Controls.Add(gap);
            Controls.Add(fieldList);
            Controls.Add(fieldHeader);
            Controls.Add(legend);
            Controls.Add(buttons);
            Padding = new Padding(10, 4, 10, 0);
            fixedTop.AddRange(new Control[] { fieldHeader, fieldList, gap, relHeader, filter, legend });

            fieldList.DrawItem += DrawField;
            relTree.DrawNode += DrawNode;
            relTree.AfterCheck += AfterCheck;
            relTree.AfterExpand += (s, e) => FitHeight();
            relTree.AfterCollapse += (s, e) => FitHeight();
            filter.TextChanged += (s, e) => { FillRelationships(); FitHeight(); };
            Shown += (s, e) => FitHeight();

            FillFields();
            FillRelationships();
            UpdateRelSummary();
            FitHeight();
        }

        Font F(FontStyle s)
        {
            if (!fonts.TryGetValue(s, out var f)) fonts[s] = f = new Font(Font, s);
            return f;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { foreach (var f in fonts.Values) f.Dispose(); icons.Dispose(); }
            base.Dispose(disposing);
        }

        // ---------- header ----------

        Panel BuildLegend()
        {
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(2, 5, 0, 0) };
            void Item(string key, string text, Color? back = null)
            {
                flow.Controls.Add(new PictureBox { Image = icons.Images[key], SizeMode = PictureBoxSizeMode.AutoSize, Margin = new Padding(0, 0, 0, 0), BackColor = Color.Transparent });
                flow.Controls.Add(new Label
                {
                    Text = text, AutoSize = true, ForeColor = Color.FromArgb(70, 70, 70), Font = new Font("Segoe UI", 8.25f),
                    Margin = new Padding(0, 2, 12, 0), BackColor = back ?? Color.Transparent, Padding = back == null ? Padding.Empty : new Padding(3, 0, 3, 0)
                });
            }
            Item("added", "New relationship", AddedBack);
            Item("removed", "Removed relationship", RemovedBack);
            Item("updated", "Fields changed");
            Item("same", "Up to date");
            Item("legacy", "Original format, unchanged");
            Item("kept", "Kept as-is");
            var p = new Panel { Dock = DockStyle.Bottom, Height = 28 };
            p.Controls.Add(flow);
            return p;
        }

        Panel Header(string title, string subtitle, params Control[] extra)
        {
            var p = new Panel { Dock = DockStyle.Top, Height = 30 };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(0, 5, 0, 0) };
            flow.Controls.Add(new Label { Text = title, AutoSize = true, Font = new Font("Segoe UI Semibold", 11f), ForeColor = Color.FromArgb(32, 32, 32), Margin = new Padding(0, 0, 4, 0) });
            flow.Controls.Add(new Label { Text = subtitle, AutoSize = true, ForeColor = Gray, Margin = new Padding(0, 3, 10, 0) });
            foreach (var c in extra) flow.Controls.Add(c);
            p.Controls.Add(flow);
            return p;
        }

        static Label Chip(string text, int n, Color c) => new Label
        {
            Text = $"{n} {text}", AutoSize = true, Padding = new Padding(6, 1, 6, 1), Margin = new Padding(0, 2, 6, 0),
            BackColor = n > 0 ? c : Color.FromArgb(225, 225, 225), ForeColor = n > 0 ? Color.White : Gray,
            Font = new Font("Segoe UI Semibold", 8.25f)
        };

        static Label Note(string text) => new Label { Text = text, AutoSize = true, ForeColor = Gray, Font = new Font("Segoe UI", 8.25f, FontStyle.Italic), Margin = new Padding(4, 4, 0, 0) };

        static void SetCue(TextBox box, string cue) =>
            box.HandleCreated += (s, e) => SendMessage(box.Handle, 0x1501, (IntPtr)1, cue); // EM_SETCUEBANNER

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        void UpdateRelSummary()
        {
            relSummary.SuspendLayout();
            foreach (Control c in relSummary.Controls) c.Dispose();
            relSummary.Controls.Clear();
            var updated = rels.Count(r => initial.Contains(r) && checkedRels.Contains(r) && Status(r, true).Icon == "updated");
            relSummary.Controls.Add(Chip("included", checkedRels.Count, Gray));
            if (createMode) { relSummary.ResumeLayout(); return; }
            relSummary.Controls.Add(Chip("new", checkedRels.Count(r => !initial.Contains(r)), Green));
            relSummary.Controls.Add(Chip("removed", initial.Count(r => !checkedRels.Contains(r)), Red));
            relSummary.Controls.Add(Chip("with field updates", updated, Gray));
            relSummary.ResumeLayout();
        }

        // ---------- icons ----------

        void BuildIcons()
        {
            icons.Images.Add("added", Badge(Green, "+"));
            icons.Images.Add("removed", Badge(Red, "\u2212"));
            icons.Images.Add("updated", Badge(Blue, "\u21BB"));
            icons.Images.Add("same", Badge(Color.FromArgb(160, 160, 160), "\u2713"));
            icons.Images.Add("off", Badge(Color.FromArgb(215, 215, 215), ""));
            icons.Images.Add("legacy", Badge(Color.FromArgb(96, 112, 132), "\u2261"));
            icons.Images.Add("kept", Badge(Color.FromArgb(96, 112, 132), "\u2022"));
            icons.Images.Add("repair", Badge(Blue, "!"));
            icons.Images.Add("ok", Badge(Color.FromArgb(96, 112, 132), "\u2713"));
            icons.Images.Add("1:N", KindTag(Blue, "1:N"));
            icons.Images.Add("N:1", KindTag(Blue, "N:1"));
            icons.Images.Add("N:N", KindTag(Blue, "N:N"));
            icons.Images.Add("existing", KindTag(Blue, "TPL"));
        }

        Bitmap Badge(Color c, string glyph)
        {
            var b = new Bitmap(icons.ImageSize.Width, icons.ImageSize.Height);
            using (var g = Graphics.FromImage(b))
            using (var br = new SolidBrush(c))
            using (var f = new Font("Segoe UI Symbol", 9f, FontStyle.Bold))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var r = new Rectangle(4, 1, 16, 16);
                g.FillEllipse(br, r);
                if (glyph.Length > 0)
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(glyph, f, Brushes.White, new RectangleF(r.X, r.Y + 0.5f, r.Width, r.Height), sf);
            }
            return b;
        }

        Bitmap KindTag(Color c, string text)
        {
            var b = new Bitmap(icons.ImageSize.Width, icons.ImageSize.Height);
            using (var g = Graphics.FromImage(b))
            using (var br = new SolidBrush(c))
            using (var f = new Font("Segoe UI", 6.75f, FontStyle.Bold))
            using (var path = new GraphicsPath())
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var r = new Rectangle(0, 2, 25, 14);
                const int d = 6;
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(br, path);
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(text, f, Brushes.White, r, sf);
            }
            return b;
        }

        // ---------- drawing ----------

        int DrawSegs(Graphics g, IEnumerable<Seg> segs, int x, Rectangle bounds, Color? force = null)
        {
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            foreach (var s in segs)
            {
                var f = F(s.Style);
                var w = TextRenderer.MeasureText(g, s.Text, f, new Size(int.MaxValue, bounds.Height), flags).Width;
                TextRenderer.DrawText(g, s.Text, f, new Rectangle(x, bounds.Y, w + 1, bounds.Height), force ?? s.Color, flags);
                x += w;
            }
            return x;
        }

        int MeasureSegs(IEnumerable<Seg> segs)
        {
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            return segs.Sum(s => TextRenderer.MeasureText(s.Text, F(s.Style), new Size(int.MaxValue, 100), flags).Width);
        }

        void DrawField(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var line = (Line)fieldList.Items[e.Index];
            var back = e.Index % 2 == 1 ? Color.FromArgb(248, 249, 251) : Color.White;
            using (var br = new SolidBrush(back)) e.Graphics.FillRectangle(br, e.Bounds);
            var x = e.Bounds.X + 4;
            if (line.Icon != null)
            {
                var img = icons.Images[line.Icon];
                e.Graphics.DrawImage(img, x, e.Bounds.Y + (e.Bounds.Height - img.Height) / 2);
                x += img.Width + 2;
            }
            DrawSegs(e.Graphics, line.Segs, x, e.Bounds);
        }

        void DrawNode(object sender, DrawTreeNodeEventArgs e)
        {
            if (e.Bounds.Width == 0 || e.Bounds.Height == 0) return;
            var segs = e.Node.Tag is NodeData d ? d.Segs : e.Node.Tag as Seg[];
            if (segs == null) { e.DrawDefault = true; return; }
            var nd = e.Node.Tag as NodeData;
            var selected = (e.State & TreeNodeStates.Selected) != 0 && relTree.Focused;
            var w = MeasureSegs(segs) + 6;
            var r = new Rectangle(e.Bounds.X, e.Bounds.Y, w, e.Bounds.Height);
            if (nd?.Back != null)
                using (var rb = new SolidBrush(nd.Back.Value))
                    e.Graphics.FillRectangle(rb, new Rectangle(e.Bounds.X, e.Bounds.Y, relTree.ClientSize.Width - e.Bounds.X, e.Bounds.Height));
            using (var br = new SolidBrush(selected ? Color.FromArgb(204, 228, 247) : nd?.Back ?? relTree.BackColor))
                e.Graphics.FillRectangle(br, r);
            DrawSegs(e.Graphics, segs, r.X + 2, r, nd?.Fore);
        }

        // ---------- fields ----------

        void FillFields()
        {
            fieldList.BeginUpdate();
            if (!string.IsNullOrEmpty(repair))
                fieldList.Items.Add(new Line { Icon = "repair", Segs = new[] { new Seg(repair, Blue, FontStyle.Bold) } });
            var mine = changes.Where(c => c.Element == entity).ToList();
            if (mine.Count == 0)
                fieldList.Items.Add(new Line { Icon = "ok", Segs = new[] { new Seg(createMode ? "All fields of this table are available in the new template. Choose the related tables below." : "No field changes - the template fields are up to date.", Gray, FontStyle.Italic) } });
            foreach (var c in mine.OrderBy(c => c.IsNew ? 0 : 1).ThenBy(c => c.Logical, StringComparer.Ordinal))
            {
                var segs = new List<Seg>();
                if (!string.IsNullOrEmpty(c.Display))
                {
                    segs.Add(new Seg(c.Display, Color.FromArgb(32, 32, 32), c.IsNew ? FontStyle.Bold : FontStyle.Bold | FontStyle.Strikeout));
                    segs.Add(new Seg($"  ({c.Logical})", Gray));
                }
                else segs.Add(new Seg(c.Logical, Color.FromArgb(32, 32, 32), c.IsNew ? FontStyle.Bold : FontStyle.Bold | FontStyle.Strikeout));
                segs.Add(new Seg(c.IsNew ? "   added" : "   removed", c.IsNew ? Green : Red, FontStyle.Italic));
                fieldList.Items.Add(new Line { Icon = c.IsNew ? "added" : "removed", Segs = segs.ToArray() });
            }
            fieldList.EndUpdate();
            fieldList.Height = fieldList.ItemHeight * Math.Min(MaxFieldLines, Math.Max(1, fieldList.Items.Count)) + 4;
        }

        // ---------- relationships ----------

        class RelStatus { public string Icon; public string Tag; public Color Color; }

        /// <summary>What happens to the relationship's element: added, removed, field updates, unchanged.</summary>
        RelStatus Status(RelationshipInfo r, bool on)
        {
            if (createMode) return on ? new RelStatus { Icon = "ok", Tag = "included", Color = Gray } : new RelStatus { Icon = "off" };
            var was = initial.Contains(r);
            if (!was) return on ? new RelStatus { Icon = "added", Tag = "will be added", Color = Green } : new RelStatus { Icon = "off" };
            if (!on) return new RelStatus { Icon = "removed", Tag = "will be removed with its fields", Color = Red };
            if (r.Preserved != null) return new RelStatus { Icon = "kept", Tag = "kept as-is", Color = Gray };
            var mine = changes.Where(c => string.Equals(c.Element, r.SchemaName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (mine.Any(c => c.Legacy)) return new RelStatus { Icon = "legacy", Tag = "original Dynamics format - unchanged", Color = Gray };
            int add = mine.Count(c => c.IsNew), rem = mine.Count(c => !c.IsNew);
            if (add + rem == 0) return new RelStatus { Icon = "same", Tag = "up to date", Color = Gray };
            var parts = new[] { add > 0 ? $"+{add} field(s)" : null, rem > 0 ? $"\u2212{rem} field(s)" : null }.Where(x => x != null);
            return new RelStatus { Icon = "updated", Tag = string.Join(", ", parts), Color = Blue };
        }

        /// <summary>"User (ownerid) - lk_x_createdby -> systemuser   [status]"</summary>
        Seg[] NodeSegs(RelationshipInfo r, RelStatus st)
        {
            var dark = Color.FromArgb(32, 32, 32);
            var segs = new List<Seg>();
            if (r.Preserved != null)
                segs.Add(new Seg(r.SchemaName, dark, FontStyle.Bold));
            else
            {
                segs.Add(new Seg(r.RelatedDisplay ?? r.RelatedEntity, dark, FontStyle.Bold));
                if (!string.IsNullOrEmpty(r.Lookup)) segs.Add(new Seg($" ({r.Lookup})", Blue));
                segs.Add(new Seg($"  -  {r.SchemaName}", Color.FromArgb(70, 70, 70)));
            }
            return segs.ToArray();
        }

        static readonly Color AddedBack = Color.FromArgb(226, 244, 228);
        static readonly Color RemovedBack = Color.FromArgb(252, 230, 227);

        void SetNode(TreeNode n, RelationshipInfo r, bool on)
        {
            var st = Status(r, on);
            var segs = NodeSegs(r, st);
            n.Text = string.Concat(segs.Select(s => s.Text));
            n.ImageKey = n.SelectedImageKey = st.Icon;
            n.Name = r.SchemaName;
            n.ToolTipText = (st.Tag != null ? st.Tag + "\r\n" : "") + (r.Preserved != null ? "Element in the template that matches no relationship in metadata" : $"{r.Kind}: {r.SchemaName} -> {r.RelatedEntity}");
            n.Tag = new NodeData { Rel = r, Segs = segs, Back = st.Icon == "added" ? AddedBack : st.Icon == "removed" ? RemovedBack : (Color?)null, Fore = st.Icon == "added" ? Green : st.Icon == "removed" ? Red : (Color?)null };
        }

        class NodeData { public RelationshipInfo Rel; public Seg[] Segs; public Color? Back, Fore; }

        void AfterCheck(object sender, TreeViewEventArgs e)
        {
            if (e.Node.Tag is NodeData d)
            {
                if (e.Node.Checked) checkedRels.Add(d.Rel); else checkedRels.Remove(d.Rel);
                SetNode(e.Node, d.Rel, e.Node.Checked);
                relTree.Invalidate();
            }
            if (updating) return;
            updating = true;
            try
            {
                foreach (TreeNode c in e.Node.Nodes) c.Checked = e.Node.Checked;
                if (e.Node.Parent != null)
                    e.Node.Parent.Checked = e.Node.Parent.Nodes.Cast<TreeNode>().All(n => n.Checked);
            }
            finally { updating = false; }
            foreach (TreeNode g in relTree.Nodes) SetGroupText(g);
            UpdateRelSummary();
        }

        void SetGroupText(TreeNode g)
        {
            var title = (string)g.ToolTipText;
            var sel = g.Nodes.Cast<TreeNode>().Count(n => n.Checked);
            var head = new[]
            {
                new Seg(title, Color.FromArgb(32, 32, 32), FontStyle.Bold),
                new Seg($"   {sel} of {g.Nodes.Count} included", Gray, FontStyle.Italic)
            };
            g.Text = string.Concat(head.Select(s => s.Text));
            g.Tag = head;
        }

        void FillRelationships()
        {
            updating = true;
            relTree.BeginUpdate();
            relTree.Nodes.Clear();
            var q = filter.Text.Trim();
            var groups = new[]
            {
                new[] { "1:N", "One-to-many" },
                new[] { "N:1", "Many-to-one" },
                new[] { "N:N", "Many-to-many" },
                new[] { "existing", "In template only - kept as-is" }
            };
            bool Match(string s) => (s ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (var g in groups)
            {
                var items = rels.Where(r => r.Kind == g[0] && (q.Length == 0 || Match(r.SchemaName) || Match(r.RelatedEntity) || Match(r.RelatedDisplay) || Match(r.Lookup)))
                                .OrderByDescending(r => checkedRels.Contains(r))
                                .ThenBy(r => r.RelatedDisplay ?? r.SchemaName, StringComparer.OrdinalIgnoreCase)
                                .ThenBy(r => r.SchemaName, StringComparer.OrdinalIgnoreCase).ToList();
                if (items.Count == 0) continue;
                var sel = items.Count(r => checkedRels.Contains(r));
                var gn = new TreeNode { ImageKey = g[0], SelectedImageKey = g[0], ToolTipText = g[1] };
                relTree.Nodes.Add(gn);
                foreach (var r in items)
                {
                    var on = checkedRels.Contains(r);
                    var n = new TreeNode { Checked = on };
                    SetNode(n, r, on);
                    gn.Nodes.Add(n);
                }
                SetGroupText(gn);
                gn.Checked = sel == items.Count;
                if (q.Length > 0 || sel > 0) gn.Expand();
            }
            relTree.EndUpdate();
            updating = false;
        }

        // ---------- sizing / result ----------

        static int VisibleNodes(TreeNodeCollection nodes)
        {
            var n = 0;
            foreach (TreeNode t in nodes)
                n += 1 + (t.IsExpanded ? VisibleNodes(t.Nodes) : 0);
            return n;
        }

        /// <summary>Sizes the form to its content (no empty space), capped at the screen's working area.</summary>
        void FitHeight()
        {
            var treeH = relTree.ItemHeight * Math.Max(3, VisibleNodes(relTree.Nodes)) + 6;
            var wanted = fixedTop.Sum(c => c.Height) + treeH + buttons.Height + Padding.Vertical;
            var chrome = Height - ClientSize.Height;
            var screen = Screen.FromControl(this).WorkingArea;
            var h = Math.Min(wanted + chrome, screen.Height);
            if (h == Height) return;
            Height = h;
            if (Visible && Bottom > screen.Bottom) Top = Math.Max(screen.Top, screen.Bottom - Height);
        }

        public int AddedRelationships => checkedRels.Count(r => !initial.Contains(r));
        public int RemovedRelationships => initial.Count(r => !checkedRels.Contains(r));

        public RefreshSelection Selection => new RefreshSelection
        {
            Relationships = rels.Where(r => checkedRels.Contains(r)).ToList(),
            ExcludedNew = new HashSet<string>(),
            Removed = new HashSet<string>(changes.Where(c => !c.IsNew && !c.Legacy).Select(c => c.Key)),
            AddedRelationships = AddedRelationships,
            RemovedRelationships = RemovedRelationships
        };
    }
}
