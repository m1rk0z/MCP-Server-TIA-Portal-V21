// PlcImport.cs - import sicuro di un insieme di file nel progetto offline.
//
// plc_import mette insieme tabelle di variabili, tipi, blocchi XML e sorgenti, e
// prima di toccare il progetto prepara un piano:
//   - ordine: tabelle, tipi (fra loro per dipendenza), FB/FC e sorgenti di
//     codice, OB, DB globali, DB di istanza;
//   - controlli: keep_safe, know-how, blocchi F (programma di sicurezza), DB di
//     istanza gia presenti (li rigenera TIA), oggetti gia presenti senza
//     overwrite, oggetti cambiati in TIA dopo l'export (con base_dir).
// Con apply=true, e solo se il piano non ha rifiuti (o con partial=true):
//   - esporta prima ogni oggetto che verra sostituito (backup);
//   - se chiesto, archivia il progetto (.zap);
//   - importa tutto dentro UNA transazione di Openness: al primo errore il
//     progetto torna com'era (dove la versione di TIA la offre);
//   - scrive una riga nel registro degli import.
// Non compila, non salva e non scarica: restano tia_compile, tia_save e TIA.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

namespace TiaMcp
{
    public partial class Plc
    {
        public class ImportOptionsSafe
        {
            public List<string> Files = new List<string>();
            public bool Overwrite;
            public List<string> KeepSafe = new List<string>();
            public string Group;
            public string BaseDir;
            public bool Apply;
            public bool Partial;
            public bool Archive;
            public string BackupDir;
        }

        class Step
        {
            public PlcFile File;
            public string Action;          // create, replace, skip, refuse
            public string Why;
            public List<string> Replaces = new List<string>();
            public List<string> Warnings = new List<string>();
            public string Group;
        }

        /// <summary>Oggetto del progetto con lo stesso nome: blocco, tipo o tabella. null se non c'e.</summary>
        JObj Lookup(string name, string kind)
        {
            if (kind == "TagTable")
            {
                var all = new List<TableAt>();
                CollectTableObjects(sw.TagTableGroup, "", all);
                foreach (TableAt t in all)
                    if (string.Equals(t.Table.Name, name, StringComparison.OrdinalIgnoreCase))
                        return new JObj().Set("kind", "TagTable").Set("group", t.Path).Set("protected", false).Set("failsafe", false);
                return null;
            }
            BlockAt b = FindBlock(name);
            if (b != null)
            {
                string lang = b.Block.ProgrammingLanguage.ToString();
                return new JObj().Set("kind", b.Block.GetType().Name).Set("group", b.Path)
                    .Set("protected", b.Block.IsKnowHowProtected)
                    .Set("failsafe", lang.StartsWith("F_", StringComparison.OrdinalIgnoreCase) ||
                                     TiaSession.Attr(b.Block, "IsFailsafe") == "True");
            }
            TypeAt t2 = FindType(name);
            if (t2 != null)
                return new JObj().Set("kind", "PlcType").Set("group", t2.Path).Set("protected", t2.Protected).Set("failsafe", false);
            return null;
        }

