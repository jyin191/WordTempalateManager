using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Xrm.Sdk;
using XrmToolBox.Extensibility;
using Label = System.Windows.Forms.Label;

namespace WordTemplateManager
{
    /// <summary>
    /// Deploy check: finds templates whose embedded entity type code differs from the connected environment and re-targets them.
    /// </summary>
    public class DeployPanel : UserControl
    {
        static readonly Color Blue = Color.FromArgb(0, 95, 184);
        static readonly Color Red = Color.FromArgb(196, 43, 28);
        static readonly Color Gray = Color.FromArgb(110, 110, 110);

        readonly PluginControlBase host;
        readonly Func<List<Entity>> templates;
        readonly Func<string, string> entityName;
        readonly Action<string, byte[]> backup;
        readonly Action refreshHost;

        readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.None, MultiSelect = true };
        readonly Button btnCheck = new Button { Text = "Check templates" };
        readonly Button btnRepair = new Button { Text = "Re-target and repair" };
        readonly Label summary = new Label { Dock = DockStyle.Top, Height = 34, ForeColor = Color.FromArgb(32, 32, 32), Font = new Font("Segoe UI Semibold", 10f), TextAlign = ContentAlignment.BottomLeft, Padding = new Padding(10, 0, 0, 0) };
        readonly Label hint = new Label { Dock = DockStyle.Top, Height = 40, ForeColor = Gray, Padding = new Padding(10, 2, 10, 0) };
        readonly Label detail = new Label { Dock = DockStyle.Bottom, Height = 28, ForeColor = Gray, BackColor = Color.FromArgb(243, 243, 243), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 0, 0) };
        readonly Dictionary<Guid, TemplateService.DeployFinding> findings = new Dictionary<Guid, TemplateService.DeployFinding>();

        public DeployPanel(PluginControlBase host, Func<List<Entity>> templates, Func<string, string> entityName, Action<string, byte[]> backup, Action refreshHost)
        {
            this.host = host; this.templates = templates; this.entityName = entityName; this.backup = backup; this.refreshHost = refreshHost;
            Dock = DockStyle.Fill;
            Font = new Font("Segoe UI", 9f);
            BackColor = Color.White;

            Style(btnCheck, true);
            Style(btnRepair, true);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 4, 8, 6), BackColor = Color.White };
            bar.Controls.AddRange(new Control[] { btnCheck, btnRepair });
            hint.Text = "A template is tied to its table's entity type code, which is different in each environment. After moving a template to another environment " +
                        "(especially for custom tables), the mapping can point at the wrong code. This check compares every template with the connected environment.";
            summary.Text = "Check templates against the connected environment";

            list.Columns.Add("Template", 260);
            list.Columns.Add("Table", 150);
            list.Columns.Add("Embedded code", 100);
            list.Columns.Add("This environment", 110);
            list.Columns.Add("Result", 120);
            list.Columns.Add("Details", 420);
            list.Resize += (s, e) => list.Columns[5].Width = Math.Max(200, list.ClientSize.Width - 740);

            Controls.Add(list);
            Controls.Add(detail);
            Controls.Add(bar);
            Controls.Add(hint);
            Controls.Add(summary);

            btnCheck.Click += (s, e) => RunCheck();
            btnRepair.Click += (s, e) => RunRepair();
            list.SelectedIndexChanged += (s, e) => { UpdateButtons(); ShowDetail(); };
            UpdateButtons();
        }

        static void Style(Button b, bool primary)
        {
            b.FlatStyle = FlatStyle.Flat; b.AutoSize = true; b.MinimumSize = new Size(0, 34);
            b.Padding = new Padding(10, 0, 10, 0); b.Margin = new Padding(3, 3, 6, 3); b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            b.BackColor = primary ? Blue : Color.White; b.ForeColor = primary ? Color.White : Color.FromArgb(32, 32, 32);
            b.FlatAppearance.BorderColor = primary ? Blue : Color.FromArgb(205, 205, 205);
            b.EnabledChanged += (s, e) => { b.BackColor = b.Enabled ? Blue : Color.FromArgb(160, 190, 225); };
        }

        IEnumerable<TemplateService.DeployFinding> Repairable(bool selectedOnly)
        {
            var rows = selectedOnly ? list.SelectedItems.Cast<ListViewItem>() : list.Items.Cast<ListViewItem>();
            return rows.Select(i => (TemplateService.DeployFinding)i.Tag).Where(f => f.CanRepair);
        }

        void UpdateButtons()
        {
            btnCheck.Enabled = host.Service != null && templates().Count > 0;
            var n = Repairable(false).Count();
            btnRepair.Enabled = n > 0;
            var sel = Repairable(true).Count();
            btnRepair.Text = n == 0 ? "Re-target and repair" : sel > 0 ? $"Re-target and repair selected ({sel})" : $"Re-target and repair all ({n})";
        }

        void ShowDetail() => detail.Text = list.SelectedItems.Count == 1 ? ((TemplateService.DeployFinding)list.SelectedItems[0].Tag).Detail : "";

        public void Reset()
        {
            list.Items.Clear(); findings.Clear();
            summary.Text = "Check templates against the connected environment";
            detail.Text = "";
            UpdateButtons();
        }

        void RunCheck()
        {
            var tpls = templates().ToList();
            var results = new List<TemplateService.DeployFinding>();
            host.WorkAsync(new WorkAsyncInfo
            {
                Message = "Checking templates...",
                Work = (w, a) =>
                {
                    var codes = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
                    for (var i = 0; i < tpls.Count; i++)
                    {
                        w.ReportProgress(i * 100 / tpls.Count, $"Checking {i + 1} of {tpls.Count}...");
                        var t = tpls[i];
                        try { results.Add(TemplateService.CheckDeployment(host.Service, t, TemplateService.DownloadContent(host.Service, t.Id), codes)); }
                        catch (Exception ex) { results.Add(new TemplateService.DeployFinding { Template = t, Entity = t.GetAttributeValue<string>("associatedentitytypecode"), Verdict = "Broken", Detail = ex.Message }); }
                    }
                },
                ProgressChanged = p => host.SetWorkingMessage(p.UserState as string),
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) { MessageBox.Show(a.Error.Message, "Error"); return; }
                    Fill(results);
                }
            });
        }

        void Fill(List<TemplateService.DeployFinding> results)
        {
            list.BeginUpdate();
            list.Items.Clear();
            findings.Clear();
            foreach (var f in results.OrderBy(r => r.Verdict == "OK" ? 1 : 0).ThenBy(r => r.Template.GetAttributeValue<string>("name")))
            {
                findings[f.Template.Id] = f;
                var it = new ListViewItem(new[]
                {
                    f.Template.GetAttributeValue<string>("name"), entityName(f.Entity ?? ""), f.Embedded ?? "-", f.Target?.ToString() ?? "-", f.Verdict, f.Detail
                }) { Tag = f };
                if (f.Verdict == "Needs re-target") { it.ForeColor = Blue; it.Font = new Font(Font, FontStyle.Bold); }
                else if (f.Verdict == "Broken") it.ForeColor = Red;
                else if (f.Verdict != "OK") it.ForeColor = Gray;
                else it.ForeColor = Gray;
                list.Items.Add(it);
            }
            list.EndUpdate();
            var retarget = results.Count(r => r.CanRepair);
            var broken = results.Count(r => r.Verdict == "Broken" || r.Verdict == "No data part");
            summary.Text = retarget == 0 && broken == 0 ? $"All {results.Count} templates match this environment"
                : $"{retarget} need re-targeting, {broken} need attention, {results.Count(r => r.Verdict == "OK")} OK";
            UpdateButtons();
        }

        void RunRepair()
        {
            var sel = Repairable(true).ToList();
            var todo = sel.Count > 0 ? sel : Repairable(false).ToList();
            if (todo.Count == 0) return;
            var names = string.Join("\r\n", todo.Take(8).Select(f => " - " + f.Template.GetAttributeValue<string>("name"))) + (todo.Count > 8 ? $"\r\n ... and {todo.Count - 8} more" : "");
            if (MessageBox.Show($"Re-target {todo.Count} template(s) to this environment's entity type codes and upload them?\r\n\r\n{names}\r\n\r\nA backup of each is saved first (if backups are on).",
                "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var done = new List<Guid>();
            host.WorkAsync(new WorkAsyncInfo
            {
                Message = "Re-targeting...",
                Work = (w, a) =>
                {
                    foreach (var f in todo)
                    {
                        var fixedDoc = TemplateService.RetargetTypeCode(f.Docx, f.Entity, f.Target.Value);
                        TemplateService.ValidateDocx(fixedDoc);
                        backup(f.Template.GetAttributeValue<string>("name"), f.Docx);
                        TemplateService.UploadContent(host.Service, f.Template.Id, fixedDoc);
                        var again = TemplateService.CheckDeployment(host.Service, f.Template, fixedDoc, new Dictionary<string, int?> { [f.Entity] = f.Target });
                        findings[f.Template.Id] = again;
                        done.Add(f.Template.Id);
                    }
                },
                PostWorkCallBack = a =>
                {
                    if (a.Error != null) MessageBox.Show(a.Error.Message, "Error");
                    Fill(findings.Values.ToList());
                    summary.Text = $"{done.Count} template(s) re-targeted. " + summary.Text;
                    refreshHost();
                }
            });
        }
    }
}
