using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WordTemplateManager
{
    /// <summary>Asks for the name of a new template, its table, and (when creating) the .docx file to use.</summary>
    public class NewTemplateDialog : Form
    {
        readonly TextBox name = new TextBox { Width = 380 };
        readonly ComboBox table = new ComboBox { Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly TextBox file = new TextBox { Width = 330, ReadOnly = true };
        readonly Button ok = new Button { Text = "Create", DialogResult = DialogResult.OK, Width = 90, Height = 30, Enabled = false };
        readonly Dictionary<string, string> byLabel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly bool needFile;

        public string TemplateName { get => name.Text.Trim(); set => name.Text = value; }
        public string Table => table.SelectedItem != null && byLabel.TryGetValue((string)table.SelectedItem, out var l) ? l : null;
        public string FilePath => file.Text;

        public NewTemplateDialog(IDictionary<string, string> entityNames, string fixedTable, bool needFile, string title = null, string okText = null, ISet<string> eligible = null)
        {
            this.needFile = needFile;
            Text = title ?? (needFile ? "Create template from a file" : "Copy template");
            if (okText != null) ok.Text = okText;
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(440, needFile ? 230 : 160);

            var showAll = new CheckBox { Text = "Show all tables", AutoSize = true, Visible = eligible != null && fixedTable == null };
            void FillTables()
            {
                table.Items.Clear(); byLabel.Clear();
                foreach (var kv in entityNames.Where(k => eligible == null || showAll.Checked || eligible.Contains(k.Key)).OrderBy(k => string.IsNullOrEmpty(k.Value) ? k.Key : k.Value, StringComparer.OrdinalIgnoreCase))
            {
                var label = string.IsNullOrEmpty(kv.Value) ? kv.Key : kv.Value;
                if (byLabel.ContainsKey(label)) label += " (" + kv.Key + ")";
                byLabel[label] = kv.Key;
                table.Items.Add(label);
                }
            }
            FillTables();
            if (fixedTable != null)
            {
                var item = byLabel.FirstOrDefault(k => string.Equals(k.Value, fixedTable, StringComparison.OrdinalIgnoreCase)).Key;
                if (item == null) { item = fixedTable; byLabel[item] = fixedTable; table.Items.Add(item); }
                table.SelectedItem = item;
                table.Enabled = false;
            }

            var y = 14;
            void Row(string caption, params Control[] c)
            {
                Controls.Add(new Label { Text = caption, AutoSize = true, ForeColor = Color.FromArgb(70, 70, 70), Location = new Point(30, y) });
                var x = 30;
                foreach (var ctl in c) { ctl.Location = new Point(x, y + 20); Controls.Add(ctl); x += ctl.Width + 6; }
                y += 56;
            }
            Row("Template name", name);
            Row("Table", table);
            if (showAll.Visible)
            {
                showAll.Location = new Point(30, y - 34);
                Controls.Add(showAll);
                y += 18; ClientSize = new Size(440, ClientSize.Height + 18);
                showAll.CheckedChanged += (s, e) => { FillTables(); Validate2(); };
            }
            if (needFile)
            {
                var browse = new Button { Text = "Browse...", Width = 74, Height = 25 };
                browse.Click += (s, e) =>
                {
                    using (var d = new OpenFileDialog { Filter = "Word document|*.docx" })
                    {
                        if (d.ShowDialog(this) != DialogResult.OK) return;
                        file.Text = d.FileName;
                        if (name.Text.Length == 0) name.Text = Path.GetFileNameWithoutExtension(d.FileName);
                        try
                        {
                            var t = TemplateService.DataTable(File.ReadAllBytes(d.FileName));
                            var item = t == null ? null : byLabel.FirstOrDefault(k => string.Equals(k.Value, t, StringComparison.OrdinalIgnoreCase)).Key;
                            if (item != null) table.SelectedItem = item;
                        }
                        catch (Exception) { }
                        Validate2();
                    }
                };
                Row("Word file (.docx)", file, browse);
            }

            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90, Height = 30 };
            ok.Location = new Point(ClientSize.Width - 200, ClientSize.Height - 42);
            cancel.Location = new Point(ClientSize.Width - 100, ClientSize.Height - 42);
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            name.TextChanged += (s, e) => Validate2();
            table.SelectedIndexChanged += (s, e) => Validate2();
            Validate2();
        }

        void Validate2() => ok.Enabled = TemplateName.Length > 0 && Table != null && (!needFile || File.Exists(file.Text));
    }
}
