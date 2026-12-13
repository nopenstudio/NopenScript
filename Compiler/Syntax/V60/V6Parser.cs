namespace Nopen.Compiler.Syntax;

/// <summary>Bounded chart over source-backed category candidates. It does not bind or evaluate names.</summary>
public static class V6Parser
{
    public static V6ProgramSyntax Parse(SourceText source, V6SyntaxContext? context = null) =>
        Parse(Lexer.Lex(source, SourceDialect.V60), context);

    public static V6ProgramSyntax Parse(LexedSource input, V6SyntaxContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Dialect != SourceDialect.V60 || input.Tokens.IsDefaultOrEmpty ||
            input.Tokens[^1].Kind != TokenKind.EndOfFile)
            throw new ArgumentException("An explicit v6.0 lexer stream is required.", nameof(input));
        return new Chart(input, context).Parse();
    }

    internal readonly record struct Cursor(int Token, int Offset = 0) : IComparable<Cursor>
    {
        public int CompareTo(Cursor other)
        {
            var order = Token.CompareTo(other.Token);
            return order != 0 ? order : Offset.CompareTo(other.Offset);
        }
    }

    private sealed record Rule(int Id, string Head, string[] Body);
    private static readonly ILookup<string, Rule> Rules = V6Grammar.Productions.Split('\n')
        .Select((line, id) =>
        {
            var atoms = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return new Rule(id, atoms[0], atoms[1..]);
        })
        .ToLookup(rule => rule.Head, StringComparer.Ordinal);

    private sealed class Chart
    {
        private const int WorkPerToken = 4096;
        private const int MaxWork = 16_000_000;
        private readonly LexedSource input;
        private readonly SourceCategories surfaces;
        private readonly V6SyntaxContext? context;
        private readonly Dictionary<Cursor, Column> columns = [];
        private readonly PriorityQueue<Column, Cursor> schedule = new();
        private int work;

        private sealed record State(Rule Rule, int Dot, Cursor Start, V6SyntaxCandidate Prefix);
        private sealed class Column(Cursor cursor)
        {
            public Cursor Cursor { get; } = cursor;
            public List<State> States { get; } = [];
            public Dictionary<(int, int, Cursor), V6SyntaxCandidate> Prefixes { get; } = [];
            public Dictionary<string, List<State>> Waiting { get; } = new(StringComparer.Ordinal);
            public Dictionary<(string, Cursor), V6SyntaxCandidate> Completed { get; } = [];
            public Dictionary<string, List<SourceCategories.Edge>> Scans { get; } = new(StringComparer.Ordinal);
        }

        public Chart(LexedSource input, V6SyntaxContext? context)
        {
            this.input = input;
            this.context = context;
            work = (int)Math.Min(MaxWork, Math.Max(4096L, (long)input.Tokens.Length * WorkPerToken));
            surfaces = new SourceCategories(input, context, Charge);
        }

        private void Charge(Cursor cursor, int units = 1)
        {
            if ((work -= units) < 0)
                throw Diagnostic("E_RESOURCE", "v6.0 syntax candidate work budget exceeded.", cursor);
        }

        private SourceException Diagnostic(string code, string message, Cursor cursor) =>
            new(new(code, message, input.Source.Name, surfaces.DiagnosticSpan(cursor)));

        public V6ProgramSyntax Parse()
        {
            var nesting = 0;
            for (var i = 0; i < input.Tokens.Length; i++)
            {
                Charge(new(i));
                var token = input.Tokens[i];
                var kind = token.Kind;
                if (kind == TokenKind.Identifier && token.CanonicalName is { } name &&
                    context is not null && context.TerminalAliases.TryGetValue(name, out var alias))
                    kind = alias switch
                    {
                        "LP" => TokenKind.LeftParen, "RP" => TokenKind.RightParen,
                        "LB" => TokenKind.LeftBrace, "RB" => TokenKind.RightBrace,
                        "LS" => TokenKind.LeftBracket, "RS" => TokenKind.RightBracket,
                        _ => kind
                    };
                switch (kind)
                {
                    case TokenKind.LeftParen or TokenKind.LeftBrace or TokenKind.LeftBracket:
                        if (++nesting > Parser.DefaultMaxDepth)
                            throw Diagnostic("E_RESOURCE", "v6.0 bracket/brace/parenthesis enclosure budget exceeded.", new(i));
                        break;
                    case TokenKind.RightParen or TokenKind.RightBrace or TokenKind.RightBracket:
                        if (nesting > 0) nesting--;
                        break;
                }
            }

            var start = GetColumn(default);
            foreach (var rule in Rules["program"])
                Add(start, rule, 0, default);
            var farthest = start;
            while (schedule.TryDequeue(out var column, out _))
            {
                farthest = column;
                for (var i = 0; i < column.States.Count; i++)
                    Process(column, column.States[i]);
            }

            var eof = new Cursor(input.Tokens.Length - 1);
            if (columns.TryGetValue(eof, out var end) && end.Completed.TryGetValue(("program", default), out var root))
                return new(input.Source, root);
            throw Diagnostic("E_PARSE", "No complete v6.0 syntax candidate.", farthest.Cursor);
        }

        private Column GetColumn(Cursor cursor)
        {
            if (columns.TryGetValue(cursor, out var found))
                return found;
            var added = new Column(cursor);
            columns.Add(cursor, added);
            schedule.Enqueue(added, cursor);
            return added;
        }

        private void Add(Column column, Rule rule, int dot, Cursor start,
            V6SyntaxCandidate? previous = null, V6SyntaxCandidate? child = null)
        {
            Charge(column.Cursor);
            var key = (rule.Id, dot, start);
            if (!column.Prefixes.TryGetValue(key, out var node))
            {
                node = new("@sequence", surfaces.Span(start, column.Cursor));
                column.Prefixes.Add(key, node);
                column.States.Add(new(rule, dot, start, node));
            }
            if (previous is not null && child is not null)
                node.Add(previous, child);
        }

        private void Process(Column column, State state)
        {
            Charge(column.Cursor);
            if (state.Dot == state.Rule.Body.Length)
            {
                Complete(column, state);
                return;
            }

            var symbol = state.Rule.Body[state.Dot];
            if (Rules.Contains(symbol))
            {
                if (!column.Waiting.TryGetValue(symbol, out var waiting))
                {
                    waiting = [];
                    column.Waiting.Add(symbol, waiting);
                    foreach (var rule in Rules[symbol])
                        Add(column, rule, 0, column.Cursor);
                }
                waiting.Add(state);
                if (column.Completed.TryGetValue((symbol, column.Cursor), out var empty))
                    Add(column, state.Rule, state.Dot + 1, state.Start, state.Prefix, empty);
                return;
            }

            // Qualification is legal in a type name as well as callable positions.
            var category = symbol == "NAME" && state.Rule.Head == "type_ref" ? "TYPE_NAME" : symbol;
            if (!column.Scans.TryGetValue(category, out var edges))
            {
                edges = surfaces.Scan(column.Cursor, category);
                column.Scans.Add(category, edges);
            }
            foreach (var edge in edges)
                Add(GetColumn(edge.Next), state.Rule, state.Dot + 1, state.Start, state.Prefix, edge.Node);
        }

        private void Complete(Column column, State state)
        {
            var key = (state.Rule.Head, state.Start);
            if (column.Completed.TryGetValue(key, out var node))
            {
                node.Add(state.Prefix);
                return;
            }
            node = new(state.Rule.Head, surfaces.Span(state.Start, column.Cursor));
            node.Add(state.Prefix);
            column.Completed.Add(key, node);
            if (columns[state.Start].Waiting.TryGetValue(state.Rule.Head, out var waiting))
                foreach (var parent in waiting)
                    Add(column, parent.Rule, parent.Dot + 1, parent.Start, parent.Prefix, node);
        }
    }
}
