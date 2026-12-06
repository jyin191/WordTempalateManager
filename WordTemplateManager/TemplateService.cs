using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Metadata.Query;
using Microsoft.Xrm.Sdk.Query;

namespace WordTemplateManager
{
    public class RelationshipInfo
    {
        public string SchemaName;
        public string RelatedEntity;
        public string FieldsEntity; // entity whose attributes are listed (the intersect entity for N:N)
        public string RelatedDisplay; // display name of the related table
        public string Lookup; // lookup column (on the related table for 1:N, on the primary for N:1); intersect for N:N
        public string Kind; // 1:N, N:1, N:N, or "existing" for template elements that match no known relationship
        public XElement Preserved; // unmatched existing element, kept as-is
        public override string ToString() => Preserved != null
            ? $"{SchemaName}  [existing in template, not matched to metadata]"
            : $"{SchemaName}  [{Kind} -> {RelatedEntity}]";
    }

    public class FieldChange
    {
        public string Element; // entity or relationship element the field lives in
        public string Logical;
        public string Display;
        public bool IsNew;
        public bool Legacy; // the whole element is in the legacy OOB format and left unchanged
        public string Key => Element + "/" + Logical;
        public override string ToString() => string.IsNullOrEmpty(Display) ? $"({Logical})" : $"{Display} ({Logical})";
    }

    /// <summary>Readable fields (logical name -> display name) per entity, cached.</summary>
    public class FieldSource
    {
        readonly IOrganizationService svc;
        readonly Dictionary<string, Dictionary<string, string>> cache = new Dictionary<string, Dictionary<string, string>>();
        readonly Dictionary<string, int?> codes = new Dictionary<string, int?>();
        readonly Dictionary<string, string> pks = new Dictionary<string, string>();

        public FieldSource(IOrganizationService service) { svc = service; }

        public FieldSource(IDictionary<string, Dictionary<string, string>> preset, IDictionary<string, string> primaryIds = null,
            IDictionary<string, HashSet<string>> labelColumns = null)
        {
            foreach (var kv in preset) { cache[kv.Key] = kv.Value; codes[kv.Key] = 1; labelCols[kv.Key] = new HashSet<string>(); }
            if (primaryIds != null) foreach (var kv in primaryIds) pks[kv.Key] = kv.Value;
            if (labelColumns != null) foreach (var kv in labelColumns) labelCols[kv.Key] = kv.Value;
        }

        readonly Dictionary<string, HashSet<string>> labelCols = new Dictionary<string, HashSet<string>>();

        /// <summary>Every attribute of the entity (incl. option-set label columns such as statuscodename).</summary>
        public Dictionary<string, string> Get(string entity) { Load(entity); return cache[entity]; }
        public int? TypeCode(string entity) { Load(entity); return codes[entity]; }
        public string PrimaryId(string entity) { Load(entity); return pks.TryGetValue(entity, out var p) ? p : null; }
        public bool IsLabelColumn(string entity, string field) { Load(entity); return labelCols.TryGetValue(entity, out var s) && s.Contains(field); }

        /// <summary>
        /// Fields a template element should contain. Dynamics has generated templates both with and without the
        /// virtual option-set label columns (e.g. statecodename), so the caller follows the template's own convention.
        /// </summary>
        public Dictionary<string, string> FieldsFor(string entity, bool withLabels)
        {
            var all = Get(entity);
            if (withLabels || !labelCols.TryGetValue(entity, out var labels) || labels.Count == 0) return all;
            return all.Where(kv => !labels.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        }

        /// <summary>True when the template's primary entity element contains any option-set label column.</summary>
        public bool UsesLabels(string entity, XElement entityElement) =>
            entityElement == null || entityElement.Elements().Any(c => !c.HasElements && IsLabelColumn(entity, c.Name.LocalName));

        void Load(string entity)
        {
            if (cache.ContainsKey(entity)) return;
            var md = TemplateService.GetEntityMetadata(svc, entity, EntityFilters.Entity | EntityFilters.Attributes);
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var labels = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in md.Attributes)
            {
                map[a.LogicalName] = a.DisplayName?.UserLocalizedLabel?.Label ?? "";
                if (a.AttributeTypeName?.Value == "VirtualType" && !string.IsNullOrEmpty(a.AttributeOf)) labels.Add(a.LogicalName);
            }
            cache[entity] = map;
            labelCols[entity] = labels;
            codes[entity] = md.ObjectTypeCode;
            pks[entity] = md.PrimaryIdAttribute;
        }
    }

