using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

// Use the selected Release binary in one CLR. The first invocation of each
// input warms up the compiler and establishes the non-instrumented byte oracle.
var compile = Assembly.LoadFrom(Path.GetFullPath(args.Single())).EntryPoint!
    .CreateDelegate<Func<string[],int>>();
const string root = "Examples/NS-COMPILER-FULL-001/exams/";
var dir = Directory.CreateTempSubdirectory("ns-warm-");
try
{
    var output = Path.Combine(dir.FullName, "test.app");
    var expected = new Dictionary<string, byte[]>();
    for (int round = 0; round <= 5; round++)
    foreach (var name in new[] { "guess", "snake", "bot" })
    {
        var part = name == "bot" ? "routes" : "rules";
        string[] command = ["compile", root + name + "-round.ns", "--module", name,
            "--part", root + name + "-" + part + ".ns", "-o", output];
        var original = Console.Out;
        using var capture = new StringWriter();
        try
        {
            Console.SetOut(capture);
            if (compile(round == 0 ? command : [..command, "--measure"]) != 0)
                throw new InvalidOperationException("Compiler failed on " + name);
        }
        finally { Console.SetOut(original); }
        var bytes = File.ReadAllBytes(output);
        File.Delete(output);
        if (round == 0) { expected.Add(name,bytes); continue; }
        if (!bytes.AsSpan().SequenceEqual(expected[name])) throw new InvalidDataException(name);
        using var report = JsonDocument.Parse(capture.ToString());
        var metrics = report.RootElement;
        var phases = metrics.GetProperty("bindingStages").EnumerateArray().ToArray();
        string[] names = ["lex","parse","declarations","static-binding","semantic-program","permission"];
        if (!phases.Select(p=>p.GetProperty("name").GetString()).SequenceEqual(names) ||
            phases.Any(p=>p.GetProperty("milliseconds").GetDouble()<0 || p.GetProperty("allocatedBytes").GetInt64()<0) ||
            metrics.GetProperty("outputBytes").GetInt32()!=bytes.Length)
            throw new InvalidDataException("Malformed compiler measurements.");
        Console.WriteLine(JsonSerializer.Serialize(new { round, name,
            sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)), metrics }));
    }
}
finally { dir.Delete(true); }