        List<Step> Plan(ImportOptionsSafe o, List<string> notes)
        {
            var files = new List<PlcFile>();
            var steps = new List<Step>();
            foreach (string path in o.Files)
            {
                PlcFile f = File.Exists(path) ? PlcText.Read(path) : new PlcFile { File = path, Error = "file not found" };
                if (f.Error == null && !PlcText.IsReadable(path)) f.Error = "not an export or source file (.xml, .scl, .awl, .db, .udt)";
                if (f.Error == null && f.Format == "xml" && f.Kind != "TagTable" && f.Kind != "PlcType" &&
                    Array.IndexOf(new[] { "FB", "FC", "OB", "GlobalDB", "InstanceDB", "ArrayDB" }, f.Kind) < 0)
                    f.Error = "not a PLC block, data type or tag table export (" + f.Kind + ")";
                if (f.Error != null)
                {
                    steps.Add(new Step { File = f, Action = "refuse", Why = f.Error });
                    continue;
                }
                files.Add(f);
            }

            // oggetti dichiarati due volte nello stesso import: non si sa quale vince
            var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (PlcFile f in files)
                foreach (string d in f.Declares)
                {
                    if (seen.ContainsKey(d)) notes.Add("'" + d + "' is declared by two files: " + seen[d] + " and " + f.File);
                    else seen[d] = f.File;
                }

            Dictionary<string, PlcFile> baseFiles = null;
            if (!string.IsNullOrEmpty(o.BaseDir))
            {
                baseFiles = new Dictionary<string, PlcFile>(StringComparer.OrdinalIgnoreCase);
                foreach (PlcFile b in PlcText.ReadFolder(o.BaseDir))
                    if (b.Error == null && b.Declares.Count == 1 && !baseFiles.ContainsKey(b.Name)) baseFiles[b.Name] = b;
            }

            foreach (PlcFile f in PlcText.Order(files))
            {
                var s = new Step { File = f, Action = "create", Group = o.Group };
                if (f.Failsafe)
                {
                    s.Action = "refuse";
                    s.Why = "F-block (safety program): change it in TIA Portal with the safety program password, not by import";
                }
                if (s.Action != "refuse" && f.Format == "source" && !o.Overwrite && FindSource(Path.GetFileName(f.File)) != null)
                {
                    s.Action = "refuse";
                    s.Why = "an external source named '" + Path.GetFileName(f.File) + "' is already in the project: pass overwrite=true to replace it";
                }
                for (int i = 0; i < f.Declares.Count && s.Action != "refuse"; i++)
                {
                    string name = f.Declares[i];
                    string kind = i < f.DeclaredKinds.Count ? f.DeclaredKinds[i] : f.Kind;
                    if (Listed(o.KeepSafe, name)) { s.Action = "refuse"; s.Why = "'" + name + "' is listed in keep_safe"; break; }
                    JObj existing = Lookup(name, kind == "TagTable" ? "TagTable" : kind);
                    if (existing == null) continue;
                    if (existing.Bool("protected", false)) { s.Action = "refuse"; s.Why = "'" + name + "' in the project is know-how protected"; break; }
                    if (existing.Bool("failsafe", false))
                    {
                        s.Action = "refuse";
                        s.Why = "'" + name + "' in the project is an F-block (safety program): change it in TIA Portal, not by import";
                        break;
                    }
                    if (existing.Str("kind") == "InstanceDB" && f.Kind == "InstanceDB")
                    {
                        s.Action = "skip";
                        s.Why = "instance DB already in the project: TIA regenerates it from its FB at the next compile";
                        break;
                    }
                    if (!o.Overwrite)
                    {
                        string g = existing.Str("group");
                        s.Action = "refuse";
                        s.Why = "'" + name + "' is already in the project (group '" + (string.IsNullOrEmpty(g) ? "/" : g) +
                                "'): pass overwrite=true to replace it";
                        break;
                    }
                    s.Action = "replace";
                    s.Replaces.Add(name);
                    if (f.Format == "xml") s.Group = existing.Str("group");

                    if (baseFiles != null)
                    {
                        PlcFile baseFile;
                        if (!baseFiles.TryGetValue(name, out baseFile))
                            s.Warnings.Add("'" + name + "' has no file in base_dir: cannot tell whether it was changed in TIA Portal after the export");
                        else
                        {
                            string changed = ChangedSinceBase(name, kind, baseFile);
                            if (changed != null) { s.Action = "refuse"; s.Why = changed; break; }
                        }
                    }
                }
                steps.Add(s);
            }
            return steps;
        }

