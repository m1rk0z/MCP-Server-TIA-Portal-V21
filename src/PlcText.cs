// PlcText.cs - lettura offline dei file esportati dal PLC.
//
// Tutto qui lavora sui file (SimaticML .xml e sorgenti .scl/.awl/.db/.udt),
// senza TIA Portal e senza Openness, quindi si prova anche su un PC senza TIA:
//   - cosa contiene un file (tipo, nome, linguaggio, blocco F, istanza di...);
//   - chi usa cosa (where-used) e chi e toccato da una modifica;
//   - quanto e grave una modifica, confrontando le interfacce e non le righe;
//   - l'ordine in cui importare un insieme di file.
//
// La lettura dei riferimenti e testuale (nomi tra virgolette, CallInfo,
// InstanceOfName, accessi a variabili globali): trova i riferimenti per nome,
// non quelli indiretti (puntatori, ANY, accessi assoluti).
//
// Idee di partenza da TIA NSVCI (github.com/Fainty29/TIA-NSVCI, licenza MIT):
// ordine degli import, gravita delle modifiche, grafo delle dipendenze. Il codice
// qui e scritto da capo per i formati che esporta questo server.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace TiaMcp
{
    /// <summary>Un file esportato e cosa contiene.</summary>
    public class PlcFile
    {
        public string File;
        public string Format;          // "xml" o "source"
        public string Kind;            // FB, FC, OB, GlobalDB, InstanceDB, ArrayDB, PlcType, TagTable, Source
        public string Name;            // il primo oggetto dichiarato
        public List<string> Declares = new List<string>();   // tutti gli oggetti che il file crea
        public List<string> DeclaredKinds = new List<string>();
        public string Language;
        public bool Failsafe;
        public string InstanceOf;
        public int? Number;
        public List<string> Tags = new List<string>();        // solo tabelle di variabili
        public List<string> References = new List<string>();  // nomi citati (non ancora risolti)
        public string Error;

        public JObj Describe()
        {
            return new JObj()
                .Set("file", File)
                .Set("kind", Kind)
                .Set("name", Name)
                .Set("declares", Declares.Count > 1 ? Declares : null)
                .Set("language", Language)
                .Set("failsafe", Failsafe ? (object)true : null)
                .Set("instance_of", InstanceOf);
        }
    }

    /// <summary>Un elemento di interfaccia: quello su cui contano gli altri oggetti.</summary>
    public class PlcMember
    {
        public string Path;       // Sezione/Nome[.Sotto]
        public string Section;
        public string Datatype;
        public bool Hmi = true;   // ExternalAccessible non disattivato
    }

    public class PlcInterface
    {
        public string Kind;
        public string Name;
        public int? Number;
        public bool? Optimized;
        public List<PlcMember> Members = new List<PlcMember>();
        public string Body = "";      // logica e valori, senza commenti e interfaccia
        public string Raw = "";       // testo completo normalizzato (per riconoscere i soli commenti)
    }

    public static class PlcText
    {
        public static readonly string[] SourceExtensions = { ".scl", ".awl", ".db", ".udt" };

        public static bool IsSource(string file)
        {
            string ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
            return Array.IndexOf(SourceExtensions, ext) >= 0;
        }

        public static bool IsReadable(string file)
        {
            string ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
            return ext == ".xml" || IsSource(file);
        }

        // ------------------------------------------------------------ sorgenti

        static readonly Regex Declaration = new Regex(
            "^\\s*(FUNCTION_BLOCK|FUNCTION|DATA_BLOCK|ORGANIZATION_BLOCK|TYPE)\\s+(?:\"([^\"]+)\"|([^\\s:;\"]+))",
            RegexOptions.IgnoreCase | RegexOptions.Multiline);

        /// <summary>I nomi dei blocchi e dei tipi che una sorgente dichiara: sono quelli che la generazione creerebbe o sovrascriverebbe.</summary>
        public static List<string> Declared(string text)
        {
            var result = new List<string>();
            foreach (Match m in Declaration.Matches(StripComments(text)))
            {
                string name = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                if (name.Length > 0 && !Contains(result, name)) result.Add(name);
            }
            return result;
        }

        static string KindOfKeyword(string keyword)
        {
            switch (keyword.ToUpperInvariant())
            {
                case "FUNCTION_BLOCK": return "FB";
                case "FUNCTION": return "FC";
                case "ORGANIZATION_BLOCK": return "OB";
                case "DATA_BLOCK": return "GlobalDB";
                case "TYPE": return "PlcType";
                default: return keyword;
            }
        }

        /// <summary>Commenti // e (* *) e blocchi di commento SCL tolti; le stringe tra apici restano.</summary>
        public static string StripComments(string text)
        {
            var sb = new StringBuilder(text.Length);
            int i = 0, n = text.Length;
            while (i < n)
            {
                char c = text[i];
                if (c == '\'')
                {
                    int j = text.IndexOf('\'', i + 1);
                    if (j < 0) j = n - 1;
                    sb.Append(text, i, j - i + 1);
                    i = j + 1;
                }
                else if (c == '/' && i + 1 < n && text[i + 1] == '/')
                {
                    int j = text.IndexOf('\n', i);
                    if (j < 0) j = n;
                    i = j;
                }
                else if (c == '(' && i + 1 < n && text[i + 1] == '*')
                {
                    int j = text.IndexOf("*)", i + 2, StringComparison.Ordinal);
                    i = j < 0 ? n : j + 2;
                    sb.Append(' ');
                }
                else if (c == '/' && i + 1 < n && text[i + 1] == '*')
                {
                    int j = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = j < 0 ? n : j + 2;
                    sb.Append(' ');
                }
                else { sb.Append(c); i++; }
            }
            return sb.ToString();
        }

        static readonly Regex Quoted = new Regex("\"([^\"\\r\\n]+)\"");

        // ------------------------------------------------------------- lettura

        /// <summary>Cosa contiene un file esportato. Non lancia eccezioni: un file illeggibile torna con Error.</summary>
        public static PlcFile Read(string file)
        {
            var f = new PlcFile { File = file };
            try
            {
                if (IsSource(file)) ReadSource(f, File.ReadAllText(file));
                else ReadXml(f, file);
            }
            catch (Exception ex) { f.Error = ex.Message; }
            return f;
        }

        static void ReadSource(PlcFile f, string text)
        {
            f.Format = "source";
            string clean = StripComments(text);
            foreach (Match m in Declaration.Matches(clean))
            {
                string name = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                if (name.Length == 0 || Contains(f.Declares, name)) continue;
                f.Declares.Add(name);
                f.DeclaredKinds.Add(KindOfKeyword(m.Groups[1].Value));
            }
            if (f.Declares.Count == 0) { f.Error = "no block or type declaration found"; return; }
            f.Name = f.Declares[0];
            f.Kind = f.Declares.Count == 1 ? f.DeclaredKinds[0] : "Source";
            string ext = Path.GetExtension(f.File).ToLowerInvariant();
            f.Language = ext == ".scl" ? "SCL" : ext == ".awl" ? "STL" : ext == ".db" ? "DB" : "UDT";
            // un DATA_BLOCK che nomina un FB e il suo DB di istanza: DATA_BLOCK "x" ... "FB"  (senza VAR)
            if (f.Declares.Count == 1 && f.Kind == "GlobalDB")
            {
                Match inst = Regex.Match(clean, "DATA_BLOCK\\s+(?:\"[^\"]+\"|\\S+)[\\s\\S]*?(?:NON_RETAIN\\s+)?\"([^\"]+)\"\\s*BEGIN",
                                         RegexOptions.IgnoreCase);
                if (inst.Success && clean.IndexOf("VAR", StringComparison.OrdinalIgnoreCase) < 0 &&
                    clean.IndexOf("STRUCT", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    f.Kind = "InstanceDB";
                    f.DeclaredKinds[0] = "InstanceDB";
                    f.InstanceOf = inst.Groups[1].Value;
                }
            }
            foreach (Match q in Quoted.Matches(clean))
            {
                string name = q.Groups[1].Value;
                if (!Contains(f.Declares, name) && !Contains(f.References, name)) f.References.Add(name);
            }
            if (f.InstanceOf != null && !Contains(f.References, f.InstanceOf)) f.References.Add(f.InstanceOf);
        }

        static XmlElement RootObject(XmlDocument doc)
        {
            if (doc.DocumentElement == null) return null;
            foreach (XmlNode node in doc.DocumentElement.ChildNodes)
            {
                var e = node as XmlElement;
                if (e == null || e.Name == "Engineering" || e.Name == "DocumentInfo") continue;
                return e;
            }
            return null;
        }

        static XmlElement Child(XmlElement parent, string localName)
        {
            if (parent == null) return null;
            foreach (XmlNode n in parent.ChildNodes)
            {
                var e = n as XmlElement;
                if (e != null && e.LocalName == localName) return e;
            }
            return null;
        }

        static string ChildText(XmlElement parent, string localName)
        {
            XmlElement e = Child(parent, localName);
            return e == null ? null : e.InnerText.Trim();
        }

        /// <summary>
        /// Il tipo di oggetto dall'elemento radice. Dalla V14: SW.Blocks.FB, SW.Types.PlcStruct,
        /// SW.Tags.PlcTagTable. In V13: SW.CodeBlock con &lt;Type&gt; FB/FC/OB e SW.DataBlock con
        /// &lt;DatablockType&gt; IDBofFB (istanza) o SharedDB (globale).
        /// </summary>
        static string KindOfElement(string element, XmlElement attrs)
        {
            if (element.StartsWith("SW.Blocks.", StringComparison.Ordinal)) return element.Substring(10);
            if (element.StartsWith("SW.Types.", StringComparison.Ordinal) || element == "SW.ControllerDatatype") return "PlcType";
            if (element.StartsWith("SW.Tags.PlcTagTable", StringComparison.Ordinal) || element == "SW.ControllerTagTable") return "TagTable";
            if (element == "SW.CodeBlock") return ChildText(attrs, "Type") ?? element;
            if (element == "SW.DataBlock")
            {
                string type = ChildText(attrs, "DatablockType") ?? "";
                return type.StartsWith("IDBof", StringComparison.OrdinalIgnoreCase) ? "InstanceDB" : "GlobalDB";
            }
            return element;
        }

        static void ReadXml(PlcFile f, string file)
        {
            f.Format = "xml";
            var doc = new XmlDocument();
            doc.Load(file);
            XmlElement root = RootObject(doc);
            if (root == null) { f.Error = "no object in the XML"; return; }

            XmlElement attrs = Child(root, "AttributeList");
            f.Name = ChildText(attrs, "Name");
            f.Kind = KindOfElement(root.Name, attrs);

            f.Language = ChildText(attrs, "ProgrammingLanguage");
            f.Failsafe = f.Language != null && f.Language.StartsWith("F_", StringComparison.OrdinalIgnoreCase);
            f.InstanceOf = ChildText(attrs, "InstanceOfName");
            int number;
            if (int.TryParse(ChildText(attrs, "Number") ?? "", out number)) f.Number = number;
            if (!string.IsNullOrEmpty(f.Name)) { f.Declares.Add(f.Name); f.DeclaredKinds.Add(f.Kind); }
            else f.Error = "cannot read the object name";

            if (f.Kind == "TagTable")
            {
                foreach (XmlElement tag in root.GetElementsByTagName("*"))
                {
                    if (tag.Name != "SW.Tags.PlcTag" && tag.Name != "SW.ControllerTag") continue;
                    string tn = ChildText(Child(tag, "AttributeList"), "Name");
                    if (!string.IsNullOrEmpty(tn)) f.Tags.Add(tn);
                }
            }

            var refs = new List<string>();
            if (!string.IsNullOrEmpty(f.InstanceOf)) refs.Add(f.InstanceOf);
            foreach (XmlElement e in root.GetElementsByTagName("*"))
            {
                string dt = e.GetAttribute("Datatype");
                if (dt.Length > 0)
                    foreach (Match q in Quoted.Matches(dt)) refs.Add(q.Groups[1].Value);
                if (e.LocalName == "CallInfo")
                {
                    string cn = e.GetAttribute("Name");
                    if (cn.Length > 0) refs.Add(cn);
                }
                if ((e.LocalName == "Access" || e.LocalName == "Instance") && e.GetAttribute("Scope") == "GlobalVariable")
                {
                    // il primo Component del simbolo e il nome globale (DB o variabile della tabella)
                    XmlElement holder = Child(e, "Symbol") ?? e;
                    XmlElement comp = Child(holder, "Component");
                    if (comp != null && comp.GetAttribute("Name").Length > 0) refs.Add(comp.GetAttribute("Name"));
                }
            }
            foreach (string r in refs)
                if (!Contains(f.Declares, r) && !Contains(f.References, r)) f.References.Add(r);
        }

        /// <summary>I file leggibili di una cartella (anche sottocartelle), in ordine di nome.</summary>
        public static List<PlcFile> ReadFolder(string dir)
        {
            if (!Directory.Exists(dir)) throw new McpError("No such directory: " + dir);
            var files = new List<string>();
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                // i backup di plc_import non sono parte dell'export
                string rel = "\\" + f.Substring(dir.Length).Replace('/', '\\').TrimStart('\\');
                if (rel.IndexOf("\\_tia-mcp-backup\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (IsReadable(f)) files.Add(f);
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            var result = new List<PlcFile>();
            foreach (string f in files) result.Add(Read(f));
            return result;
        }

        // --------------------------------------------------------- where-used

        public class Index
        {
            public readonly List<PlcFile> Files;
            // nome oggetto -> file che lo dichiara
            public readonly Dictionary<string, PlcFile> Owner = new Dictionary<string, PlcFile>(StringComparer.OrdinalIgnoreCase);
            // nome variabile -> tabella
            public readonly Dictionary<string, PlcFile> TagOwner = new Dictionary<string, PlcFile>(StringComparer.OrdinalIgnoreCase);
            // oggetto -> oggetti che usa / che lo usano (nomi canonici degli oggetti)
            public readonly Dictionary<string, List<string>> Uses = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, List<string>> UsedBy = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Duplicates = new List<string>();

            public Index(List<PlcFile> files)
            {
                Files = files;
                foreach (PlcFile f in files)
                {
                    if (f.Error != null) continue;
                    foreach (string d in f.Declares)
                    {
                        if (Owner.ContainsKey(d)) { if (!Contains(Duplicates, d)) Duplicates.Add(d); continue; }
                        Owner[d] = f;
                        Uses[d] = new List<string>();
                        UsedBy[d] = new List<string>();
                    }
                    foreach (string t in f.Tags) if (!TagOwner.ContainsKey(t)) TagOwner[t] = f;
                }
                // nelle sorgenti un DB "di un tipo" si scrive come uno di istanza: se il
                // tipo nominato e un tipo di dati, e un DB globale
                foreach (PlcFile f in files)
                {
                    PlcFile of;
                    if (f.Error != null || f.Kind != "InstanceDB" || f.Format != "source" || f.InstanceOf == null) continue;
                    if (Owner.TryGetValue(f.InstanceOf, out of) && of.Kind == "PlcType")
                    {
                        f.Kind = "GlobalDB";
                        if (f.DeclaredKinds.Count > 0) f.DeclaredKinds[0] = "GlobalDB";
                        f.InstanceOf = null;
                    }
                }
                foreach (PlcFile f in files)
                {
                    if (f.Error != null) continue;
                    foreach (string r in f.References)
                    {
                        string target = Resolve(r);
                        if (target == null) continue;
                        foreach (string d in f.Declares)
                        {
                            if (string.Equals(d, target, StringComparison.OrdinalIgnoreCase)) continue;
                            if (!Owner.ContainsKey(d) || Owner[d] != f) continue;
                            AddEdge(d, target);
                        }
                    }
                }
            }

            /// <summary>Il nome dell'oggetto a cui porta un riferimento: un oggetto, o la tabella di una variabile.</summary>
            public string Resolve(string reference)
            {
                PlcFile f;
                if (Owner.TryGetValue(reference, out f)) return Canonical(reference);
                if (TagOwner.TryGetValue(reference, out f)) return f.Name;
                return null;
            }

            string Canonical(string name)
            {
                foreach (string k in Owner.Keys) if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) return k;
                return name;
            }

            void AddEdge(string from, string to)
            {
                if (!Contains(Uses[from], to)) Uses[from].Add(to);
                if (!Contains(UsedBy[to], from)) UsedBy[to].Add(from);
            }

            /// <summary>Chi e toccato da una modifica di name: la chiusura sugli archi "usato da", con la distanza.</summary>
            public List<KeyValuePair<string, int>> Affected(string name)
            {
                var result = new List<KeyValuePair<string, int>>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                seen.Add(name);
                var frontier = new List<string> { name };
                int depth = 0;
                while (frontier.Count > 0)
                {
                    depth++;
                    var next = new List<string>();
                    foreach (string n in frontier)
                    {
                        List<string> users;
                        if (!UsedBy.TryGetValue(n, out users)) continue;
                        foreach (string u in users)
                        {
                            if (!seen.Add(u)) continue;
                            result.Add(new KeyValuePair<string, int>(u, depth));
                            next.Add(u);
                        }
                    }
                    frontier = next;
                }
                return result;
            }

            JObj Brief(string name)
            {
                PlcFile f = Owner[name];
                return new JObj().Set("name", name).Set("kind", KindOf(f, name)).Set("file", f.File);
            }

            public JObj WhereUsed(string name, bool transitive)
            {
                string obj = null;
                string tagTable = null;
                if (Owner.ContainsKey(name)) obj = Canonical(name);
                else if (TagOwner.ContainsKey(name)) tagTable = TagOwner[name].Name;
                if (obj == null && tagTable == null)
                    throw new McpError("'" + name + "' is not declared in any file of the folder (blocks, data types, " +
                                       "tag tables and their tags are indexed).");

                var result = new JObj().Set("name", name);
                if (tagTable != null)
                {
                    // una variabile: chi la cita per nome
                    var users = new List<JObj>();
                    foreach (PlcFile f in Files)
                    {
                        if (f.Error != null || !Contains(f.References, name)) continue;
                        foreach (string d in f.Declares) users.Add(new JObj().Set("name", d).Set("kind", KindOf(f, d)).Set("file", f.File));
                    }
                    return result.Set("kind", "Tag").Set("tag_table", tagTable).Set("used_by", users).Set("uses", new List<JObj>());
                }

                var uses = new List<JObj>();
                foreach (string u in Uses[obj]) uses.Add(Brief(u));
                var usedBy = new List<JObj>();
                foreach (string u in UsedBy[obj]) usedBy.Add(Brief(u));
                result.Set("name", obj).Set("kind", KindOf(Owner[obj], obj)).Set("file", Owner[obj].File)
                      .Set("uses", uses).Set("used_by", usedBy);
                if (transitive)
                {
                    var affected = new List<JObj>();
                    foreach (KeyValuePair<string, int> a in Affected(obj)) affected.Add(Brief(a.Key).Set("distance", a.Value));
                    result.Set("affected_by_a_change", affected);
                }
                return result;
            }
        }

        static string KindOf(PlcFile f, string name)
        {
            for (int i = 0; i < f.Declares.Count && i < f.DeclaredKinds.Count; i++)
                if (string.Equals(f.Declares[i], name, StringComparison.OrdinalIgnoreCase)) return f.DeclaredKinds[i];
            return f.Kind;
        }

        // ------------------------------------------------------ ordine di import

        /// <summary>
        /// Gruppo di un file nell'ordine di import: costanti prima dei tipi, tipi
        /// prima del codice, il codice prima dei DB che ne dipendono.
        ///   1 tabelle di variabili, 2 tipi di dati, 3 FB/FC e sorgenti di codice,
        ///   4 OB, 5 DB globali, 6 DB di istanza.
        /// </summary>
        public static int Rank(PlcFile f)
        {
            switch (f.Kind)
            {
                case "TagTable": return 1;
                case "PlcType": return 2;
                case "FB": case "FC": return 3;
                case "OB": return 4;
                case "GlobalDB": case "ArrayDB": return 5;
                case "InstanceDB": return 6;
                case "Source":
                    int best = 9;
                    foreach (string k in f.DeclaredKinds)
                    {
                        int r = k == "PlcType" ? 2 : (k == "FB" || k == "FC") ? 3 : k == "OB" ? 4 : 5;
                        if (r < best) best = r;
                    }
                    return best;
                default: return 7;
            }
        }

        /// <summary>
        /// L'ordine di import: per gruppo (Rank), e dentro il gruppo chi e usato
        /// prima di chi lo usa. Un ciclo non blocca: i file rimasti vanno in coda
        /// nell'ordine in cui sono arrivati.
        /// </summary>
        public static List<PlcFile> Order(List<PlcFile> files)
        {
            var byRank = new SortedDictionary<int, List<PlcFile>>();
            foreach (PlcFile f in files)
            {
                int r = Rank(f);
                if (!byRank.ContainsKey(r)) byRank[r] = new List<PlcFile>();
                byRank[r].Add(f);
            }

            var result = new List<PlcFile>();
            foreach (KeyValuePair<int, List<PlcFile>> group in byRank)
            {
                List<PlcFile> left = new List<PlcFile>(group.Value);
                var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (left.Count > 0)
                {
                    PlcFile ready = null;
                    foreach (PlcFile f in left)
                    {
                        bool waits = false;
                        foreach (string r in f.References)
                        {
                            if (placed.Contains(r)) continue;
                            foreach (PlcFile other in left)
                                if (other != f && Contains(other.Declares, r)) { waits = true; break; }
                            if (waits) break;
                        }
                        if (!waits) { ready = f; break; }
                    }
                    if (ready == null) ready = left[0];   // ciclo: si va avanti nell'ordine dato
                    left.Remove(ready);
                    foreach (string d in ready.Declares) placed.Add(d);
                    result.Add(ready);
                }
            }
            return result;
        }

        // ------------------------------------------------------- interfacce

        /// <summary>Interfaccia, corpo e testo normalizzato di un file esportato.</summary>
        public static PlcInterface Interface(string file)
        {
            return IsSource(file) ? SourceInterface(File.ReadAllText(file)) : XmlInterface(file);
        }

        static string Squash(string s)
        {
            return Regex.Replace(s ?? "", "\\s+", " ").Trim();
        }

        static PlcInterface XmlInterface(string file)
        {
            var doc = new XmlDocument();
            doc.Load(file);
            XmlElement root = RootObject(doc);
            if (root == null) throw new McpError("No object in " + file);
            var it = new PlcInterface();
            XmlElement attrs = Child(root, "AttributeList");
            it.Name = ChildText(attrs, "Name");
            it.Kind = KindOfElement(root.Name, attrs);
            int number;
            if (int.TryParse(ChildText(attrs, "Number") ?? "", out number)) it.Number = number;
            string layout = ChildText(attrs, "MemoryLayout");
            if (layout != null) it.Optimized = string.Equals(layout, "Optimized", StringComparison.OrdinalIgnoreCase);

            XmlElement iface = Child(attrs, "Interface");
            if (iface != null)
            {
                foreach (XmlElement section in iface.GetElementsByTagName("*"))
                {
                    if (section.LocalName != "Section") continue;
                    // solo le sezioni dell'oggetto: quelle annidate descrivono il contenuto di un tipo usato
                    XmlNode up = section.ParentNode;
                    if (up == null || up.ParentNode != iface) continue;
                    string sname = section.GetAttribute("Name");
                    foreach (XmlNode n in section.ChildNodes)
                    {
                        var m = n as XmlElement;
                        if (m != null && m.LocalName == "Member") AddXmlMember(it, sname, sname, m);
                    }
                }
            }

            // testo normalizzato: senza DocumentInfo
            var copy = (XmlElement)root.CloneNode(true);
            it.Raw = Squash(copy.OuterXml);
            // corpo: senza interfaccia, commenti, titoli e testi
            XmlElement cAttrs = Child(copy, "AttributeList");
            if (cAttrs != null)
            {
                XmlElement ci = Child(cAttrs, "Interface");
                if (ci != null) cAttrs.RemoveChild(ci);
            }
            var drop = new List<XmlElement>();
            foreach (XmlElement e in copy.GetElementsByTagName("*"))
            {
                if (e.LocalName == "MultilingualText" || e.LocalName == "Comment" || e.LocalName == "LineComment" ||
                    e.LocalName == "Title" || e.LocalName == "Blank" || e.LocalName == "NewLine")
                    drop.Add(e);
            }
            foreach (XmlElement e in drop) if (e.ParentNode != null) e.ParentNode.RemoveChild(e);
            it.Body = Squash(copy.OuterXml);
            return it;
        }

        static void AddXmlMember(PlcInterface it, string section, string prefix, XmlElement m)
        {
            string path = prefix + "/" + m.GetAttribute("Name");
            if (prefix.IndexOf('/') >= 0) path = prefix + "." + m.GetAttribute("Name");
            var member = new PlcMember { Path = path, Section = section, Datatype = m.GetAttribute("Datatype") };
            XmlElement attrs = Child(m, "AttributeList");
            if (attrs != null)
                foreach (XmlNode n in attrs.ChildNodes)
                {
                    var b = n as XmlElement;
                    if (b != null && (b.GetAttribute("Name") == "ExternalAccessible" || b.GetAttribute("Name") == "HmiAccessible") &&
                        string.Equals(b.InnerText.Trim(), "false", StringComparison.OrdinalIgnoreCase)) member.Hmi = false;
                }
            it.Members.Add(member);
            foreach (XmlNode n in m.ChildNodes)
            {
                var sub = n as XmlElement;
                if (sub != null && sub.LocalName == "Member") AddXmlMember(it, section, path, sub);
            }
        }

        static readonly Regex VarSection = new Regex(
            "\\b(VAR_INPUT|VAR_OUTPUT|VAR_IN_OUT|VAR_TEMP|VAR_STAT|VAR\\s+CONSTANT|VAR\\s+RETAIN|VAR\\s+NON_RETAIN|VAR\\s+DB_SPECIFIC|VAR)\\b([\\s\\S]*?)\\bEND_VAR\\b",
            RegexOptions.IgnoreCase);
        static readonly Regex StructBlock = new Regex("\\bSTRUCT\\b([\\s\\S]*)\\bEND_STRUCT\\b\\s*;?", RegexOptions.IgnoreCase);
        static readonly Regex MemberLine = new Regex(
            "^\\s*\"?([A-Za-z_][\\w]*)\"?\\s*(\\{[^}]*\\})?\\s*:\\s*([^;]*?)\\s*(:=[^;]*)?;?\\s*$");

        static PlcInterface SourceInterface(string text)
        {
            string clean = StripComments(text);
            var it = new PlcInterface();
            Match decl = Declaration.Match(clean);
            if (decl.Success)
            {
                it.Name = decl.Groups[2].Success ? decl.Groups[2].Value : decl.Groups[3].Value;
                it.Kind = KindOfKeyword(decl.Groups[1].Value);
            }
            Match opt = Regex.Match(clean, "S7_Optimized_Access\\s*:=\\s*'(TRUE|FALSE)'", RegexOptions.IgnoreCase);
            if (opt.Success) it.Optimized = opt.Groups[1].Value.ToUpperInvariant() == "TRUE";

            // il corpo e dopo BEGIN; l'intestazione e il resto
            int begin = Regex.Match(clean, "\\bBEGIN\\b", RegexOptions.IgnoreCase).Index;
            string head = begin > 0 ? clean.Substring(0, begin) : clean;
            string body = begin > 0 ? clean.Substring(begin) : "";

            bool any = false;
            foreach (Match s in VarSection.Matches(head))
            {
                any = true;
                string section = SectionName(s.Groups[1].Value);
                ParseMembers(it, section, s.Groups[2].Value);
            }
            if (!any)
            {
                Match st = StructBlock.Match(head);
                if (st.Success) ParseMembers(it, "None", st.Groups[1].Value);
            }
            Match ret = Regex.Match(head, "FUNCTION\\s+(?:\"[^\"]+\"|\\S+)\\s*:\\s*([^\\s{]+)", RegexOptions.IgnoreCase);
            if (it.Kind == "FC" && ret.Success)
                it.Members.Add(new PlcMember { Path = "Return/Ret_Val", Section = "Return", Datatype = ret.Groups[1].Value });

            // VERSION, TITLE, AUTHOR, FAMILY, NAME sono intestazione descrittiva: non contano nel corpo
            string meta = Regex.Replace(head, "^\\s*(VERSION|TITLE|AUTHOR|FAMILY|NAME)\\s*[:=].*$", "",
                                        RegexOptions.IgnoreCase | RegexOptions.Multiline);
            meta = VarSection.Replace(meta, "");
            it.Body = Squash(meta) + " | " + Squash(body);
            it.Raw = Squash(text);
            return it;
        }

        static string SectionName(string keyword)
        {
            string k = Regex.Replace(keyword.ToUpperInvariant(), "\\s+", " ");
            switch (k)
            {
                case "VAR_INPUT": return "Input";
                case "VAR_OUTPUT": return "Output";
                case "VAR_IN_OUT": return "InOut";
                case "VAR_TEMP": return "Temp";
                case "VAR CONSTANT": return "Constant";
                default: return "Static";
            }
        }

        static void ParseMembers(PlcInterface it, string section, string text)
        {
            var stack = new List<string>();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (Regex.IsMatch(line, "^END_STRUCT\\b", RegexOptions.IgnoreCase))
                {
                    if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                    continue;
                }
                Match m = MemberLine.Match(line);
                if (!m.Success) continue;
                string name = m.Groups[1].Value;
                string type = Squash(m.Groups[3].Value);
                string prefix = section + (stack.Count == 0 ? "/" : "/" + string.Join(".", stack.ToArray()) + ".");
                var member = new PlcMember { Path = prefix + name, Section = section, Datatype = type };
                if (m.Groups[2].Success && Regex.IsMatch(m.Groups[2].Value, "ExternalAccessible\\s*:=\\s*'FALSE'", RegexOptions.IgnoreCase))
                    member.Hmi = false;
                bool opensStruct = Regex.IsMatch(type, "^STRUCT$", RegexOptions.IgnoreCase) ||
                                   Regex.IsMatch(type, "\\bOF\\s+STRUCT$", RegexOptions.IgnoreCase);
                if (opensStruct) member.Datatype = Regex.IsMatch(type, "^STRUCT$", RegexOptions.IgnoreCase) ? "Struct" : type;
                it.Members.Add(member);
                if (opensStruct) stack.Add(name);
            }
        }

        // ------------------------------------------------------------ gravita

        public enum Severity { None = 0, Cosmetic = 1, Behavioral = 2, Additive = 3, Breaking = 4, HmiBreaking = 5 }

        static bool InterfaceSection(string section)
        {
            return section != "Temp" && section != "Constant";
        }

        static bool HmiVisible(string kind)
        {
            return kind == "GlobalDB" || kind == "InstanceDB" || kind == "ArrayDB" || kind == "PlcType" || kind == "FB";
        }

        /// <summary>
        /// Quanto e grave passare da old a new per chi dipende dall'oggetto. Si
        /// confrontano le interfacce: togliere, rinominare o cambiare tipo a un
        /// membro rompe chi lo usa; aggiungere e sicuro solo con accesso ottimizzato.
        /// Una rottura su un membro visibile dall'HMI e la peggiore: l'HMI non si
        /// ricompila insieme al PLC e nessuno la segnala.
        /// </summary>
        public static JObj Compare(PlcInterface oldIf, PlcInterface newIf)
        {
            Severity sev = Severity.None;
            var reasons = new List<string>();

            if (!string.Equals(oldIf.Name, newIf.Name, StringComparison.Ordinal))
            {
                sev = Max(sev, Severity.Breaking);
                reasons.Add("renamed from '" + oldIf.Name + "' to '" + newIf.Name + "': every caller and HMI tag that uses the old name breaks");
            }
            if (oldIf.Number.HasValue && newIf.Number.HasValue && oldIf.Number.Value != newIf.Number.Value)
            {
                sev = Max(sev, Severity.Breaking);
                reasons.Add("number changed from " + oldIf.Number.Value + " to " + newIf.Number.Value + ": absolute accesses break");
            }

            var newByPath = new Dictionary<string, PlcMember>(StringComparer.OrdinalIgnoreCase);
            foreach (PlcMember m in newIf.Members) newByPath[m.Path] = m;
            var oldByPath = new Dictionary<string, PlcMember>(StringComparer.OrdinalIgnoreCase);
            foreach (PlcMember m in oldIf.Members) oldByPath[m.Path] = m;

            bool hmiKind = HmiVisible(newIf.Kind ?? oldIf.Kind);
            bool internalChange = false;

            foreach (PlcMember m in oldIf.Members)
            {
                PlcMember now;
                bool gone = !newByPath.TryGetValue(m.Path, out now);
                bool retyped = !gone && !string.Equals(Squash(m.Datatype), Squash(now.Datatype), StringComparison.OrdinalIgnoreCase);
                if (!gone && !retyped) continue;
                if (!InterfaceSection(m.Section)) { internalChange = true; continue; }
                Severity s = hmiKind && m.Hmi ? Severity.HmiBreaking : Severity.Breaking;
                sev = Max(sev, s);
                reasons.Add(gone
                    ? "member removed or renamed: " + m.Path + (s == Severity.HmiBreaking ? " (visible to the HMI)" : "")
                    : "member type changed: " + m.Path + " " + m.Datatype + " -> " + now.Datatype +
                      (s == Severity.HmiBreaking ? " (visible to the HMI)" : ""));
            }
            foreach (PlcMember m in newIf.Members)
            {
                if (oldByPath.ContainsKey(m.Path)) continue;
                if (!InterfaceSection(m.Section)) { internalChange = true; continue; }
                bool? optimized = newIf.Optimized ?? oldIf.Optimized;
                if (optimized == false)
                {
                    sev = Max(sev, Severity.Breaking);
                    reasons.Add("member added to a standard (not optimized) block: " + m.Path + " - the offsets after it move");
                }
                else
                {
                    sev = Max(sev, Severity.Additive);
                    reasons.Add("member added: " + m.Path + (optimized == null ? " (memory layout unknown: safe only if every user is optimized)" : ""));
                }
            }
            if (oldIf.Optimized.HasValue && newIf.Optimized.HasValue && oldIf.Optimized.Value != newIf.Optimized.Value)
            {
                sev = Max(sev, Severity.Breaking);
                reasons.Add("memory layout changed (optimized " + oldIf.Optimized.Value + " -> " + newIf.Optimized.Value + ")");
            }

            if (oldIf.Body != newIf.Body || internalChange)
            {
                sev = Max(sev, Severity.Behavioral);
                reasons.Add(internalChange ? "logic or temporary/constant variables changed" : "logic or start values changed");
            }
            else if (sev == Severity.None && oldIf.Raw != newIf.Raw)
            {
                sev = Severity.Cosmetic;
                reasons.Add("comments, titles or layout only");
            }

            return new JObj()
                .Set("name", newIf.Name ?? oldIf.Name)
                .Set("kind", newIf.Kind ?? oldIf.Kind)
                .Set("severity", sev.ToString())
                .Set("rank", (int)sev)
                .Set("reasons", reasons);
        }

        static Severity Max(Severity a, Severity b) { return (int)a >= (int)b ? a : b; }

        /// <summary>Confronto di due file, o di due cartelle accoppiando gli oggetti per nome.</summary>
        public static JObj CompareFiles(string oldPath, string newPath, int limit)
        {
            bool oldDir = Directory.Exists(oldPath), newDir = Directory.Exists(newPath);
            if (!oldDir && !File.Exists(oldPath)) throw new McpError("Not found: " + oldPath);
            if (!newDir && !File.Exists(newPath)) throw new McpError("Not found: " + newPath);
            if (oldDir != newDir) throw new McpError("Compare a file with a file or a folder with a folder.");

            if (!oldDir)
            {
                JObj one = Compare(Interface(oldPath), Interface(newPath));
                return new JObj().Set("changes", new List<JObj> { one.Set("old", oldPath).Set("new", newPath) });
            }

            List<PlcFile> olds = ReadFolder(oldPath), news = ReadFolder(newPath);
            var oldBy = new Dictionary<string, PlcFile>(StringComparer.OrdinalIgnoreCase);
            foreach (PlcFile f in olds) if (f.Error == null && f.Declares.Count == 1 && !oldBy.ContainsKey(f.Name)) oldBy[f.Name] = f;
            var newBy = new Dictionary<string, PlcFile>(StringComparer.OrdinalIgnoreCase);
            foreach (PlcFile f in news) if (f.Error == null && f.Declares.Count == 1 && !newBy.ContainsKey(f.Name)) newBy[f.Name] = f;

            var index = new Index(news);
            var changes = new List<JObj>();
            var skipped = new List<JObj>();
            foreach (PlcFile f in olds)
                if (f.Error != null || f.Declares.Count != 1)
                    skipped.Add(new JObj().Set("file", f.File).Set("why", f.Error ?? "declares more than one object: compare it file by file"));
            foreach (PlcFile f in news)
                if (f.Error != null || f.Declares.Count != 1)
                    skipped.Add(new JObj().Set("file", f.File).Set("why", f.Error ?? "declares more than one object: compare it file by file"));

            foreach (KeyValuePair<string, PlcFile> o in oldBy)
            {
                PlcFile n;
                JObj c;
                if (!newBy.TryGetValue(o.Key, out n))
                {
                    c = new JObj().Set("name", o.Key).Set("kind", o.Value.Kind).Set("severity", "Breaking").Set("rank", 4)
                        .Set("reasons", new List<string> { "object removed" }).Set("old", o.Value.File);
                }
                else
                {
                    if (File.ReadAllText(o.Value.File) == File.ReadAllText(n.File)) continue;
                    try { c = Compare(Interface(o.Value.File), Interface(n.File)); }
                    catch (Exception ex) { skipped.Add(new JObj().Set("file", n.File).Set("why", ex.Message)); continue; }
                    if (c.Str("severity") == "None") continue;
                    c.Set("old", o.Value.File).Set("new", n.File);
                }
                if (c.Int("rank", 0) >= 4 && index.Owner.ContainsKey(o.Key))
                {
                    var affected = new List<JObj>();
                    foreach (KeyValuePair<string, int> a in index.Affected(o.Key))
                        affected.Add(new JObj().Set("name", a.Key).Set("distance", a.Value));
                    c.Set("affected", affected);
                }
                changes.Add(c);
            }
            foreach (KeyValuePair<string, PlcFile> n in newBy)
                if (!oldBy.ContainsKey(n.Key))
                    changes.Add(new JObj().Set("name", n.Key).Set("kind", n.Value.Kind).Set("severity", "Additive").Set("rank", 3)
                        .Set("reasons", new List<string> { "new object" }).Set("new", n.Value.File));

            changes.Sort(delegate(JObj a, JObj b)
            {
                int r = b.Int("rank", 0).CompareTo(a.Int("rank", 0));
                return r != 0 ? r : string.Compare(a.Str("name"), b.Str("name"), StringComparison.OrdinalIgnoreCase);
            });
            int total = changes.Count;
            if (limit > 0 && changes.Count > limit) changes = changes.GetRange(0, limit);

            var counts = new JObj();
            foreach (string s in new[] { "HmiBreaking", "Breaking", "Additive", "Behavioral", "Cosmetic" })
            {
                int n = 0;
                foreach (JObj c in changes) if (c.Str("severity") == s) n++;
                counts.Set(s, n);
            }
            return new JObj().Set("changed", total).Set("counts", counts).Set("changes", changes).Set("skipped", skipped);
        }

        /// <summary>Stesso contenuto, a meno di DocumentInfo (data di export) e spazi.</summary>
        public static bool SameContent(string a, string b)
        {
            return Normalized(a) == Normalized(b);
        }

        static string Normalized(string file)
        {
            if (IsSource(file)) return Squash(File.ReadAllText(file));
            var doc = new XmlDocument();
            doc.Load(file);
            XmlElement root = RootObject(doc);
            return root == null ? Squash(doc.OuterXml) : Squash(root.OuterXml);
        }

        public static bool Contains(List<string> list, string name)
        {
            foreach (string s in list) if (string.Equals(s, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
