using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

// Root-level, explicitly configured, one-word aliases. The disk schema of
// .nt v1 loader supplies explicit project metadata; the original whitelist remains authoritative.
internal static class ProjectTerminalAliases
{
    private static readonly IReadOnlyDictionary<string, string> Core =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["+"] = "PLUS", ["-"] = "MINUS", ["*"] = "STAR", ["/"] = "SLASH", ["="] = "EQ",
            [">>"] = "RIGHT", ["<<"] = "LEFT", ["("] = "LP", [")"] = "RP",
            ["{"] = "LB", ["}"] = "RB", ["["] = "LS", ["]"] = "RS",
            ["_"] = "SUB", [":"] = "COLON", [","] = "COMMA", ["."] = "DOT",
            ["oluştur"] = "CREATE", ["ise"] = "IF", ["değil"] = "NOT", ["tekrarla"] = "REPEAT",
            ["tut"] = "KEEP", ["ile"] = "WITH", ["bu"] = "SELF"
        };

    internal static bool IsCoreTerminal(string spelling) => Core.ContainsKey(spelling);

    internal static V6SyntaxContext? Context(V6DeclarationInput project)
    {
        if (!project.NtMode || project.Aliases.Count == 0) return null;
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in project.Aliases)
        {
            // B1 remains authoritative for collision and alias metadata
            // diagnostics; only valid root terminal alternatives enter parser.
            if (item.OwnerPath.Count != 0 || !Core.TryGetValue(item.Terminal, out var target))
                continue;
            string key = V6SyntaxContext.CanonicalSpelling(item.Name);
            if (key.Contains(' ') || key.Contains('.') || Core.ContainsKey(key) ||
                SourceCategories.Operators.Any(group => group.Words.Contains(key, StringComparer.Ordinal)))
                continue;
            aliases.TryAdd(key, target);
        }
        return aliases.Count == 0 ? null : new(aliases);
    }
}