        /// <summary>
        /// L'oggetto nel progetto e ancora com'era nell'export di base? Lo si
        /// riesporta in una cartella temporanea e si confronta. Se e cambiato,
        /// qualcuno lo ha modificato in TIA dopo l'export e l'import cancellerebbe
        /// quella modifica.
        /// </summary>
        string ChangedSinceBase(string name, string kind, PlcFile baseFile)
        {
            string temp = Path.Combine(Path.GetTempPath(), "tia-mcp-base-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string current = null;
                if (baseFile.Format == "source")
                {
                    JObj r = ExportSources(temp, new List<string> { name });
                    var files = (List<JObj>)r.Get("files");
                    if (files.Count > 0) current = files[0].Str("file");
                }
                else if (kind == "TagTable")
                {
                    JObj r = ExportTagTables(temp, new List<string> { name });
                    var files = (List<JObj>)r.Get("files");
                    if (files.Count > 0) current = files[0].Str("file");
                }
                else if (kind == "PlcType")
                {
                    JObj r = ExportTypes(temp, new List<string> { name });
                    var files = (List<JObj>)r.Get("files");
                    if (files.Count > 0) current = files[0].Str("file");
                }
                else
                {
                    JObj r = ExportBlocks(temp, new List<string> { name });
                    var files = (List<JObj>)r.Get("files");
                    if (files.Count > 0) current = files[0].Str("file");
                }
                if (current == null) return null;
                if (PlcText.SameContent(current, baseFile.File)) return null;
                return "'" + name + "' was changed in TIA Portal after the export in base_dir (" + baseFile.File +
                       "): importing would lose that change. Export it again and merge, or leave base_dir out to override.";
            }
            catch (Exception ex)
            {
                return "cannot check '" + name + "' against base_dir: " + Flat(ex);
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        static JObj StepJson(Step s, int number)
        {
            return new JObj()
                .Set("step", number)
                .Set("action", s.Action)
                .Set("file", s.File.File)
                .Set("kind", s.File.Kind)
                .Set("name", s.File.Name)
                .Set("declares", s.File.Declares.Count > 1 ? s.File.Declares : null)
                .Set("replaces", s.Replaces.Count > 0 ? s.Replaces : null)
                .Set("group", s.Action == "create" && s.File.Format == "xml" ? (string.IsNullOrEmpty(s.Group) ? "/" : s.Group) : null)
                .Set("why", s.Why)
                .Set("warnings", s.Warnings.Count > 0 ? s.Warnings : null);
        }

        // ------------------------------------------------------------ apply

        public JObj SafeImport(TiaSession session, ImportOptionsSafe o)
        {
            if (o.Files == null || o.Files.Count == 0) throw new McpError("No files to import.");
            if (o.Apply) RequireOffline("plc_import");

            var notes = new List<string>();
            List<Step> steps = Plan(o, notes);
            var plan = new List<JObj>();
            int refused = 0, todo = 0, skipped = 0;
            for (int i = 0; i < steps.Count; i++)
            {
                plan.Add(StepJson(steps[i], i + 1));
                if (steps[i].Action == "refuse") refused++;
                else if (steps[i].Action == "skip") skipped++;
                else todo++;
            }

            object probe = TransactionMethod(session.Portal);
            var result = new JObj()
                .Set("plc", DeviceName)
                .Set("applied", false)
                .Set("to_import", todo)
                .Set("refused", refused)
                .Set("skipped", skipped)
                .Set("rollback_available", probe != null)
                .Set("plan", plan)
                .Set("notes", notes.Count > 0 ? notes : null);

            if (!o.Apply)
                return result.Set("next", todo == 0 ? "Nothing to import." :
                    refused > 0 && !o.Partial
                        ? "Some files are refused (see 'why'). Fix them, or call again with apply=true and partial=true to import only the others."
                        : "Show this plan to the user. If they agree, call plc_import again with the same arguments and apply=true.");

            if (refused > 0 && !o.Partial)
                throw new McpError("Import not started: " + refused + " file(s) refused in the plan (see plc_import with apply=false). " +
                                   "A partial import can leave the program inconsistent; pass partial=true only if that is what you want.");
            if (todo == 0) return result.Set("next", "Nothing to import.");
            if (notes.Count > 0)
                throw new McpError("Import not started: " + string.Join(" ", notes.ToArray()));

            // backup: l'export di ogni oggetto che verra sostituito
            string backup = o.BackupDir;
            if (string.IsNullOrEmpty(backup))
                backup = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(o.Files[0])), "_tia-mcp-backup",
                                      DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            var backedUp = new List<string>();
            foreach (Step s in steps)
            {
                if (s.Action != "replace") continue;
                foreach (string name in s.Replaces)
                {
                    JObj existing = Lookup(name, s.File.Kind == "TagTable" ? "TagTable" : KindFor(s.File, name));
                    JObj r;
                    if (existing == null) continue;
                    string k = existing.Str("kind");
                    if (k == "TagTable") r = ExportTagTables(backup, new List<string> { name });
                    else if (k == "PlcType") r = ExportTypes(backup, new List<string> { name });
                    else r = ExportBlocks(backup, new List<string> { name });
                    if (r.Int("exported", 0) == 0)
                        throw new McpError("Import not started: the backup export of '" + name + "' failed: " + Json.Write(r.Get("errors")));
                    backedUp.Add(name);
                }
            }

            string archive = null;
            if (o.Archive) archive = ArchiveProject(session, backup);

            // import dentro una transazione, se la versione di TIA la offre
            var done = new List<JObj>();
            string error = null;
            JObj failedStep = null;
            bool rolledBack = false;
            IDisposable access = null, tx = null;
            try
            {
                OpenTransaction(session, out access, out tx);
                for (int i = 0; i < steps.Count; i++)
                {
                    Step s = steps[i];
                    if (s.Action != "create" && s.Action != "replace") continue;
                    try
                    {
                        ImportStep(s);
                        done.Add(new JObj().Set("step", i + 1).Set("name", s.File.Name).Set("action", s.Action));
                    }
                    catch (Exception ex)
                    {
                        error = Flat(ex);
                        failedStep = StepJson(s, i + 1).Set("error", error);
                        break;
                    }
                }
                if (error == null && tx != null) Commit(tx);
                rolledBack = error != null && tx != null;
            }
            finally
            {
                if (tx != null) { try { tx.Dispose(); } catch (Exception ex) { if (error == null) error = "closing the transaction: " + Flat(ex); } }
                if (access != null) { try { access.Dispose(); } catch { } }
            }

            result.Set("applied", error == null)
                  .Set("imported", error == null ? done.Count : (rolledBack ? 0 : done.Count))
                  .Set("done", done)
                  .Set("failed_step", failedStep)
                  .Set("rolled_back", rolledBack)
                  .Set("backup_dir", backedUp.Count > 0 ? backup : null)
                  .Set("backed_up", backedUp)
                  .Set("archive", archive);
            if (error != null)
                result.Set("next", rolledBack
                    ? "The import failed and was rolled back: the project is as before."
                    : "The import failed and this TIA version offers no rollback: the steps in 'done' are in the project. " +
                      "The replaced objects are in backup_dir; re-import them with plc_import_blocks/types/tag_tables (overwrite=true).");
            else
                result.Set("next", "Offline project only, in memory: run tia_compile, check the result, then tia_save. " +
                                   "The download to the CPU is done by hand in TIA Portal.");

            Log(session, o, result);
            return result;
        }

        static string KindFor(PlcFile f, string name)
        {
            for (int i = 0; i < f.Declares.Count && i < f.DeclaredKinds.Count; i++)
                if (string.Equals(f.Declares[i], name, StringComparison.OrdinalIgnoreCase)) return f.DeclaredKinds[i];
            return f.Kind;
        }

        void ImportStep(Step s)
        {
            PlcFile f = s.File;
            var file = new FileInfo(f.File);
            ImportOptions opt = s.Action == "replace" ? ImportOptions.Override : ImportOptions.None;

            if (f.Format == "source")
            {
                string sourceName = Path.GetFileName(f.File);
                PlcExternalSource old = FindSource(sourceName);
                if (old != null) old.Delete();
                PlcExternalSource source = sw.ExternalSourceGroup.ExternalSources.CreateFromFile(sourceName, f.File);
                try { source.GenerateBlocksFromSource(); }
                finally { try { source.Delete(); } catch { } }
                return;
            }

            if (f.Kind == "TagTable")
            {
                var all = new List<TableAt>();
                CollectTableObjects(sw.TagTableGroup, "", all);
                foreach (TableAt t in all)
                    if (string.Equals(t.Table.Name, f.Name, StringComparison.OrdinalIgnoreCase)) { t.Group.TagTables.Import(file, opt); return; }
                TagTableGroupAt(s.Group).TagTables.Import(file, opt);
                return;
            }
            if (f.Kind == "PlcType")
            {
                TypeAt t = FindType(f.Name);
                if (t != null) { t.Group.Types.Import(file, opt); return; }
                TypeGroupAt(s.Group).Types.Import(file, opt);
                return;
            }
            BlockAt b = FindBlock(f.Name);
            if (b != null) { b.Group.Blocks.Import(file, opt); return; }
            BlockGroupAt(s.Group).Blocks.Import(file, opt);
        }

        // ------------------------------------------- transazione e archivio
        //
        // ExclusiveAccess e Transaction non ci sono in tutte le versioni di
        // Openness: si cercano per riflessione, cosi la stessa sorgente compila
        // per V15.1, V19 e V21. Senza Commit, il Dispose della transazione annulla.

        static MethodInfo TransactionMethod(TiaPortal portal)
        {
            if (portal == null) return null;
            MethodInfo ex = portal.GetType().GetMethod("ExclusiveAccess", new[] { typeof(string) });
            if (ex == null) return null;
            foreach (MethodInfo m in ex.ReturnType.GetMethods())
                if (m.Name == "Transaction" && m.GetParameters().Length == 2) return m;
            return null;
        }

        static void OpenTransaction(TiaSession session, out IDisposable access, out IDisposable tx)
        {
            access = null;
            tx = null;
            MethodInfo txMethod = TransactionMethod(session.Portal);
            if (txMethod == null) return;
            MethodInfo ex = session.Portal.GetType().GetMethod("ExclusiveAccess", new[] { typeof(string) });
            access = (IDisposable)ex.Invoke(session.Portal, new object[] { "tia-mcp: import in progress" });
            try
            {
                tx = (IDisposable)txMethod.Invoke(access, new object[] { session.Project, "tia-mcp import" });
            }
            catch (TargetInvocationException e)
            {
                access.Dispose();
                access = null;
                throw new McpError("Cannot open an Openness transaction: " + Flat(e.InnerException ?? e));
            }
        }

        static void Commit(IDisposable tx)
        {
            MethodInfo commit = tx.GetType().GetMethod("CommitOnDispose", Type.EmptyTypes);
            if (commit == null) throw new McpError("This Openness transaction has no CommitOnDispose: nothing was committed.");
            commit.Invoke(tx, null);
        }

        /// <summary>Archivio compresso del progetto (.zapNN). Contiene lo stato SALVATO del progetto.</summary>
        string ArchiveProject(TiaSession session, string folder)
        {
            Project project = session.Project;
            Directory.CreateDirectory(folder);
            Type modeType = typeof(Project).Assembly.GetType("Siemens.Engineering.ProjectArchivationMode") ??
                            FindClrType("Siemens.Engineering.ProjectArchivationMode");
            MethodInfo archive = modeType == null ? null :
                typeof(Project).GetMethod("Archive", new[] { typeof(DirectoryInfo), typeof(string), modeType });
            if (archive == null)
                throw new McpError("Import not started: this TIA Portal version cannot archive through Openness. Call again without archive=true.");
            string name = Sanitize(project.Name) + "_before-import_" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try
            {
                archive.Invoke(project, new object[] { new DirectoryInfo(folder), name, Enum.Parse(modeType, "Compressed") });
            }
            catch (TargetInvocationException e)
            {
                throw new McpError("Import not started: archiving the project failed: " + Flat(e.InnerException ?? e));
            }
            string note = project.IsModified ? " (the project had unsaved changes: the archive holds the last SAVED state)" : "";
            return Path.Combine(folder, name) + note;
        }

        static Type FindClrType(string fullName)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = a.GetType(fullName);
                if (t != null) return t;
            }
            return null;
        }

