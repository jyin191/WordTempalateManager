using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using McTools.Xrm.Connection;
using Microsoft.Xrm.Sdk;
using XrmToolBox.Extensibility;
using Label = System.Windows.Forms.Label;

namespace WordTemplateManager
{
    public class WordTemplateManagerControl : MultipleConnectionsPluginControlBase
    {
        static readonly Color Blue = Color.FromArgb(0, 95, 184);
        static readonly Color Green = Color.FromArgb(16, 124, 16);
        static readonly Color Teal = Color.FromArgb(0, 120, 128);
        static readonly Color Amber = Color.FromArgb(202, 128, 0);
        static readonly Color Purple = Color.FromArgb(118, 64, 166);
        static readonly Color Gray = Color.FromArgb(110, 110, 110);
        static readonly Color Soft = Color.FromArgb(243, 243, 243);

        readonly ListView list = new BufferedListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, OwnerDraw = true, BorderStyle = BorderStyle.None, BackColor = Color.White };
        readonly TextBox search = new TextBox();
        readonly Label clearSearch = new Label { Text = "\u2715", Visible = false, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.FromArgb(110, 110, 110), BackColor = Color.White, Font = new Font("Segoe UI Symbol", 8f) };
        readonly ComboBox entityFilter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Color.White };
        readonly CheckBox backup = new CheckBox { Text = "Backup before overwrite", Checked = true, AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
        readonly TextBox backupFolder = new TextBox { Width = 320, Margin = new Padding(3, 4, 3, 0) };
        const string RepoUrl = "https://github.com/jyin191/WordTempalateManager";
        readonly LinkLabel repoLink = new LinkLabel { Text = "GitHub: docs, issues && updates", AutoSize = true, Margin = new Padding(24, 8, 0, 0), LinkColor = Color.FromArgb(0, 95, 184) };
        readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleLeft, BackColor = Soft, ForeColor = Gray, Padding = new Padding(10, 0, 0, 0) };
        readonly Button btnRefresh = new Button { Text = "Refresh metadata" };
        readonly Button btnUpload = new Button { Text = "Upload" };
        readonly Button btnDownload = new Button { Text = "Download" };
        readonly Button btnEdit = new Button { Text = "Edit locally" };
        readonly Button btnCreate = new Button { Text = "Create \u25BE" };
        readonly ContextMenuStrip createMenu = new ContextMenuStrip();
        readonly Button btnCopy = new Button { Text = "Copy" };
        readonly Button btnDelete = new Button { Text = "Delete" };
        readonly Button btnDeploy = new Button { Text = "Deploy \u25BE" };
        readonly ToolTip tips = new ToolTip { InitialDelay = 400 };
        readonly Dictionary<Button, Image[]> buttonImages = new Dictionary<Button, Image[]>();
        readonly Dictionary<FontStyle, Font> fonts = new Dictionary<FontStyle, Font>();

        List<Entity> all = new List<Entity>();
        sealed class LocalEdit { public string Path, Hash; public DateTime Started; public bool SeenOpen; public string Stamp; public bool Changed; }
        readonly Dictionary<Guid, LocalEdit> locals = new Dictionary<Guid, LocalEdit>();
        static readonly TimeSpan LocalEditLifetime = TimeSpan.FromDays(7);
        static string PendingFile => Path.Combine(Path.GetTempPath(), "WordTemplateManager", "pending.txt");

        public WordTemplateManagerControl()
        {
            Font = new Font("Segoe UI", 9f);
            backupFolder.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WordTemplateBackups");

            var btnLoad = MakeButton(new Button { Text = "Load" }, "\u27F3", Blue, true, "Load the Word templates from the connected organization");
            var btnBrowse = new Button { Text = "...", AutoSize = true, FlatStyle = FlatStyle.System, Margin = new Padding(3, 3, 3, 0) };

            MakeButton(btnRefresh, "\u21BB", Blue, true, "Compare the template with the current Dataverse metadata and regenerate its embedded fields and relationships");
            MakeButton(btnEdit, "\u270E", Teal, true, "Open the template in Word; when you save changes, a banner offers to upload them");
            MakeButton(btnDownload, "\u2193", Gray, false, "Save the selected template to disk");
            MakeButton(btnUpload, "\u2191", Gray, false, "Replace the selected template with a .docx file from disk");
            MakeButton(btnCreate, "+", Gray, false, "Create a new template: from blank (choose a table and relationships) or from a .docx file");
            MakeButton(btnCopy, "\u29C9", Gray, false, "Duplicate the selected template under a new name");
            MakeButton(btnDeploy, "\u21E8", Gray, false, "Copy the selected template to another environment, keeping its ID and fixing the embedded entity type code for that environment");
            MakeButton(btnDelete, "\u2715", Color.FromArgb(196, 43, 28), false, "Delete the selected template from the organization (a backup is saved first if backup is on)");

            Control Divider() => new Label { Width = 1, Height = 26, BackColor = Color.FromArgb(215, 215, 215), Margin = new Padding(4, 5, 8, 0) };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(6, 4, 6, 4), BackColor = Color.White };
            actions.Controls.AddRange(new Control[] { btnLoad, Divider(), btnRefresh, btnEdit, Divider(), btnDownload, btnUpload, btnCreate, btnCopy, btnDeploy, btnDelete });
            var settingsBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 32, WrapContents = false, Padding = new Padding(8, 0, 0, 0), BackColor = Soft };
            backup.Margin = new Padding(3, 6, 3, 0);
            settingsBar.Controls.AddRange(new Control[] { backup, new Label { Text = "Backup folder", AutoSize = true, ForeColor = Gray, Margin = new Padding(14, 8, 0, 0) }, backupFolder, btnBrowse, repoLink });
            var settings = new Panel { Dock = DockStyle.Top, Height = 0 };            var rule = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Color.FromArgb(225, 225, 225) };

            list.Columns.Add("Template", 300);
            list.Columns.Add("Entity", 190);
            list.Columns.Add("Status", 100);
            list.Columns.Add("Created by", 160);
            list.Columns.Add("Modified", 170);
            list.SmallImageList = new ImageList { ImageSize = new Size(1, 30) };
            list.DrawColumnHeader += DrawHeader;
            list.DrawItem += (s, e) => { };
            list.DrawSubItem += DrawCell;
            list.ColumnWidthChanged += (s, e) => PositionFilters();
            list.Resize += (s, e) => FillLastColumn();

            // Filters live in a row directly above the list, each aligned with the column it filters.
            filterRow = new Panel { Dock = DockStyle.Top, Height = 32, BackColor = Soft };
            SetCue(search, "Filter by name or entity...");
            filterRow.Controls.AddRange(new Control[] { search, entityFilter, clearSearch });
            entityFilter.Items.Add("All entities");
            entityFilter.SelectedIndex = 0;
            PositionFilters();

            BuildBanner();
            home = new Panel { Dock = DockStyle.Fill };
            home.Controls.Add(list);
            home.Controls.Add(filterRow);
            home.Controls.Add(banner);
            home.Controls.Add(settingsBar);
            home.Controls.Add(status);
            home.Controls.Add(rule);
            home.Controls.Add(actions);
            Controls.Add(home);
            SetStatus("Connect to an organization, then click Load templates.");

            btnLoad.Click += (s, e) => ExecuteMethod(LoadTemplates);
            search.TextChanged += (s, e) => { clearSearch.Visible = search.Text.Length > 0; ApplyFilter(); };
            clearSearch.Click += (s, e) => { search.Clear(); search.Focus(); };
            search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { search.Clear(); e.SuppressKeyPress = true; } };
            entityFilter.SelectedIndexChanged += (s, e) => ApplyFilter();
            list.SelectedIndexChanged += (s, e) => UpdateButtons();
            btnBrowse.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog { SelectedPath = backupFolder.Text })
                    if (d.ShowDialog() == DialogResult.OK) backupFolder.Text = d.SelectedPath;
            };
            btnDownload.Click += (s, e) => DoDownload();
            btnUpload.Click += (s, e) => DoUpload();
            btnRefresh.Click += (s, e) => DoRefreshMetadata();
            btnEdit.Click += (s, e) => DoEditLocally();
            createMenu.Items.Add("From blank - pick a table and related tables...", null, (s, e) => EnsureTables(DoCreateBlank));
            createMenu.Items.Add("From a .docx file you upload...", null, (s, e) => EnsureTables(DoCreate));
            btnCreate.Click += (s, e) => createMenu.Show(btnCreate, new Point(0, btnCreate.Height));
            btnCopy.Click += (s, e) => DoCopy();
            btnDelete.Click += (s, e) => DoDelete();
            btnDeploy.Click += (s, e) => ShowDeployMenu();
            repoLink.LinkClicked += (s, e) => Process.Start(new ProcessStartInfo(RepoUrl) { UseShellExecute = true });
            LoadPending();
            UpdateButtons();
            var poll = new Timer { Interval = 2000 };
            poll.Tick += (s, e) => UpdateButtons();
            poll.Start();
        }

        Entity Selected => list.SelectedItems.Count == 1 ? (Entity)list.SelectedItems[0].Tag : null;

        void UpdateButtons()
        {
            var has = Selected != null && Service != null;
            btnRefresh.Enabled = btnUpload.Enabled = btnDownload.Enabled = btnEdit.Enabled = has;
            btnCopy.Enabled = btnDelete.Enabled = btnDeploy.Enabled = has;
            btnCreate.Enabled = Service != null;
            // Repaint only when a local-edit marker changed, so the timer doesn't make the list flicker.
            SweepLocalEdits();
            var sig = string.Join("|", locals.Keys.Select(k => k + (HasSavedLocalEdit(k) ? "1" : "0")));
            UpdateBanner();
            if (sig != markerSignature) { markerSignature = sig; list.Invalidate(); FitNameColumn(); }
        }

        Panel home;

        string markerSignature = "";

        Panel banner;
        Label bannerText, bannerStep;
        Button bannerBtn, discardBtn;
        Panel bannerStrip;
        Guid bannerId;

        void BuildBanner()
        {
            banner = new Panel { Dock = DockStyle.Top, Height = 52, Visible = false, BackColor = Color.FromArgb(232, 241, 251), Padding = new Padding(12, 0, 12, 0) };
            bannerBtn = new Button { Text = "Upload local edits", Dock = DockStyle.Right, Width = 150, FlatStyle = FlatStyle.Flat, BackColor = Blue, ForeColor = Color.White, Font = F(FontStyle.Bold), Cursor = Cursors.Hand };
            bannerBtn.FlatAppearance.BorderSize = 0;
            bannerBtn.Click += (s, e) => PushFromBanner();
            discardBtn = new Button { Text = "Discard", Dock = DockStyle.Right, Width = 80, FlatStyle = FlatStyle.Flat, BackColor = Color.White, ForeColor = Color.FromArgb(70, 70, 70), Cursor = Cursors.Hand };
            discardBtn.FlatAppearance.BorderColor = Color.FromArgb(200, 200, 200);
            discardBtn.Click += (s, e) => DiscardLocal(bannerId, true);
            bannerText = new Label { AutoSize = false, Dock = DockStyle.Top, Height = 28, Font = new Font("Segoe UI Semibold", 10f), ForeColor = Color.FromArgb(32, 32, 32), TextAlign = ContentAlignment.BottomLeft };
            bannerStep = new Label { AutoSize = false, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(70, 70, 70), TextAlign = ContentAlignment.TopLeft };
            var left = new Panel { Dock = DockStyle.Fill };
            left.Controls.Add(bannerStep); left.Controls.Add(bannerText);
            bannerStrip = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = Blue };
            banner.Controls.Add(left); banner.Controls.Add(discardBtn); banner.Controls.Add(bannerBtn); banner.Controls.Add(bannerStrip);
        }

        void PushFromBanner()
        {
            foreach (ListViewItem it in list.Items)
                if (((Entity)it.Tag).Id == bannerId) { it.Selected = true; break; }
            DoPushLocalEdits();
        }

        // Guides the user through the edit-locally steps for the selected (or most recent) edited template.
        void UpdateBanner()
        {
            var id = Selected != null && locals.ContainsKey(Selected.Id) ? Selected.Id : locals.Keys.FirstOrDefault();
            var tpl = id == Guid.Empty ? null : all.FirstOrDefault(x => x.Id == id);
            if (tpl == null) { banner.Visible = false; return; }
            var name = tpl.GetAttributeValue<string>("name");
            var saved = HasSavedLocalEdit(id);
            bannerId = id;
            bannerText.Text = saved ? $"\u2714  Changes saved to \u201C{name}\u201D - ready to upload" : $"\u270E  Editing \u201C{name}\u201D in Word";
            bannerStep.Text = saved ? "Next: click Upload local edits (a backup is taken first)." : "Next: make your changes in Word and save (Ctrl+S). If you make no changes, just close Word - this notice clears itself.";
            bannerBtn.Enabled = saved;
            bannerBtn.BackColor = saved ? Green : Lighten(Green, 0.6f);
            bannerStrip.BackColor = saved ? Green : Gray;
            banner.BackColor = saved ? Color.FromArgb(230, 244, 232) : Color.FromArgb(240, 240, 240);
            if (saved) bannerStep.Text += "  Kept " + LocalEditLifetime.TotalDays + " days if not uploaded.";
            banner.Visible = true;
        }

        sealed class BufferedListView : ListView
        {
            public BufferedListView() { DoubleBuffered = true; SetStyle(ControlStyles.EnableNotifyMessage, true); }
            protected override void OnNotifyMessage(Message m)
            {
                if (m.Msg != 0x14) base.OnNotifyMessage(m); // swallow WM_ERASEBKGND
            }
        }

        // ---------- look and feel ----------

        static Control Wrap(Control c) { c.Margin = new Padding(3, 5, 3, 0); return c; }

        Panel filterRow;

        static void SetCue(TextBox box, string cue) =>
            box.HandleCreated += (s, e) => SendMessage(box.Handle, 0x1501, (IntPtr)1, cue); // EM_SETCUEBANNER

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        static Bitmap Glyph(Color c, string glyph, int size, Color? glyphColor = null, float scale = 0.6f)
        {
            var b = new Bitmap(size, size);
            using (var g = Graphics.FromImage(b))
            using (var br = new SolidBrush(c))
            using (var gb = new SolidBrush(glyphColor ?? Color.White))
            using (var f = new Font("Segoe UI Symbol", size * scale, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.FillEllipse(br, 1, 1, size - 3, size - 3);
                g.DrawString(glyph, f, gb, new RectangleF(0, 0.5f, size, size), sf);
            }
            return b;
        }

        Button MakeButton(Button b, string glyph, Color color, bool primary, string tip)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.MinimumSize = new Size(0, 32);
            b.Padding = new Padding(6, 0, 8, 0);
            b.Margin = new Padding(1, 2, 1, 2);
            b.TextImageRelation = TextImageRelation.ImageBeforeText;
            b.ImageAlign = ContentAlignment.MiddleLeft;
            b.TextAlign = ContentAlignment.MiddleCenter;
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(235, 242, 250);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(215, 230, 245);
            var on = Glyph(color, glyph, 22);
            var off = Glyph(Color.FromArgb(200, 200, 200), glyph, 22);
            buttonImages[b] = new Image[] { on, off };
            Action sync = () =>
            {
                b.Image = b.Enabled ? on : off;
                b.BackColor = Color.White;
                b.ForeColor = b.Enabled ? Color.FromArgb(32, 32, 32) : Color.FromArgb(150, 150, 150);
                b.Font = F(b.Enabled && primary ? FontStyle.Bold : FontStyle.Regular);
            };
            b.EnabledChanged += (s, e) => sync();
            sync();
            tips.SetToolTip(b, tip);
            return b;
        }

        static Color Darken(Color c, float f) => Color.FromArgb((int)(c.R * f), (int)(c.G * f), (int)(c.B * f));
        static Color Lighten(Color c, float f) => Color.FromArgb((int)(c.R + (255 - c.R) * f), (int)(c.G + (255 - c.G) * f), (int)(c.B + (255 - c.B) * f));

        Font F(FontStyle s)
        {
            if (!fonts.TryGetValue(s, out var f)) fonts[s] = f = new Font(Font, s);
            return f;
        }

        void FitNameColumn()
        {
            if (list.Columns.Count < 5) return;
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            var widest = 0;
            foreach (ListViewItem it in list.Items)
            {
                var w = TextRenderer.MeasureText(it.Text, F(FontStyle.Bold), new Size(int.MaxValue, 30), flags).Width;
                var m = LocalMarker(((Entity)it.Tag).Id);
                if (m != null) w += 8 + TextRenderer.MeasureText(m.Item1, F(FontStyle.Italic), new Size(int.MaxValue, 30), flags).Width;
                widest = Math.Max(widest, w);
            }
            list.Columns[0].Width = Math.Min(560, Math.Max(220, widest + 8 + 24 + 8 + 16));
            FillLastColumn();
            PositionFilters();
        }

        void FillLastColumn()
        {
            if (list.Columns.Count < 5) return;
            list.Columns[4].Width = Math.Max(120, list.ClientSize.Width - list.Columns[0].Width - list.Columns[1].Width - list.Columns[2].Width - list.Columns[3].Width - 4);
            if (list.IsHandleCreated) ShowScrollBar(list.Handle, 0, false); // SB_HORZ
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool ShowScrollBar(IntPtr hWnd, int bar, bool show);

        /// <summary>Filter controls sit right above the column they filter.</summary>
        void PositionFilters()
        {
            if (list.Columns.Count < 5) return;
            var x0 = 0;
            Control[] ctl = { search, entityFilter };
            for (var i = 0; i < ctl.Length; i++)
            {
                var w = list.Columns[i].Width;
                ctl[i].SetBounds(x0 + 4, 4, Math.Max(40, w - 8), ctl[i].Height);
                x0 += w;
            }
            clearSearch.SetBounds(search.Right - 22, search.Top + 2, 18, search.Height - 4);
            clearSearch.BringToFront();
        }

        void DrawHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var br = new SolidBrush(Soft)) e.Graphics.FillRectangle(br, e.Bounds);
            using (var pen = new Pen(Color.FromArgb(215, 215, 215))) e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, F(FontStyle.Bold), new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height), Color.FromArgb(70, 70, 70),
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        void DrawCell(object sender, DrawListViewSubItemEventArgs e)
        {
            var g = e.Graphics;
            var sel = e.Item.Selected;
            var back = sel ? Color.FromArgb(204, 228, 247) : e.ItemIndex % 2 == 1 ? Color.FromArgb(248, 249, 251) : Color.White;
            using (var br = new SolidBrush(back)) g.FillRectangle(br, e.Bounds);
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            var b = e.Bounds;
            var text = e.SubItem.Text;
            var t = (Entity)e.Item.Tag;

            if (e.ColumnIndex == 0)
            {
                var icon = EntityIcon((string)t.GetAttributeValue<string>("associatedentitytypecode") ?? "");
                g.DrawImage(icon, b.X + 8, b.Y + (b.Height - icon.Height) / 2);
                var x = b.X + 8 + icon.Width + 8;
                var marker = LocalMarker(t.Id);
                var markerW = marker == null ? 0 : TextRenderer.MeasureText(marker.Item1, F(FontStyle.Italic), new Size(int.MaxValue, b.Height), flags).Width + 10;
                TextRenderer.DrawText(g, text, F(FontStyle.Bold), new Rectangle(x, b.Y, Math.Max(10, b.Right - x - markerW - 4), b.Height), Color.FromArgb(32, 32, 32), flags);
                if (marker != null)
                {
                    var nameW = TextRenderer.MeasureText(text, F(FontStyle.Bold), new Size(int.MaxValue, b.Height), flags).Width;
                    var mx = Math.Min(x + nameW + 8, b.Right - markerW);
                    TextRenderer.DrawText(g, marker.Item1, F(FontStyle.Italic), new Rectangle(mx, b.Y, markerW, b.Height), marker.Item2, flags);
                }
            }
            else if (e.ColumnIndex == 2)
            {
                TextRenderer.DrawText(g, text, F(text == "Draft" ? FontStyle.Italic : FontStyle.Regular), new Rectangle(b.X + 8, b.Y, b.Width - 10, b.Height), Gray, flags);
            }
            else
            {
                TextRenderer.DrawText(g, text, F(FontStyle.Regular), new Rectangle(b.X + 8, b.Y, b.Width - 10, b.Height), e.ColumnIndex == 1 ? Color.FromArgb(70, 70, 70) : Gray, flags);
            }
        }

        /// <summary>Marker for templates downloaded for local editing: saved edits are ready to upload, otherwise still open.</summary>
        Tuple<string, Color> LocalMarker(Guid id)
        {
            if (!locals.ContainsKey(id)) return null;
            return HasSavedLocalEdit(id) ? Tuple.Create("\u2714 edits saved - ready to upload", Green) : Tuple.Create("\u270E editing locally", Gray);
        }

        static System.Drawing.Drawing2D.GraphicsPath RoundRect(Rectangle r, int d)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // Saved = the local copy differs from what was downloaded (compared by content, so saving without changes doesn't count).
        bool HasSavedLocalEdit(Guid id) => locals.TryGetValue(id, out var l) && File.Exists(l.Path) && IsChanged(l);

        static string HashFile(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(fs));
        }

        static bool IsChanged(LocalEdit l)
        {
            try
            {
                var fi = new FileInfo(l.Path);
                var stamp = fi.LastWriteTimeUtc.Ticks + ":" + fi.Length;
                if (stamp != l.Stamp) { l.Stamp = stamp; l.Changed = HashFile(l.Path) != l.Hash; }
                return l.Changed;
            }
            catch (IOException) { return l.Changed; }
        }

        // Word keeps the file locked while the document is open.
        static bool IsOpenInWord(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) return false; }
            catch (IOException) { return true; }
        }

        /// <summary>Clears local-edit entries that need no action: closed without changes, file gone, or left unsent too long.</summary>
        void SweepLocalEdits()
        {
            var changed = false;
            foreach (var id in locals.Keys.ToList())
            {
                var l = locals[id];
                if (!File.Exists(l.Path)) { locals.Remove(id); changed = true; continue; }
                var open = IsOpenInWord(l.Path);
                if (open) { l.SeenOpen = true; continue; }
                var edited = IsChanged(l);
                if (!edited && (l.SeenOpen || DateTime.UtcNow - l.Started > TimeSpan.FromMinutes(2)))
                {
                    RemoveLocal(id, false);
                    SetStatus("No changes were made, so there is nothing to upload.");
                    changed = true;
                }
                else if (edited && DateTime.UtcNow - l.Started > LocalEditLifetime)
                {
                    var name = all.FirstOrDefault(x => x.Id == id)?.GetAttributeValue<string>("name") ?? "template";
                    try { BackupFile(name + "_not-uploaded", File.ReadAllBytes(l.Path)); } catch (Exception) { }
                    RemoveLocal(id, false);
                    SetStatus($"Unsent edits to '{name}' were discarded after {LocalEditLifetime.TotalDays} days (a copy is in the backup folder).");
                    changed = true;
                }
            }
            if (changed) SavePending();
        }

        void RemoveLocal(Guid id, bool save = true)
        {
            if (locals.TryGetValue(id, out var l)) { try { File.Delete(l.Path); } catch (IOException) { } locals.Remove(id); }
            if (save) SavePending();
        }

        void DiscardLocal(Guid id, bool confirm)
        {
            if (!locals.ContainsKey(id)) return;
            if (confirm && HasSavedLocalEdit(id) &&
                MessageBox.Show("Discard your local edits? They have not been uploaded to Dynamics 365.", "Discard edits", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            RemoveLocal(id);
            SetStatus("Local edits discarded.");
            UpdateButtons();
        }

        // Pending edits survive closing XrmToolBox.
        void SavePending()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PendingFile));
                File.WriteAllLines(PendingFile, locals.Select(k => string.Join("\t", k.Key, k.Value.Path, k.Value.Hash, k.Value.Started.Ticks)));
            }
            catch (IOException) { }
        }

        void LoadPending()
        {
            try
            {
                if (!File.Exists(PendingFile)) return;
                foreach (var line in File.ReadAllLines(PendingFile))
                {
                    var p = line.Split('\t');
                    if (p.Length == 4 && Guid.TryParse(p[0], out var id) && File.Exists(p[1]))
                        locals[id] = new LocalEdit { Path = p[1], Hash = p[2], Started = new DateTime(long.Parse(p[3]), DateTimeKind.Utc), SeenOpen = true };
                }
            }
            catch (Exception) { }
        }
        void SetStatus(string text) => status.Text = text;

        public override void UpdateConnection(IOrganizationService newService, ConnectionDetail detail, string actionName, object parameter)
        {
            base.UpdateConnection(newService, detail, actionName, parameter);
            if (actionName == "AdditionalOrganization")
            {
                // Connecting a deploy target must not disturb the loaded list.
                if (pendingDeploy && detail != null) { pendingDeploy = false; DoDeploy(detail); }
                return;
            }
            all.Clear();
            ApplyFilter();
            UpdateButtons();
        }

        bool pendingDeploy;
        readonly ContextMenuStrip deployMenu = new ContextMenuStrip();

        protected override void ConnectionDetailsUpdated(System.Collections.Specialized.NotifyCollectionChangedEventArgs e) { }

        void ShowDeployMenu()
        {
            if (Selected == null) return;
            deployMenu.Items.Clear();
            foreach (var d in AdditionalConnectionDetails)
            {
                var target = d;
                deployMenu.Items.Add("To " + (target.ConnectionName ?? target.OrganizationFriendlyName), null, (s, e) => DoDeploy(target));
            }
            if (deployMenu.Items.Count > 0) deployMenu.Items.Add(new ToolStripSeparator());
            deployMenu.Items.Add("Connect to another environment...", null, (s, e) =>
            {
                pendingDeploy = true;
                RaiseRequestConnectionEvent(new RequestConnectionEventArgs { ActionName = "AdditionalOrganization", Control = this });
            });
            deployMenu.Show(btnDeploy, new Point(0, btnDeploy.Height));
        }

        void DoDeploy(ConnectionDetail target)
        {
            var t = Selected; if (t == null) return;
            var name = t.GetAttributeValue<string>("name");
            var targetName = target.ConnectionName ?? target.OrganizationFriendlyName;
            if (MessageBox.Show($"Deploy '{name}' to '{targetName}'?\r\n\r\nIt keeps the same ID. If the template already exists there it is overwritten (a backup is saved first if backup is on); otherwise it is created. The embedded entity type code is set to that environment's value.",
                "Deploy template", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            TemplateService.DeployResult result = null;
            WorkAsync(new WorkAsyncInfo
            {
                Message = $"Deploying to {targetName}...",
                Work = (w, a) =>
                {
                    var svc = target.ServiceClient ?? target.GetCrmServiceClient();
                    result = TemplateService.DeployTo(svc, t, TemplateService.DownloadContent(Service, t.Id), (n, b) => BackupFile(n + "_" + targetName, b));
                },
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Deploy failed", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
                    SetStatus($"{(result.Created ? "Created" : "Updated")} '{name}' in {targetName} with the same ID (entity type code {result.EmbeddedBefore ?? "?"} -> {result.TargetCode}).");
                }
            });
        }

        ISet<string> templateTables;
        readonly Dictionary<string, string> entityNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> entityByLabel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Bitmap> entityIcons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        string EntityName(string logical) => entityNames.TryGetValue(logical, out var d) && !string.IsNullOrEmpty(d) ? d : logical;

        void LoadTemplates()
        {
            List<Entity> result = null; Dictionary<string, string> names = null;
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Loading Word templates...",
                Work = (w, a) =>
                {
                    result = TemplateService.ListTemplates(Service);
                    try { names = TemplateService.GetEntityDisplayNames(Service); } catch { names = null; } // cosmetic only
                    try { templateTables = TemplateService.GetTemplateTables(Service); } catch { templateTables = null; }
                },
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                    all = result;
                    entityNames.Clear();
                    foreach (var b in entityIcons.Values) b.Dispose();
                    entityIcons.Clear();
                    if (names != null) foreach (var kv in names) entityNames[kv.Key] = kv.Value;
                    entityByLabel.Clear();
                    entityFilter.Items.Clear();
                    entityFilter.Items.Add("All entities");
                    foreach (var logical in all.Select(t => t.GetAttributeValue<string>("associatedentitytypecode") ?? "").Distinct().OrderBy(EntityName, StringComparer.OrdinalIgnoreCase))
                    {
                        var label = EntityName(logical);
                        if (entityByLabel.ContainsKey(label)) label = $"{label} ({logical})";
                        entityByLabel[label] = logical;
                        entityFilter.Items.Add(label);
                    }
                    entityFilter.SelectedIndex = 0;
                    ApplyFilter();
                    SetStatus($"{all.Count} Word templates loaded");
                    if (openForEditId != null)
                    {
                        var id = Guid.Parse(openForEditId); openForEditId = null;
                        foreach (ListViewItem it in list.Items)
                            if (((Entity)it.Tag).Id == id) { it.Selected = true; it.EnsureVisible(); DoEditLocally(); break; }
                    }
                }
            });
        }

        void ApplyFilter()
        {
            var text = search.Text.Trim();
            string ent = null;
            if (entityFilter.SelectedIndex > 0 && entityByLabel.TryGetValue((string)entityFilter.SelectedItem, out var le)) ent = le;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var t in all)
            {
                var name = t.GetAttributeValue<string>("name") ?? "";
                var e = t.GetAttributeValue<string>("associatedentitytypecode") ?? "";
                var shown = EntityName(e);
                if (text.Length > 0 && name.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0 && shown.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0 && e.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (ent != null && !string.Equals(e, ent, StringComparison.OrdinalIgnoreCase)) continue;
                var raw = t.Contains("status") ? t["status"] : null;
                var isDraft = raw is bool b ? b : raw is OptionSetValue o && o.Value == 1;
                var state = isDraft ? "Draft" : "Active";
                var mod = t.GetAttributeValue<DateTime?>("modifiedon")?.ToLocalTime().ToString("g") ?? "";
                list.Items.Add(new ListViewItem(new[] { name, shown, state, t.GetAttributeValue<EntityReference>("createdby")?.Name ?? "", mod }) { Tag = t });
            }
            list.EndUpdate();
            FitNameColumn();
            SetStatus(all.Count == 0 ? status.Text : $"Showing {list.Items.Count} of {all.Count} templates");
            UpdateButtons();
        }

        static readonly Dictionary<string, string> IconGlyphs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["account"] = "\uE731", ["contact"] = "\uE77B", ["systemuser"] = "\uE77B", ["team"] = "\uE716",
            ["lead"] = "\uE8D4", ["opportunity"] = "\uE8AD", ["quote"] = "\uE8A5", ["salesorder"] = "\uE7BF",
            ["invoice"] = "\uE8C7", ["product"] = "\uE7B8", ["campaign"] = "\uE7C1", ["incident"] = "\uE821",
            ["contract"] = "\uE8FD", ["appointment"] = "\uE787", ["email"] = "\uE715", ["task"] = "\uE8FD",
        };

        /// <summary>Monochrome glyph for the template's primary table (generic page for tables without a mapping).</summary>
        Bitmap EntityIcon(string logical)
        {
            if (entityIcons.TryGetValue(logical, out var bmp)) return bmp;
            if (!IconGlyphs.TryGetValue(logical, out var glyph)) glyph = "\uE7C3";
            bmp = new Bitmap(24, 24);
            using (var g = Graphics.FromImage(bmp))
            using (var f = new Font("Segoe MDL2 Assets", 15f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var br = new SolidBrush(Color.FromArgb(70, 100, 140)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.DrawString(glyph, f, br, new RectangleF(0, 0, 24, 24), sf);
            }
            return entityIcons[logical] = bmp;
        }
        static string Safe(string s) => string.Join("_", (s ?? "template").Split(Path.GetInvalidFileNameChars()));

        void BackupFile(string name, byte[] content)
        {
            if (!backup.Checked) return;
            Directory.CreateDirectory(backupFolder.Text);
            File.WriteAllBytes(Path.Combine(backupFolder.Text, $"{Safe(name)}_{DateTime.Now:yyyyMMdd_HHmmss}.docx"), content);
        }

        void DoDownload()
        {
            var t = Selected; if (t == null) return;
            using (var d = new SaveFileDialog { Filter = "Word document|*.docx", FileName = Safe(t.GetAttributeValue<string>("name")) + ".docx" })
            {
                if (d.ShowDialog() != DialogResult.OK) return;
                var path = d.FileName;
                WorkAsync(new WorkAsyncInfo
                {
                    Message = "Downloading...",
                    Work = (w, a) => File.WriteAllBytes(path, TemplateService.DownloadContent(Service, t.Id)),
                    PostWorkCallBack = a => SetStatus(a.Error != null ? a.Error.Message : "Saved " + path)
                });
            }
        }

        void DoUpload()
        {
            var t = Selected; if (t == null) return;
            using (var d = new OpenFileDialog { Filter = "Word document|*.docx" })
            {
                if (d.ShowDialog() != DialogResult.OK) return;
                Overwrite(t, File.ReadAllBytes(d.FileName), $"upload '{Path.GetFileName(d.FileName)}'");
            }
        }

        void DoEditLocally()
        {
            var t = Selected; if (t == null) return;
            var path = Path.Combine(Path.GetTempPath(), "WordTemplateManager", Safe(t.GetAttributeValue<string>("name")) + ".docx");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Downloading for local edit...",
                Work = (w, a) => File.WriteAllBytes(path, TemplateService.DownloadContent(Service, t.Id)),
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                    locals[t.Id] = new LocalEdit { Path = path, Hash = HashFile(path), Started = DateTime.UtcNow };
                    SavePending();
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    SetStatus("Edit in Word, save, then click 'Upload local edits'.");
                    UpdateButtons();
                }
            });
        }

        string openForEditId;

        /// <summary>Creating doesn't require clicking Load first: fetch the table names/list on demand.</summary>
        void EnsureTables(Action next)
        {
            if (entityNames.Count > 0) { next(); return; }
            Dictionary<string, string> names = null; ISet<string> tables = null;
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Reading tables...",
                Work = (w, a) =>
                {
                    names = TemplateService.GetEntityDisplayNames(Service);
                    try { tables = TemplateService.GetTemplateTables(Service); } catch { tables = null; }
                },
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                    foreach (var kv in names) entityNames[kv.Key] = kv.Value;
                    templateTables = tables;
                    next();
                }
            });
        }

        void DoCreateBlank()
        {
            string entity, name;
            using (var d = new NewTemplateDialog(entityNames, null, false, "Create template from blank", "Next...", templateTables))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                entity = d.Table; name = d.TemplateName;
            }
            List<RelationshipInfo> rels = null;
            var fs = new FieldSource(Service);
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Reading table metadata...",
                Work = (w, a) => { rels = TemplateService.GetRelationships(Service, entity); fs.Get(entity); },
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                    RefreshSelection sel;
                    using (var dlg = new RefreshDialog(entity, new List<FieldChange>(), rels, new HashSet<RelationshipInfo>(), null, true))
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK) return;
                        sel = dlg.Selection;
                    }
                    byte[] docx = null;
                    WorkAsync(new WorkAsyncInfo
                    {
                        Message = "Creating template...",
                        Work = (w, a2) =>
                        {
                            docx = TemplateService.BuildBlank(fs, entity, sel.Relationships);
                            var problem = TemplateService.VerifyDataPart(docx);
                            if (problem != null) throw new InvalidOperationException("The generated template failed verification: " + problem);
                            openForEditId = TemplateService.CreateTemplate(Service, name, entity, docx).ToString();
                        },
                        PostWorkCallBack = a2 =>
                        {
                            if (a2.Error != null) { openForEditId = null; MessageBox.Show(a2.Error.Message, "Error"); return; }
                            SetStatus($"Created '{name}' with {sel.Relationships.Count} related table(s). Opening it in Word...");
                            ExecuteMethod(LoadTemplates);
                        }
                    });
                }
            });
        }

        void DoCreate()
        {
            using (var d = new NewTemplateDialog(entityNames, null, true, null, null, templateTables))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                byte[] docx;
                try { docx = File.ReadAllBytes(d.FilePath); TemplateService.ValidateDocx(docx); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Create template"); return; }
                var tableOk = TemplateService.DataTable(docx);
                if (tableOk == null && MessageBox.Show("This file has no Dynamics 365 data mapping, so its fields will not bind to records. Create it anyway?", "Create template", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                if (tableOk != null && !string.Equals(tableOk, d.Table, StringComparison.OrdinalIgnoreCase) &&
                    MessageBox.Show($"The file is mapped to '{tableOk}', but you chose '{d.Table}'. Create it anyway?", "Create template", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                CreateTemplate(d.TemplateName, d.Table, docx);
            }
        }

        void DoCopy()
        {
            var t = Selected; if (t == null) return;
            var ent = t.GetAttributeValue<string>("associatedentitytypecode");
            using (var d = new NewTemplateDialog(entityNames, ent, false) { TemplateName = t.GetAttributeValue<string>("name") + " - Copy" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var name = d.TemplateName;
                WorkAsync(new WorkAsyncInfo
                {
                    Message = "Copying...",
                    Work = (w, a) => TemplateService.CreateTemplate(Service, name, ent, TemplateService.DownloadContent(Service, t.Id)),
                    PostWorkCallBack = a =>
                    {
                        if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                        SetStatus($"Created '{name}' as a copy of '{t.GetAttributeValue<string>("name")}'.");
                        ExecuteMethod(LoadTemplates);
                    }
                });
            }
        }

        void DoDelete()
        {
            var t = Selected; if (t == null) return;
            var name = t.GetAttributeValue<string>("name");
            var note = backup.Checked ? "\r\n\r\nA backup copy will be saved to the backup folder first." : "\r\n\r\nBackup is turned off - this cannot be undone.";
            if (MessageBox.Show($"Delete the template '{name}' from the organization?{note}", "Delete template", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Deleting template...",
                Work = (w, a) =>
                {
                    if (backup.Checked) BackupFile(name + "_deleted", TemplateService.DownloadContent(Service, t.Id));
                    TemplateService.DeleteTemplate(Service, t.Id);
                },
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                    RemoveLocal(t.Id);
                    SetStatus($"Deleted '{name}'.");
                    ExecuteMethod(LoadTemplates);
                }
            });
        }

        void CreateTemplate(string name, string entity, byte[] docx)
        {
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Creating template...",
                Work = (w, a) => TemplateService.CreateTemplate(Service, name, entity, docx),
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                    SetStatus($"Created '{name}'.");
                    ExecuteMethod(LoadTemplates);
                }
            });
        }

        void DoPushLocalEdits()
        {
            var t = Selected;
            if (t == null || !HasSavedLocalEdit(t.Id)) return;
            var path = locals[t.Id].Path;
            byte[] bytes;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var ms = new MemoryStream()) { fs.CopyTo(ms); bytes = ms.ToArray(); }
            }
            catch (IOException ex) { MessageBox.Show("Cannot read the file (save/close it in Word first): " + ex.Message); return; }
            Overwrite(t, bytes, "upload your local edits", () => RemoveLocal(t.Id));
        }

        void DoRefreshMetadata()
        {
            var t = Selected; if (t == null) return;
            var entity = t.GetAttributeValue<string>("associatedentitytypecode");
            var name = t.GetAttributeValue<string>("name");
            if (string.IsNullOrEmpty(entity) || entity == "none")
            {
                MessageBox.Show("This template is not associated with an entity.");
                return;
            }
            byte[] original = null; List<RelationshipInfo> rels = null; HashSet<RelationshipInfo> existing = null; List<FieldChange> changes = null; string repair = null;
            var fs = new FieldSource(Service);
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Reading template and metadata...",
                Work = (w, a) =>
                {
                    original = TemplateService.DownloadContent(Service, t.Id);
                    var els = TemplateService.ExistingRelationshipElements(original);
                    rels = TemplateService.MergeWithExisting(TemplateService.GetRelationships(Service, entity), els, out existing);
                    changes = TemplateService.ComputeFieldChanges(fs, entity, original, rels);
                    repair = TemplateService.NamespaceRepair(original, entity);
                },
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                    RefreshSelection sel;
                    using (var dlg = new RefreshDialog(entity, changes, rels, existing, repair))
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK) return;
                        sel = dlg.Selection;
                    }
                    BuildAndUpload(t, name, entity, original, fs, sel, changes, repair);
                }
            });
        }

        void BuildAndUpload(Entity t, string name, string entity, byte[] original, FieldSource fs, RefreshSelection sel, List<FieldChange> changes, string repair)
        {
            byte[] updated = null; List<string> broken = null; string problem = null;
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Building updated template...",
                Work = (w, a) =>
                {
                    var xml = TemplateService.BuildXml(fs, entity, original, sel.Relationships, sel.ExcludedNew, sel.Removed);
                    updated = TemplateService.ReplaceDataXml(original, xml);
                    problem = TemplateService.VerifyDataPart(updated);
                    var before = new HashSet<string>(TemplateService.UnresolvedBindings(original));
                    broken = TemplateService.UnresolvedBindings(updated).Where(x => !before.Contains(x)).ToList();
                },
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                    if (problem != null) { MessageBox.Show("Nothing was uploaded: " + problem + ".", "Refresh aborted"); return; }

                    var added = changes.Count(c => c.Element == entity && c.IsNew);
                    var removedCount = changes.Count(c => c.Element == entity && !c.IsNew);
                    var relUpdated = changes.Where(c => c.Element != entity && !c.Legacy).Select(c => c.Element).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                    var msg = $"Update '{name}' in Dynamics 365?\r\n\r\n{entity} fields: +{added} added, -{removedCount} removed\r\n"
                            + $"Relationships: {sel.Relationships.Count} included ({sel.AddedRelationships} added, {sel.RemovedRelationships} removed, {relUpdated} with field updates)"
                            + (repair != null ? "\r\n\r\n" + repair + "." : "");
                    if (broken.Count > 0)
                        msg += $"\r\n\r\nWARNING: {broken.Count} content control(s) are bound to data that will no longer exist and will stop showing values:\r\n"
                               + string.Join("\r\n", broken.Take(8).Select(x => " - " + (x.Length > 90 ? "..." + x.Substring(x.Length - 87) : x)))
                               + (broken.Count > 8 ? "\r\n ..." : "");
                    if (MessageBox.Show(msg, "Confirm", MessageBoxButtons.YesNo, broken.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.Yes) return;

                    string verify = null;
                    WorkAsync(new WorkAsyncInfo
                    {
                        Message = "Uploading and verifying...",
                        Work = (w2, a2) =>
                        {
                            BackupFile(name, original);
                            TemplateService.UploadContent(Service, t.Id, updated);
                            verify = TemplateService.VerifyDataPart(TemplateService.DownloadContent(Service, t.Id));
                        },
                        PostWorkCallBack = a2 =>
                        {
                            if (a2.Error != null) { MessageBox.Show(a2.Error.Message, "Error"); return; }
                            if (verify != null)
                                MessageBox.Show("The template was uploaded, but re-downloading it shows a problem: " + verify + ".\r\nRestore the backup with 'Upload updated copy' if needed.", "Verification failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            SetStatus(verify == null ? $"Metadata refreshed for '{name}' (verified)." : $"'{name}' refreshed, verification FAILED.");
                            ExecuteMethod(LoadTemplates);
                        }
                    });
                }
            });
        }


        void Overwrite(Entity t, byte[] content, string what, Action onSuccess = null)
        {
            var name = t.GetAttributeValue<string>("name");
            if (MessageBox.Show($"{what} and overwrite template '{name}'?", "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Uploading...",
                Work = (w, a) =>
                {
                    TemplateService.ValidateDocx(content);
                    if (backup.Checked) BackupFile(name, TemplateService.DownloadContent(Service, t.Id));
                    TemplateService.UploadContent(Service, t.Id, content);
                },
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                    SetStatus($"'{name}' updated.");
                    onSuccess?.Invoke();
                    ExecuteMethod(LoadTemplates);
                }
            });
        }
    }
}