    public static class TemplateService
    {
        public const string NsPrefix = "urn:microsoft-crm/document-template/";
        const int WordType = 2;
        static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        public static List<Entity> ListTemplates(IOrganizationService svc)
        {
            var q = new QueryExpression("documenttemplate")
            {
                ColumnSet = new ColumnSet("name", "associatedentitytypecode", "modifiedon", "documenttype", "status", "createdby"),
            };
            q.Criteria.AddCondition("documenttype", ConditionOperator.Equal, WordType);
            q.AddOrder("name", OrderType.Ascending);
            return svc.RetrieveMultiple(q).Entities.ToList();
        }

        public static byte[] DownloadContent(IOrganizationService svc, Guid id)
        {
            var e = svc.Retrieve("documenttemplate", id, new ColumnSet("content"));
            var b64 = e.GetAttributeValue<string>("content");
            if (string.IsNullOrEmpty(b64)) throw new InvalidOperationException("Template has no content.");
            return Convert.FromBase64String(b64);
        }

        public class DeployResult { public bool Created; public string EmbeddedBefore; public int TargetCode; }

        /// <summary>Publishes a template to another environment under the same ID, with the entity type code set to that environment's value.</summary>
        public static DeployResult DeployTo(IOrganizationService target, Entity source, byte[] docx, Action<string, byte[]> backup)
        {
            var entity = source.GetAttributeValue<string>("associatedentitytypecode");
            var name = source.GetAttributeValue<string>("name");
            int code;
            try { code = GetEntityMetadata(target, entity, EntityFilters.Entity).ObjectTypeCode ?? throw new InvalidOperationException(); }
            catch (Exception) { throw new InvalidOperationException($"Table '{entity}' does not exist in the target environment. Deploy its solution there first."); }

            var result = new DeployResult { TargetCode = code };
            var m = NsRx.Matches(LoadDataRootText(docx) ?? "").Cast<Match>().FirstOrDefault(x => string.Equals(x.Groups[1].Value, entity, StringComparison.OrdinalIgnoreCase));
            result.EmbeddedBefore = m?.Groups[2].Value;
            var fixedDoc = RetargetTypeCode(docx, entity, code);
            ValidateDocx(fixedDoc);

            var existing = target.RetrieveMultiple(new QueryExpression("documenttemplate") { ColumnSet = new ColumnSet("content"), TopCount = 1, Criteria = { Conditions = { new ConditionExpression("documenttemplateid", ConditionOperator.Equal, source.Id) } } }).Entities.FirstOrDefault();
            if (existing != null)
            {
                var old = existing.GetAttributeValue<string>("content");
                if (!string.IsNullOrEmpty(old)) backup(name + "_before-deploy", Convert.FromBase64String(old));
                var upd = new Entity("documenttemplate", source.Id);
                upd["name"] = name;
                upd["content"] = Convert.ToBase64String(fixedDoc);
                target.Update(upd);
            }
            else
            {
                var e = new Entity("documenttemplate", source.Id);
                e["name"] = name;
                e["associatedentitytypecode"] = entity;
                e["documenttype"] = new OptionSetValue(WordType);
                e["content"] = Convert.ToBase64String(fixedDoc);
                target.Create(e);
                result.Created = true;
            }
            return result;
        }

        static string LoadDataRootText(byte[] docx) => LoadDataRoot(docx)?.Name.NamespaceName;

        public static void DeleteTemplate(IOrganizationService svc, Guid id) => svc.Delete("documenttemplate", id);

        public static Guid CreateTemplate(IOrganizationService svc, string name, string entity, byte[] docx)
        {
            ValidateDocx(docx);
            var e = new Entity("documenttemplate");
            e["name"] = name;
            e["associatedentitytypecode"] = entity;
            e["documenttype"] = new OptionSetValue(WordType);
            e["content"] = Convert.ToBase64String(docx);
            return svc.Create(e);
        }