        // ------------------------------------------------------------ registro

        /// <summary>
        /// Una riga JSON per ogni import applicato (anche fallito), in
        /// %ProgramData%\TiaMcp\import-log.jsonl, o in %LocalAppData% se la prima
        /// non e scrivibile. Un errore del registro non fa fallire l'import.
        /// </summary>
        void Log(TiaSession session, ImportOptionsSafe o, JObj result)
        {
            var line = new JObj()
                .Set("time", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"))
                .Set("user", Environment.UserDomainName + "\\" + Environment.UserName)
                .Set("machine", Environment.MachineName)
                .Set("project", SafeProjectPath(session))
                .Set("plc", DeviceName)
                .Set("files", o.Files)
                .Set("overwrite", o.Overwrite)
                .Set("partial", o.Partial)
                .Set("applied", result.Get("applied"))
                .Set("imported", result.Get("imported"))
                .Set("rolled_back", result.Get("rolled_back"))
                .Set("failed_step", result.Get("failed_step"))
                .Set("backup_dir", result.Get("backup_dir"))
                .Set("archive", result.Get("archive"));
            string text = Json.Write(line).Replace("\r", "").Replace("\n", " ") + Environment.NewLine;
            foreach (Environment.SpecialFolder root in new[] { Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.LocalApplicationData })
            {
                try
                {
                    string dir = Path.Combine(Environment.GetFolderPath(root), "TiaMcp");
                    Directory.CreateDirectory(dir);
                    string file = Path.Combine(dir, "import-log.jsonl");
                    File.AppendAllText(file, text);
                    result.Set("log", file);
                    return;
                }
                catch { }
            }
            result.Set("log", "not written: no writable folder");
        }

        static string SafeProjectPath(TiaSession session)
        {
            try { return session.Project.Path.FullName; } catch { return null; }
        }
    }
}
