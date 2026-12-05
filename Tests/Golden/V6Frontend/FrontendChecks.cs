using System.Diagnostics;
using System.Text;
using Nopen.Compiler.Syntax;

internal static class FrontendChecks
{
    internal static List<V6SyntaxCandidate>? Nodes(V6SyntaxCandidate root, int budget)
    {
        var pending = new Stack<V6SyntaxCandidate>();
        var seen = new HashSet<V6SyntaxCandidate>();
        var nodes = new List<V6SyntaxCandidate>();
        pending.Push(root);
        while (pending.TryPop(out var next))
        {
            if (!seen.Add(next))
                continue;
            if (--budget < 0)
                return null;
            nodes.Add(next);
            foreach (var family in next.Alternatives)
                foreach (var child in family)
                {
                    if (--budget < 0)
                        return null;
                    pending.Push(child);
                }
        }
        return nodes;
    }

    internal static void Run()
    {
        var groups = new (string Name, string Role, string Suffix, string After, string Category, string[] Names, string[] Verbs)[]
        {
            ("Ekran","Read","ın",".","READ",["Ekran"],[]),
            ("Konsol","Transfer","a"," 20 ekle.","TRANSFER",["Konsol"],["ekle"]),
            ("Panel","Configure","i"," Temizle.","CONFIGURE",["Panel"],["Temizle"]),
            ("Ekran","Inner","dan"," Konsol a 10, 20 yazdır.","INNER",["Ekran","Konsol"],["yazdır"]),
            ("Ekran","Enter","daki"," Panel in.","ENTER",["Ekran","Panel"],[]),
            ("F","Explicit","mek",".","EXPLICIT",[],["F"])
        };
        foreach (var (name, role, suffix, after, category, names, verbs) in groups)
        {
            foreach (var (surface, placement) in Forms(name, suffix))
            {
                var program = Parse(surface + after, names, verbs);
                var node = Nodes(program.Root, 25_000)!.Single(n => n.Surface is { } s &&
                    s.Category == category && s.Placement == placement && s.Role.ToString() == role);
                Require(program.Source.GetText(node.Surface!.NameSpan!.Value) == name);
                Require(program.Source.GetText(node.Surface!.RoleSpan!.Value) == suffix);
            }
        }
        Console.WriteLine("PASS 24 role AST surfaces and original operand/operator spans");

        foreach (var coords in new[] { "_6_", "₆" })
        {
            foreach (var (text, _) in Forms("Panel", "yı"))
            {
                var scoped = text.StartsWith("Panel", StringComparison.Ordinal)
                    ? text.Insert("Panel".Length, coords) : text + coords;
                var program = Parse("Ekrandaki Odadaki " + scoped + " sil.", ["Ekran","Oda","Panel"], ["sil"]);
                var nodes = Nodes(program.Root, 25_000)!;
                Require(nodes.Count(n => n.Category == "grouped") == 1);
                Require(nodes.Count(n => n.Surface?.Category == "ENTER") == 2);
                Require(nodes.Any(n => n.Surface?.Role == SuffixRole.Configure));
                Require(nodes.Any(n => n.Category == "selector" && program.Source.GetText(n.Span) == coords));
            }
        }
        Console.WriteLine("PASS scoped indexed ASTs, Unicode coordinates and grouped/indexed normalization");

        foreach (var (text, names, verbs, expected) in new (string, string[], string[], string)[]
        {
            ("yı Ekrandaki Panel_6_ sil.", ["Ekran","Panel"], ["sil"], "grouped"),
            ("Ekrandaki ın Panel_6_ tut.", ["Ekran","Panel"], [], "emit"),
            ("Konsol a Ekrandaki ın Panel₆ ekle.", ["Konsol","Ekran","Panel"], ["ekle"], "external"),
            ("yı A_B_({1 tut.})__ sil.", ["A","B"], ["sil"], "selector"),
            ("oluştur |F|: Tam Sayı { 1. yi Parametre tut. }", ["Tam Sayı"], [], "parameter_value"),
            ("Ekran dan Konsol a ın X Sys.yazdır.", ["Ekran","Konsol","X"], ["Sys.yazdır"], "destination"),
            ("daki bu Yenile.", ["Yenile"], [], "reference"),
            ("ın Uzun Ad.", ["Uzun Ad"], [], "read"),
            ("ınSys.Panel.", ["Sys.Panel"], [], "read"),
        })
        {
            var root = Parse(text,names,verbs).Root;
            Require(Nodes(root, 25_000)!.Any(n => n.Category == expected));
        }
        Console.WriteLine("PASS whole-path/multiword/qualified, scoped Tut/arg, nested selector, ordinal and distinct destination");

        foreach (var text in new[] { "Konsol a 1+2 ekle.", "Konsol a yı \"x\" ekle.",
            "Ekran dan Konsol a Panel in 20yi ekle.", "Konsol a 20 yi ekle.",
            "Ekrandaki yı _6_ sil.", "Ekrandaki yıPanel__ sil.", "Ekrandaki yı ın Panel_6_ sil.",
            "Konsol\ta\nyı\t\"x\" ekle.", "Ekran dan Konsol a X ın." })
        {
            try { Parse(text, ["Konsol","Panel","Ekran","X"], ["ekle","sil"]); }
            catch (SourceException e) when (e.Diagnostic.Code == "E_PARSE") { continue; }
            throw new InvalidOperationException("Accepted malformed source: " + text);
        }
        Console.WriteLine("PASS contextual negative parser controls");

        var ambiguous = Parse("inEkranın.", ["Ekranın","inEkran"], []);
        var reads = Nodes(ambiguous.Root, 25_000)!.Where(n => n.Surface?.Category == "READ").ToArray();
        Require(reads.Length == 2 && reads.Select(n => n.Surface!.NameSpan).Distinct().Count() == 2);
        Console.WriteLine("PASS genuinely distinct source candidates retained");

        Measure("250 flat statements", string.Concat(Enumerable.Repeat("1+2 tut. ",250)), [], []);
        Measure("500 flat statements", string.Concat(Enumerable.Repeat("1+2 tut. ",500)), [], []);
        Measure("40 scoped selectors", string.Concat(Enumerable.Repeat("Ekrandaki Odadaki yı Panel_6_ sil. ",40)),
            ["Ekran","Oda","Panel"], ["sil"]);
        Measure("80 scoped selectors", string.Concat(Enumerable.Repeat("Ekrandaki Odadaki yı Panel_6_ sil. ",80)),
            ["Ekran","Oda","Panel"], ["sil"]);
        Stopwatch adversarial = Stopwatch.StartNew();
        try
        {
            Parse(string.Join(' ', Enumerable.Repeat("inEkranın",600))+".", null, null);
            throw new InvalidOperationException("Adversarial case did not exhaust the work budget.");
        }
        catch (SourceException e) when (e.Diagnostic.Code == "E_RESOURCE")
        {
            Console.WriteLine($"PASS adversarial E_RESOURCE in {adversarial.Elapsed.TotalMilliseconds:F2} ms");
        }
    }

    private static void Measure(string title, string text, string[] names, string[] verbs)
    {
        var start = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        var tree = Parse(text,names,verbs);
        Require(tree.Root.Category == "program");
        Console.WriteLine($"PROBE {title}: {watch.Elapsed.TotalMilliseconds:F2} ms; {GC.GetAllocatedBytesForCurrentThread()-start} thread allocation bytes");
    }

    private static V6ProgramSyntax Parse(string text, string[]? names, string[]? verbs) =>
        V6Parser.Parse(SourceText.FromUtf8(Encoding.UTF8.GetBytes(text), "probe.ns"),
            names is null ? null : new V6SyntaxContext(names, verbs!));

    private static (string,RolePlacement)[] Forms(string name, string role) =>
    [
        (name+role,RolePlacement.PostfixJoined), (name+" "+role,RolePlacement.PostfixSeparated),
        (role+name,RolePlacement.PrefixJoined), (role+" "+name,RolePlacement.PrefixSeparated)
    ];

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Expected production v6 syntax observation.");
    }
}