        /// <summary>A new, empty Word document whose data part holds the chosen table and relationships (the same starting point Dynamics 365 hands out when you download a template).</summary>
        public static byte[] BuildBlank(FieldSource fs, string entity, IEnumerable<RelationshipInfo> relationships)
        {
            var code = fs.TypeCode(entity) ?? 1;
            var skeleton = Package(entity, code, null);
            var xml = BuildXml(fs, entity, skeleton, relationships, new HashSet<string>(), new HashSet<string>());
            return Package(entity, code, xml);
        }

        static byte[] Package(string entity, int code, string dataXml)
        {
            const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            var ns = NsPrefix + entity + "/" + code + "/";
            var withData = dataXml != null;
            var parts = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("[Content_Types].xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                    (withData ? "<Override PartName=\"/customXml/itemProps1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.customXmlProperties+xml\"/>" : "") + "</Types>"),
                new KeyValuePair<string, string>("_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"" + rel + "/officeDocument\" Target=\"word/document.xml\"/></Relationships>"),
                new KeyValuePair<string, string>("word/document.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p/>" +
                    "<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>"),
                new KeyValuePair<string, string>("word/_rels/document.xml.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    (withData ? "<Relationship Id=\"rId1\" Type=\"" + rel + "/customXml\" Target=\"../customXml/item1.xml\"/>" : "") + "</Relationships>"),
            };
            if (withData)
            {
                parts.Add(new KeyValuePair<string, string>("customXml/item1.xml", dataXml));
                parts.Add(new KeyValuePair<string, string>("customXml/itemProps1.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?><ds:datastoreItem ds:itemID=\"{" + Guid.NewGuid().ToString().ToUpperInvariant() +
                    "}\" xmlns:ds=\"http://schemas.openxmlformats.org/officeDocument/2006/customXml\"><ds:schemaRefs><ds:schemaRef ds:uri=\"" + ns + "\"/><ds:schemaRef ds:uri=\"\"/></ds:schemaRefs></ds:datastoreItem>"));
                parts.Add(new KeyValuePair<string, string>("customXml/_rels/item1.xml.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"" + rel + "/customXmlProps\" Target=\"itemProps1.xml\"/></Relationships>"));
            }
            var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                foreach (var p in parts)
                    using (var s = zip.CreateEntry(p.Key, CompressionLevel.Optimal).Open())
                    {
                        var b = new UTF8Encoding(false).GetBytes(p.Value);
                        s.Write(b, 0, b.Length);
                    }
            return output.ToArray();
        }

        /// <summary>Logical name of the table the document's data part is mapped to, or null when there is no data part.</summary>
        public static string DataTable(byte[] docx)
        {
            var ns = LoadDataRoot(docx)?.Name.NamespaceName;
            var m = ns == null ? null : NsRx.Match(ns);
            return m != null && m.Success ? m.Groups[1].Value : null;
        }
        public static void UploadContent(IOrganizationService svc, Guid id, byte[] docx)
        {
            ValidateDocx(docx);
            var upd = new Entity("documenttemplate", id);
            upd["content"] = Convert.ToBase64String(docx);
            svc.Update(upd);
        }

        public static void ValidateDocx(byte[] docx)
        {
            try
            {
                using (var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read))
                    if (zip.GetEntry("word/document.xml") == null)
                        throw new InvalidOperationException("Not a valid Word document (word/document.xml missing).");
            }
            catch (InvalidDataException)
            {
                throw new InvalidOperationException("File is not a valid .docx package.");
            }
        }

        public static List<RelationshipInfo> GetRelationships(IOrganizationService svc, string entity)
        {
            var md = GetEntityMetadata(svc, entity, EntityFilters.Relationships);
            var list = new List<RelationshipInfo>();
            foreach (var r in md.OneToManyRelationships.OrderBy(r => r.SchemaName, StringComparer.OrdinalIgnoreCase))
                list.Add(new RelationshipInfo { SchemaName = r.SchemaName, RelatedEntity = r.ReferencingEntity, FieldsEntity = r.ReferencingEntity, Kind = "1:N", Lookup = r.ReferencingAttribute });
            foreach (var r in md.ManyToOneRelationships.OrderBy(r => r.SchemaName, StringComparer.OrdinalIgnoreCase))
                list.Add(new RelationshipInfo { SchemaName = r.SchemaName, RelatedEntity = r.ReferencedEntity, FieldsEntity = r.ReferencedEntity, Kind = "N:1", Lookup = r.ReferencingAttribute });
            foreach (var r in md.ManyToManyRelationships.OrderBy(r => r.SchemaName, StringComparer.OrdinalIgnoreCase))
                list.Add(new RelationshipInfo
                {
                    SchemaName = r.SchemaName, Kind = "N:N", FieldsEntity = r.IntersectEntityName, Lookup = r.IntersectEntityName,
                    RelatedEntity = r.Entity1LogicalName == entity ? r.Entity2LogicalName : r.Entity1LogicalName
                });
            try
            {
                var names = GetEntityDisplayNames(svc);
                foreach (var r in list)
                    r.RelatedDisplay = names.TryGetValue(r.RelatedEntity, out var d) && !string.IsNullOrEmpty(d) ? d : r.RelatedEntity;
            }
            catch { foreach (var r in list) r.RelatedDisplay = r.RelatedEntity; } // display names are cosmetic only
            return list;
        }

        /// <summary>Logical name -> display name for every table (entity-level metadata only, no attributes).</summary>
        internal static Dictionary<string, string> GetEntityDisplayNames(IOrganizationService svc)
        {
            var q = new EntityQueryExpression { Properties = new MetadataPropertiesExpression("LogicalName", "DisplayName") };
            var resp = (RetrieveMetadataChangesResponse)svc.Execute(new RetrieveMetadataChangesRequest { Query = q });
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in resp.EntityMetadata)
                map[e.LogicalName] = e.DisplayName?.UserLocalizedLabel?.Label;
            return map;
        }

        /// <summary>Tables a Word template can sensibly target: queryable, user-visible, not intersect/private tables.</summary>
        internal static HashSet<string> GetTemplateTables(IOrganizationService svc)
        {
            var q = new EntityQueryExpression
            {
                Properties = new MetadataPropertiesExpression("LogicalName", "IsIntersect", "IsPrivate", "IsValidForAdvancedFind", "ObjectTypeCode", "IsActivityParty")
            };
            var resp = (RetrieveMetadataChangesResponse)svc.Execute(new RetrieveMetadataChangesRequest { Query = q });
            return new HashSet<string>(resp.EntityMetadata
                .Where(e => e.IsValidForAdvancedFind == true && e.IsIntersect != true && e.IsPrivate != true && (e.ObjectTypeCode ?? 0) > 0)
                .Select(e => e.LogicalName), StringComparer.OrdinalIgnoreCase);
        }

        internal static EntityMetadata GetEntityMetadata(IOrganizationService svc, string entity, EntityFilters filters)
        {
            var resp = (RetrieveEntityResponse)svc.Execute(new RetrieveEntityRequest
            {
                LogicalName = entity, EntityFilters = filters, RetrieveAsIfPublished = true
            });
            return resp.EntityMetadata;
        }

        /// <summary>New and removed fields for the primary entity and for each relationship already in the template.</summary>
        public static List<FieldChange> ComputeFieldChanges(FieldSource fs, string entity, byte[] docx, List<RelationshipInfo> rels)
        {
            var res = new List<FieldChange>();
            var ent = LoadDataRoot(docx)?.Elements().FirstOrDefault();
            if (ent == null) return res;
            var withLabels = fs.UsesLabels(entity, ent);

            void Diff(string element, string fieldsEntity, XElement el)
            {
                var all = fs.Get(fieldsEntity);
                var current = fs.FieldsFor(fieldsEntity, withLabels);
                var have = new HashSet<string>(el.Elements().Where(c => !c.HasElements).Select(c => c.Name.LocalName), StringComparer.Ordinal);
                if (element != entity && IsLegacyMirror(fs, fieldsEntity, el))
                {
                    res.Add(new FieldChange { Element = element, Legacy = true, Logical = "*" });
                    return;
                }
                foreach (var kv in current.Where(k => !have.Contains(k.Key)).OrderBy(k => k.Key, StringComparer.Ordinal))
                    res.Add(new FieldChange { Element = element, Logical = kv.Key, Display = kv.Value, IsNew = true });
                // Removed = gone from metadata entirely. Fields that still exist (e.g. label columns) are never removed.
                foreach (var n in have.Where(n => !all.ContainsKey(n) && !IsLegacyDsc(n, all)).OrderBy(n => n, StringComparer.Ordinal))
                    res.Add(new FieldChange { Element = element, Logical = n, Display = "", IsNew = false });
            }

            Diff(entity, entity, ent);
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rel in ent.Elements().Where(c => c.HasElements))
            {
                var name = rel.Name.LocalName;
                if (!done.Add(name)) continue;
                var m = rels.FirstOrDefault(r => r.Preserved == null && string.Equals(r.SchemaName, name, StringComparison.OrdinalIgnoreCase));
                if (m != null) Diff(name, m.FieldsEntity ?? m.RelatedEntity, rel);
            }
            return res;
        }

        /// <summary>
        /// Templates from Dynamics' original generator (e.g. the 2016 OOB Account/Opportunity/Case Summary) list a copy of the
        /// primary entity's fields under many N:1 relationship elements instead of the related table's fields.
        /// Such elements are not the related table's shape, so they are left exactly as they are.
        /// </summary>
        static bool IsLegacyMirror(FieldSource fs, string fieldsEntity, XElement el)
        {
            var have = new HashSet<string>(el.Elements().Where(c => !c.HasElements).Select(c => c.Name.LocalName), StringComparer.Ordinal);
            if (have.Count == 0) return false;
            var all = fs.Get(fieldsEntity);
            var matching = have.Count(n => all.ContainsKey(n) || IsLegacyDsc(n, all));
            var pk = fs.PrimaryId(fieldsEntity);
            return (pk != null && all.ContainsKey(pk) && !have.Contains(pk)) || matching * 2 < have.Count;
        }

        // Dynamics writes "<lookup>dsc" companions that are not in metadata; keep them while the lookup exists.
        static bool IsLegacyDsc(string name, Dictionary<string, string> current)
        {
            if (!name.EndsWith("dsc", StringComparison.Ordinal)) return false;
            var b = name.Substring(0, name.Length - 3);
            return current.ContainsKey(b) || current.ContainsKey(b + "name");
        }

        static XElement MergeFields(string element, IEnumerable<string> fields, XElement existing, HashSet<string> excludeNew, HashSet<string> remove)
        {
            var kept = new Dictionary<string, XElement>(StringComparer.Ordinal);
            if (existing != null)
                foreach (var c in existing.Elements().Where(c => !c.HasElements))
                    kept[c.Name.LocalName] = c;
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var k in kept.Keys)
                if (!remove.Contains(element + "/" + k)) names.Add(k);
            foreach (var f in fields)
                if (kept.ContainsKey(f) || !excludeNew.Contains(element + "/" + f)) names.Add(f);
            var el = new XElement(XNamespace.None + element);
            foreach (var n in names)
                el.Add(kept.TryGetValue(n, out var old) ? new XElement(old) : new XElement(XNamespace.None + n, n));
            return el;
        }

        /// <summary>Rebuilds the template data XML. Existing field values (incl. rich content) are kept; new fields are added, chosen removed fields are dropped.</summary>
        public static string BuildXml(FieldSource fs, string entity, byte[] docx, IEnumerable<RelationshipInfo> relationships,
            HashSet<string> excludeNew, HashSet<string> remove)
        {
            var existingRoot = LoadDataRoot(docx);
            var existingEntity = existingRoot?.Elements().FirstOrDefault();

            // Word maps content controls by the namespace registered in itemProps, so that one wins.
            // This also repairs data parts written with a wrong namespace by older versions of this tool.
            var registered = RegisteredNamespace(docx, entity);
            XNamespace ns = registered != null ? (XNamespace)registered
                : existingRoot != null && existingRoot.Name.Namespace != XNamespace.None ? existingRoot.Name.Namespace
                : (XNamespace)(NsPrefix + entity + "/" + (fs.TypeCode(entity) ?? 1) + "/");

            var withLabels = fs.UsesLabels(entity, existingEntity);
            var ent = MergeFields(entity, fs.FieldsFor(entity, withLabels).Keys, existingEntity, excludeNew, remove);
            var used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var existingRels = existingEntity?.Elements().Where(c => c.HasElements).ToList() ?? new List<XElement>();
            foreach (var r in relationships)
            {
                if (r.Preserved != null) { ent.Add(new XElement(r.Preserved)); continue; }
                used.TryGetValue(r.SchemaName, out var n);
                used[r.SchemaName] = n + 1;
                var same = existingRels.Where(c => string.Equals(c.Name.LocalName, r.SchemaName, StringComparison.OrdinalIgnoreCase)).ToList();
                var old = same.Skip(n).FirstOrDefault() ?? same.FirstOrDefault();
                var fieldsEntity = r.FieldsEntity ?? r.RelatedEntity;
                if (old != null && IsLegacyMirror(fs, fieldsEntity, old)) { ent.Add(new XElement(old)); continue; }
                ent.Add(MergeFields(r.SchemaName, fs.FieldsFor(r.FieldsEntity ?? r.RelatedEntity, withLabels).Keys, old, excludeNew, remove));
            }
            var doc = new XElement(ns + "DocumentTemplate", ent);
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + doc.ToString(SaveOptions.None);
        }

        /// <summary>Describes a data-namespace mismatch that the next refresh will repair, or null if none.</summary>
        public static string NamespaceRepair(byte[] docx, string entity)
        {
            var registered = RegisteredNamespace(docx, entity);
            var actual = LoadDataRoot(docx)?.Name.NamespaceName;
            if (registered == null || actual == null || string.Equals(registered, actual, StringComparison.OrdinalIgnoreCase)) return null;
            return $"Word XML mapping repaired: data namespace '{actual}' -> '{registered}'";
        }

        static string RegisteredNamespace(byte[] docx, string entity)
        {
            var prefix = NsPrefix + entity + "/";
            using (var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read))
                foreach (var p in zip.Entries.Where(x => Regex.IsMatch(x.FullName, @"^customXml/itemProps\d+\.xml$", RegexOptions.IgnoreCase)))
                    using (var sr = new StreamReader(p.Open()))
                    {
                        var m = Regex.Match(sr.ReadToEnd(), "uri=\"(" + Regex.Escape(prefix) + "[^\"]*)\"", RegexOptions.IgnoreCase);
                        if (m.Success) return m.Groups[1].Value;
                    }
            return null;
        }

        static XElement LoadDataRoot(byte[] docx)
        {
            using (var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read))
            {
                var e = FindDataPart(zip);
                if (e == null) return null;
                using (var s = e.Open()) return XDocument.Load(s).Root;
            }
        }

        /// <summary>Relationship elements already present in the template data XML.</summary>
        public static List<XElement> ExistingRelationshipElements(byte[] docx)
        {
            var ent = LoadDataRoot(docx)?.Elements().FirstOrDefault();
            return ent == null ? new List<XElement>() : ent.Elements().Where(c => c.HasElements).ToList();
        }

        /// <summary>All metadata relationships sharing a name with a template element are preselected; unmatched elements are preserved as-is.</summary>
        public static List<RelationshipInfo> MergeWithExisting(List<RelationshipInfo> rels, List<XElement> existing, out HashSet<RelationshipInfo> preselected)
        {
            var all = new List<RelationshipInfo>(rels);
            preselected = new HashSet<RelationshipInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in existing)
            {
                var n = el.Name.LocalName;
                var matches = rels.Where(r => string.Equals(r.SchemaName, n, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count > 0)
                {
                    if (seen.Add(n)) foreach (var m in matches) preselected.Add(m);
                    continue;
                }
                var p = new RelationshipInfo { SchemaName = n, Kind = "existing", Preserved = el };
                all.Add(p);
                preselected.Add(p);
            }
            return all;
        }

        static ZipArchiveEntry FindDataPart(ZipArchive zip)
        {
            foreach (var e in zip.Entries.Where(x => Regex.IsMatch(x.FullName, @"^customXml/item\d+\.xml$", RegexOptions.IgnoreCase)))
            {
                try
                {
                    using (var s = e.Open())
                    {
                        var root = XDocument.Load(s).Root;
                        if (root != null && root.Name.NamespaceName.StartsWith(NsPrefix, StringComparison.OrdinalIgnoreCase))
                            return e;
                    }
                }
                catch (XmlException) { }
            }
            return null;
        }

        /// <summary>Checks that the template data part is present, wired to its itemProps/rels, and registered under its own namespace.</summary>
        public static string VerifyDataPart(byte[] docx)
        {
            using (var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read))
            {
                var part = FindDataPart(zip);
                if (part == null) return "the template data part (customXml) is missing, so Word's XML mapping would be lost";
                string ns;
                using (var s = part.Open()) ns = XDocument.Load(s).Root.Name.NamespaceName;

                var name = Path.GetFileName(part.FullName);
                if (zip.GetEntry("customXml/_rels/" + name + ".rels") == null)
                    return "the relationship file for the data part is missing (customXml/_rels/" + name + ".rels)";

                var registered = false;
                foreach (var p in zip.Entries.Where(x => Regex.IsMatch(x.FullName, @"^customXml/itemProps\d+\.xml$", RegexOptions.IgnoreCase)))
                    using (var sr = new StreamReader(p.Open()))
                        if (sr.ReadToEnd().IndexOf(ns, StringComparison.OrdinalIgnoreCase) >= 0) registered = true;
                if (!registered)
                    return "the data namespace '" + ns + "' is not registered in the document's itemProps, so Word would not map it";
            }
            return null;
        }

        /// <summary>XPaths of content-control bindings to the template data that match no element in it.</summary>
        public static List<string> UnresolvedBindings(byte[] docx)
        {
            var res = new List<string>();
            using (var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read))
            {
                var part = FindDataPart(zip);
                if (part == null) return res;
                XDocument data;
                using (var s = part.Open()) data = XDocument.Load(s);

                foreach (var e in zip.Entries.Where(x => Regex.IsMatch(x.FullName, @"^word/(document|header\d*|footer\d*)\.xml$", RegexOptions.IgnoreCase)))
                {
                    XDocument d;
                    using (var s = e.Open()) d = XDocument.Load(s);
                    foreach (var b in d.Descendants(W + "dataBinding"))
                    {
                        var xp = (string)b.Attribute(W + "xpath");
                        var pm = (string)b.Attribute(W + "prefixMappings") ?? "";
                        if (xp == null || pm.IndexOf("document-template", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        var nsm = new XmlNamespaceManager(new NameTable());
                        foreach (Match m in Regex.Matches(pm, @"xmlns:(\w+)=['""]([^'""]*)['""]"))
                            nsm.AddNamespace(m.Groups[1].Value, m.Groups[2].Value);
                        try
                        {
                            var r = data.XPathEvaluate(xp, nsm) as IEnumerable;
                            if (r == null || !r.Cast<object>().Any()) res.Add(xp);
                        }
                        catch (XPathException) { }
                    }
                }
            }
            return res.Distinct().ToList();
        }

        static readonly Regex NsRx = new Regex(@"urn:microsoft-crm/document-template/([^/""'\s<>]+)/(\d+)/", RegexOptions.IgnoreCase);

        /// <summary>Outcome of checking one template against the connected environment.</summary>
        public class DeployFinding
        {
            public Entity Template;
            public string Entity;
            public string Embedded;   // e.g. "10142", or "10142, 10150" when mixed
            public int? Target;
            public string Verdict;    // OK, Needs re-target, Broken, No data part
            public string Detail;
            public bool CanRepair;
            public byte[] Docx;
        }

        static bool IsXmlPart(string name) => name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);

        /// <summary>Compares the entity type code embedded in the template with this environment's code for the table.</summary>
        public static DeployFinding CheckDeployment(IOrganizationService svc, Entity tpl, byte[] docx, Dictionary<string, int?> codes)
        {
            var entity = tpl.GetAttributeValue<string>("associatedentitytypecode") ?? "";
            var f = new DeployFinding { Template = tpl, Entity = entity, Docx = docx };
            var found = new List<Match>();
            using (var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read))
                foreach (var e in zip.Entries.Where(x => IsXmlPart(x.FullName) && (x.FullName.StartsWith("customXml/", StringComparison.OrdinalIgnoreCase) || x.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase))))
                    using (var sr = new StreamReader(e.Open()))
                        foreach (Match m in NsRx.Matches(sr.ReadToEnd())) found.Add(m);

            if (found.Count == 0 || FindDataPartExists(docx) == false)
            {
                f.Verdict = "No data part";
                f.Detail = "No Dynamics data mapping in this file. Run Refresh metadata to rebuild it.";
                return f;
            }
            var own = found.Where(m => string.Equals(m.Groups[1].Value, entity, StringComparison.OrdinalIgnoreCase)).ToList();
            f.Embedded = string.Join(", ", own.Select(m => m.Groups[2].Value).Distinct());
            if (own.Count == 0)
            {
                f.Verdict = "Broken";
                f.Detail = $"Mapped to '{found[0].Groups[1].Value}', but the template belongs to '{entity}'.";
                return f;
            }
            if (!codes.TryGetValue(entity, out var code))
            {
                try { code = GetEntityMetadata(svc, entity, EntityFilters.Entity).ObjectTypeCode; }
                catch (Exception) { code = null; }
                codes[entity] = code;
            }
            f.Target = code;
            if (code == null)
            {
                f.Verdict = "Broken";
                f.Detail = $"Table '{entity}' does not exist in this environment.";
                return f;
            }
            var wrong = own.Where(m => m.Groups[2].Value != code.Value.ToString()).ToList();
            if (wrong.Count > 0)
            {
                f.Verdict = "Needs re-target";
                f.Detail = $"Mapped to type code {f.Embedded}; this environment uses {code}.";
                f.CanRepair = true;
                return f;
            }
            var missing = UnresolvedBindings(docx).Count;
            var problem = VerifyDataPart(docx);
            if (problem != null) { f.Verdict = "Broken"; f.Detail = char.ToUpper(problem[0]) + problem.Substring(1) + "."; return f; }
            if (missing > 0) { f.Verdict = "Broken"; f.Detail = $"{missing} content control(s) point at data that is not in the template."; return f; }
            f.Verdict = "OK";
            f.Detail = $"Type code {code} matches.";
            return f;
        }

        static bool FindDataPartExists(byte[] docx)
        {
            using (var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read)) return FindDataPart(zip) != null;
        }

        /// <summary>Rewrites the entity type code in the data namespace everywhere it appears (data part, itemProps, content-control bindings).</summary>
        public static byte[] RetargetTypeCode(byte[] docx, string entity, int newCode)
        {
            var output = new MemoryStream();
            using (var inZip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read))
            using (var outZip = new ZipArchive(output, ZipArchiveMode.Create, true))
                foreach (var e in inZip.Entries)
                {
                    var ne = outZip.CreateEntry(e.FullName, CompressionLevel.Optimal);
                    using (var os = ne.Open())
                    using (var ins = e.Open())
                    {
                        if (!IsXmlPart(e.FullName)) { ins.CopyTo(os); continue; }
                        var ms = new MemoryStream(); ins.CopyTo(ms);
                        var raw = ms.ToArray();
                        string text;
                        using (var sr = new StreamReader(new MemoryStream(raw))) text = sr.ReadToEnd();
                        var changed = NsRx.Replace(text, m => string.Equals(m.Groups[1].Value, entity, StringComparison.OrdinalIgnoreCase)
                            ? NsPrefix + m.Groups[1].Value + "/" + newCode + "/" : m.Value);
                        var bytes = changed == text ? raw : new UTF8Encoding(false).GetBytes(changed);
                        os.Write(bytes, 0, bytes.Length);
                    }
                }
            return output.ToArray();
        }

        /// <summary>Returns a copy of the docx with the template data XML part replaced.</summary>
        public static byte[] ReplaceDataXml(byte[] docx, string newXml)
        {
            var output = new MemoryStream();
            using (var inZip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read))
            using (var outZip = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                var target = FindDataPart(inZip);
                if (target == null)
                    throw new InvalidOperationException("No Dynamics 365 template data part (customXml) found in this document.");
                foreach (var e in inZip.Entries)
                {
                    var ne = outZip.CreateEntry(e.FullName, CompressionLevel.Optimal);
                    using (var os = ne.Open())
                    {
                        if (e.FullName == target.FullName)
                        {
                            var bytes = new UTF8Encoding(false).GetBytes(newXml);
                            os.Write(bytes, 0, bytes.Length);
                        }
                        else using (var ins = e.Open()) ins.CopyTo(os);
                    }
                }
            }
            return output.ToArray();
        }
    }
}
