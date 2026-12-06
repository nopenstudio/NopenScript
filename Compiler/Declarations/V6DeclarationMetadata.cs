using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Declarations;

public static partial class V6DeclarationGate
{
    private sealed partial class Analysis
    {
        private sealed record ValidImport(V6ImportSurface Record, string[] OwnerPath);
        private sealed record ValidAlias(V6ProjectAlias Record, string[] OwnerPath);
        private sealed record Metadata(ValidImport[] Imports, ValidAlias[] Aliases);
        private bool sourceNameValidated;
        private bool localLineIndexCharged;

        private Metadata ValidateMetadata()
        {
            ValidateIdentity(input.Source.Name, "sourceId");
            sourceNameValidated = true;
            ValidateIdentity(project.ModuleId, "project.moduleId");

            Charge(project.Imports.Count);
            var imports = new ValidImport[project.Imports.Count];
            for (var index = 0; index < imports.Length; index++)
            {
                var field = FormattableString.Invariant($"project.imports[{index}]");
                var record = project.Imports[index] ?? throw Invalid(field, "Import record is required.");
                ValidateIdentity(record.EntityId, field + ".entityId");
                if (record.Kind is not (V6DeclarationKind.Object or V6DeclarationKind.Callable or V6DeclarationKind.NominalType))
                    throw Invalid(field + ".kind", "An import must identify an object, callable or nominal type.");
                ValidateIdentity(record.LocalName, field + ".localName");
                ValidateLocation(record.Origin, field + ".origin");
                if (record.Insertion is { } insertion)
                    ValidateLocation(insertion, field + ".insertion");
                imports[index] = new(record, OwnerPath(record.OwnerPath, field + ".ownerPath"));
            }

            Charge(project.Aliases.Count);
            var aliases = new ValidAlias[project.Aliases.Count];
            for (var index = 0; index < aliases.Length; index++)
            {
                var field = FormattableString.Invariant($"project.aliases[{index}]");
                var record = project.Aliases[index] ?? throw Invalid(field, "Alias record is required.");
                ValidateIdentity(record.Name, field + ".name");
                ValidateIdentity(record.Terminal, field + ".terminal");
                ValidateLocation(record.Insertion, field + ".insertion");
                aliases[index] = new(record, OwnerPath(record.OwnerPath, field + ".ownerPath"));
            }

            return new(imports, aliases);
        }

        private string[] OwnerPath(IReadOnlyList<string>? path, string field)
        {
            if (path is null)
                throw Invalid(field, "Owner path is required. Use an empty path for the root.");
            Charge(path.Count);
            var result = new string[path.Count];
            for (var index = 0; index < result.Length; index++)
            {
                var segment = path[index];
                var element = FormattableString.Invariant($"{field}[{index}]");
                ValidateIdentity(segment, element);
                try { result[index] = NameKey(segment); }
                catch (ArgumentException) { throw Invalid(element, "An owner path element must be one name segment."); }
            }
            return result;
        }

        private void ValidateIdentity(string? value, string field)
        {
            if (value is null)
                throw Invalid(field, "A nonblank identity or spelling is required.");
            ChargeLength(value.Length);
            if (string.IsNullOrWhiteSpace(value))
                throw Invalid(field, "A nonblank identity or spelling is required.");
        }

        private void ValidateLocation(V6DeclarationLocation? location, string field)
        {
            Charge();
            if (location is null)
                throw Invalid(field, "A source or package locator is required.");
            if (location.SourceId is null && location.Span is null && location.ProviderRef is null)
            {
                ValidateIdentity(location.PackageRef, field + ".packageRef");
                return;
            }
            if (location.SourceId is not { } sourceId || location.Span is not { } span ||
                location.PackageRef is not null)
                throw Invalid(field, "A locator must select exactly one source or package location.");
            ValidateIdentity(sourceId, field + ".sourceId");
            ChargeLength(Math.Min(sourceId.Length, input.Source.Name.Length));
            var isLocal = StringComparer.Ordinal.Equals(sourceId, input.Source.Name);
            if (isLocal && location.ProviderRef is not null)
                throw Invalid(field + ".providerRef", "Local positions are verified against the current source, not a provider.");
            if (!isLocal)
                ValidateIdentity(location.ProviderRef, field + ".providerRef");

            var start = span.Start;
            var end = span.End;
            var positionOrder = start.Line != end.Line ? end.Line.CompareTo(start.Line) :
                end.Column.CompareTo(start.Column);
            if (start.ByteOffset < 0 || end.ByteOffset < start.ByteOffset ||
                start.Line < 1 || end.Line < 1 || start.Column < 1 || end.Column < 1 ||
                positionOrder < 0 || start.ByteOffset == end.ByteOffset && positionOrder != 0 ||
                end.Line - start.Line > span.ByteLength)
                throw Invalid(field + ".span", "Invalid byte, line or scalar range.");

            if (isLocal)
            {
                ValidateLocalPosition(start, field + ".span.start");
                ValidateLocalPosition(end, field + ".span.end");
            }
            else if (start.ByteOffset != end.ByteOffset)
            {
                var byteWidth = (long)end.ByteOffset - start.ByteOffset;
                bool feasible;
                if (start.Line == end.Line)
                {
                    var scalars = (long)end.Column - start.Column;
                    // A host may include the complete initial BOM without
                    // advancing the scalar column. No partial BOM is feasible.
                    var mayIncludeBom = start == new SourcePosition(0, 1, 1);
                    feasible = FitsScalars(byteWidth) || mayIncludeBom && FitsScalars(byteWidth - 3);

                    bool FitsScalars(long bytes) => bytes >= scalars && bytes <= 4 * scalars;
                }
                else
                {
                    var minBytes = (long)end.Line - start.Line + end.Column - 1;
                    feasible = byteWidth >= minBytes;
                }

                if (!feasible)
                    throw Invalid(field + ".span", "External byte and scalar ranges are inconsistent.");
            }
        }

        private void ValidateLocalPosition(SourcePosition expected, string field)
        {
            try
            {
                var actual = input.Source.GetVerifiedMetadataPosition(expected.ByteOffset,
                    ChargeLength, !localLineIndexCharged);
                localLineIndexCharged = true;
                if (actual == expected)
                    return;
            }
            catch (ArgumentException)
            {
                throw Invalid(field, "Position is outside the source or splits a UTF-8 scalar, BOM or CRLF.");
            }
            throw Invalid(field, "Line or scalar column does not match the original source bytes.");
        }

        private static V6DeclarationMetadataException Invalid(string field, string message) => new(message, field);
    }
}
