// PlcTextTests.cs - prove di PlcText (where-used, ordine di import, gravita) sui
// file di test\fixtures\plctext. Non serve TIA Portal: si compila con il csc di
// .NET Framework insieme a src\PlcText.cs e src\Json.cs (vedi test\plctext.ps1).

using System;
using System.Collections.Generic;
using System.IO;

namespace TiaMcp
{
    public class McpError : Exception
    {
        public McpError(string message) : base(message) { }
    }

    static class PlcTextTests
    {
        static int failed, passed;

        static void Check(bool ok, string what)
        {
            if (ok) { passed++; Console.WriteLine("ok    " + what); }
            else { failed++; Console.WriteLine("FAIL  " + what); }
        }

        static List<string> Names(object list)
        {
            var result = new List<string>();
            foreach (JObj o in (List<JObj>)list) result.Add(o.Str("name"));
            return result;
        }

        static JObj Change(JObj report, string name)
        {
            foreach (JObj c in (List<JObj>)report.Get("changes"))
                if (c.Str("name") == name) return c;
            return null;
        }

        static int Main(string[] args)
        {
            string root = args.Length > 0 ? args[0] : Path.Combine("test", "fixtures", "plctext");
            string oldDir = Path.Combine(root, "old"), newDir = Path.Combine(root, "new");

            // --- lettura
            PlcFile fb = PlcText.Read(Path.Combine(oldDir, "FB_Motor.xml"));
            Check(fb.Error == null && fb.Kind == "FB" && fb.Name == "FB_Motor", "FB read: kind and name");
            Check(PlcText.Contains(fb.References, "UDT_Cfg") && PlcText.Contains(fb.References, "DB_Data"), "FB references UDT and global DB");
            Check(!PlcText.Contains(fb.References, "Start"), "local variables are not references");
            PlcFile idb = PlcText.Read(Path.Combine(oldDir, "IDB_Motor1.xml"));
            Check(idb.Kind == "InstanceDB" && idb.InstanceOf == "FB_Motor", "instance DB knows its FB");
            PlcFile scl = PlcText.Read(Path.Combine(oldDir, "FC_Calc.scl"));
            Check(scl.Kind == "FC" && scl.Name == "FC_Calc" && scl.Format == "source", "SCL source read");
            Check(PlcText.Contains(scl.References, "PB_Start") && PlcText.Contains(scl.References, "DB_Data"), "SCL references tag and DB");
            PlcFile tags = PlcText.Read(Path.Combine(oldDir, "Tags_IO.xml"));
            Check(tags.Kind == "TagTable" && PlcText.Contains(tags.Tags, "PB_Start"), "tag table lists its tags");

            // --- where-used
            var index = new PlcText.Index(PlcText.ReadFolder(oldDir));
            JObj db = index.WhereUsed("DB_Data", true);
            List<string> dbUsers = Names(db.Get("used_by"));
            Check(dbUsers.Contains("FB_Motor") && dbUsers.Contains("FC_Calc") && dbUsers.Count == 2, "DB_Data used by FB_Motor and FC_Calc");
            Check(Names(db.Get("uses")).Contains("UDT_Cfg"), "DB_Data uses UDT_Cfg");

            JObj udt = index.WhereUsed("UDT_Cfg", true);
            var distance = new Dictionary<string, int>();
            foreach (JObj a in (List<JObj>)udt.Get("affected_by_a_change")) distance[a.Str("name")] = a.Int("distance", 0);
            Check(distance.ContainsKey("DB_Data") && distance["DB_Data"] == 1, "UDT change affects DB_Data at distance 1");
            Check(distance.ContainsKey("FB_Motor") && distance["FB_Motor"] == 1, "UDT change affects FB_Motor at distance 1");
            Check(distance.ContainsKey("FC_Line") && distance["FC_Line"] == 2, "UDT change affects FC_Line at distance 2");
            Check(distance.ContainsKey("Main") && distance["Main"] == 3, "UDT change reaches OB Main at distance 3");

            JObj tag = index.WhereUsed("PB_Start", true);
            Check(tag.Str("kind") == "Tag" && tag.Str("tag_table") == "Tags_IO" && Names(tag.Get("used_by")).Contains("FC_Calc"),
                  "tag PB_Start used by FC_Calc");

            bool threw = false;
            try { index.WhereUsed("Nothing", true); } catch (McpError) { threw = true; }
            Check(threw, "unknown name is an error");

            // --- ordine di import (input al contrario)
            List<PlcFile> all = PlcText.ReadFolder(oldDir);
            all.Reverse();
            var order = new List<string>();
            foreach (PlcFile f in PlcText.Order(all)) order.Add(f.Name);
            Console.WriteLine("      order: " + string.Join(", ", order.ToArray()));
            Check(order.IndexOf("Tags_IO") == 0, "tag table first");
            Check(order.IndexOf("UDT_Cfg") == 1, "data type second");
            Check(order.IndexOf("FB_Motor") < order.IndexOf("FC_Line"), "FB before the FC that calls it");
            Check(order.IndexOf("FC_Line") < order.IndexOf("Main") && order.IndexOf("FC_Calc") < order.IndexOf("Main"), "FCs before the OB");
            Check(order.IndexOf("Main") < order.IndexOf("DB_Data"), "OB before global DBs");
            Check(order[order.Count - 1] == "IDB_Motor1", "instance DB last");

            // --- gravita
            JObj report = PlcText.CompareFiles(oldDir, newDir, 0);
            Console.WriteLine("      " + Json.Write(report.Get("counts")));
            JObj c;
            c = Change(report, "DB_Data");
            Check(c != null && c.Str("severity") == "HmiBreaking", "DB member removed: HmiBreaking");
            Check(c != null && c.Has("affected") && Names(c.Get("affected")).Contains("FB_Motor"), "DB_Data change lists FB_Motor as affected");
            c = Change(report, "FB_Motor");
            Check(c != null && c.Str("severity") == "Additive", "FB input added to optimized block: Additive");
            c = Change(report, "UDT_Cfg");
            Check(c != null && c.Str("severity") == "Cosmetic", "UDT comment only: Cosmetic");
            c = Change(report, "FC_Calc");
            Check(c != null && c.Str("severity") == "Behavioral", "SCL logic change: Behavioral");
            c = Change(report, "FC_Line");
            Check(c != null && c.Str("severity") == "Breaking", "object removed: Breaking");
            Check(Change(report, "Main") == null && Change(report, "Tags_IO") == null, "unchanged objects are not listed");
            var changes = (List<JObj>)report.Get("changes");
            Check(changes.Count > 0 && changes[0].Str("severity") == "HmiBreaking", "most severe first");

            // SCL: interfaccia
            PlcInterface si = PlcText.Interface(Path.Combine(oldDir, "FC_Calc.scl"));
            bool hasEnable = false, hasTemp = false;
            foreach (PlcMember m in si.Members) { if (m.Path == "Input/Enable") hasEnable = true; if (m.Path == "Temp/t") hasTemp = true; }
            Check(hasEnable && hasTemp && si.Optimized == true, "SCL interface members and optimized flag");

            // stesso contenuto a meno della data di export
            string a1 = Path.GetTempFileName(), a2 = Path.GetTempFileName();
            string text = File.ReadAllText(Path.Combine(oldDir, "DB_Data.xml"));
            File.WriteAllText(a1, text);
            File.WriteAllText(a2, text.Replace("2026-12-19T10:00:00", "2027-01-01T08:00:00"));
            Check(PlcText.SameContent(a1, a2), "export date does not count as a change");
            File.WriteAllText(a2, text.Replace("Name=\"Level\"", "Name=\"Level2\""));
            Check(!PlcText.SameContent(a1, a2), "a renamed member counts as a change");
            File.Delete(a1); File.Delete(a2);

            // --- formato V13 e DB in sorgente
            string v13 = Path.Combine(root, "v13");
            var vIndex = new PlcText.Index(PlcText.ReadFolder(v13));
            PlcFile v13fb = PlcText.Read(Path.Combine(v13, "FB7_Valve.xml"));
            Check(v13fb.Kind == "FB" && v13fb.Name == "Valve", "V13 SW.CodeBlock read as FB");
            PlcFile v13idb = PlcText.Read(Path.Combine(v13, "DB70_Valve_1.xml"));
            Check(v13idb.Kind == "InstanceDB" && v13idb.InstanceOf == "Valve", "V13 SW.DataBlock IDBofFB read as instance DB");
            Check(PlcText.Read(Path.Combine(v13, "DB71_Shared.xml")).Kind == "GlobalDB", "V13 SharedDB read as global DB");
            PlcFile srcIdb = null, srcTypedDb = null;
            foreach (PlcFile f in vIndex.Files) { if (f.Name == "Valve_2") srcIdb = f; if (f.Name == "Recipe") srcTypedDb = f; }
            Check(srcIdb != null && srcIdb.Kind == "InstanceDB" && srcIdb.InstanceOf == "Valve", "instance DB in a .db source");
            Check(srcTypedDb != null && srcTypedDb.Kind == "GlobalDB", "DB of a data type in a .db source is a global DB");
            List<string> valveUsers = Names(vIndex.WhereUsed("Valve", false).Get("used_by"));
            Check(valveUsers.Contains("Valve_1") && valveUsers.Contains("Valve_2"), "FB used by its instance DBs (XML and source)");
            PlcInterface vi = PlcText.Interface(Path.Combine(v13, "FB7_Valve.xml"));
            bool hiddenOff = false;
            foreach (PlcMember m in vi.Members) if (m.Path == "Input/Hidden" && !m.Hmi) hiddenOff = true;
            Check(hiddenOff && vi.Optimized == false, "V13 HmiAccessible=false and standard memory layout");

            Console.WriteLine();
            Console.WriteLine(passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }
    }
}
