using System.Buffers.Binary;
using System.Text;

namespace Nopen.Compiler.Emission;

// NPM2 descriptor bytes only. No native executable is opened or invoked.
internal static class NativeCatalog
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal static ProviderCatalog Read(string path)
    {
        byte[] bytes = PackageCatalog.ReadFile(path);
        int at = 0;
        PackageException Bad(string message) => new("E_LINK", path, message, at);
        uint Read()
        {
            if (at > bytes.Length - 4) throw Bad("Truncated NPM2 record.");
            uint v = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at, 4));
            at += 4;
            return v;
        }
        string Text(uint length)
        {
            if (length > 16 * 1024 * 1024 || length > bytes.Length - at)
                throw Bad("Invalid NPM2 string length.");
            string result;
            try { result = Utf8.GetString(bytes, at, (int)length); }
            catch (DecoderFallbackException) { throw Bad("Invalid NPM2 UTF-8."); }
            at += (int)length;
            return result;
        }
        string Name(uint length, bool qualified = false)
        {
            string name = Text(length);
            if (!PackageCatalog.IsCanonicalName(name, qualified)) throw Bad("Noncanonical NPM2 identifier.");
            return name;
        }
        IrParameter Slot()
        {
            uint kind = Read(), roles = Read(), mode = Read(), length = Read();
            if (kind is < 1 or > 9 || roles > 1023 || mode > 2)
                throw Bad("Invalid NPM2 slot.");
            IrType type;
            if (kind == 9)
            {
                string nominal = Text(length);
                int colon = nominal.IndexOf(':');
                if (colon <= 0 || colon == nominal.Length - 1 ||
                    !PackageCatalog.IsCanonicalName(nominal[..colon]) ||
                    !PackageCatalog.IsCanonicalName(nominal[(colon + 1)..]))
                    throw Bad("Invalid NPM2 nominal identity.");
                type = new(kind, nominal[(colon + 1)..], nominal[..colon]);
            }
            else
            {
                if (length != 0) throw Bad("Builtin NPM2 slot has a nominal name.");
                type = new(kind);
            }
            return new(type, (AbiRights)roles, (AbiArgumentMode)mode);
        }
        if (Read() != 0x324d504e || Read() != bytes.Length)
            throw Bad("Invalid NPM2 header.");
        uint moduleLength = Read(), count = Read();
        if (count > 16_777_216 || count * 16UL > (ulong)bytes.Length)
            throw Bad("Invalid NPM2 symbol count.");
        string module = Name(moduleLength, qualified: true);
        var exports = new Dictionary<string, IrSignature>(StringComparer.Ordinal);
        byte[]? prior = null;
        for (uint i = 0; i < count; i++)
        {
            string name = Name(Read());
            if (module is "os.gorev" or "os.dongu" or "os.cekirdek" &&
                (!name.Contains(' ') || name.Contains('_')))
                throw Bad("API 3 verbs require canonical spaced Turkish names.");
            byte[] encoded = Utf8.GetBytes(name);
            if (prior is not null && prior.AsSpan().SequenceCompareTo(encoded) >= 0)
                throw Bad("NPM2 symbols must be bytewise sorted and unique.");
            prior = encoded;
            uint arity = Read(), flags = Read(), result = Read();
            if (arity > 65535 || flags is not (0 or 6 or 10 or 11) || result != 8 ||
                (ulong)arity * 16 > (ulong)(bytes.Length - at))
                throw Bad("Invalid NPM2 signature.");
            var convention = flags switch
            {
                0 => AbiCallConvention.Ordinary,
                6 => AbiCallConvention.External,
                _ => AbiCallConvention.Inner
            };
            var receiver = flags == 0 ? null : Slot();
            var destination = flags == 11 ? Slot() : null;
            var explicitSlots = new IrParameter[(int)arity];
            for (int j = 0; j < explicitSlots.Length; j++) explicitSlots[j] = Slot();
            var signature = new IrSignature(convention, receiver, destination, explicitSlots);
            try { IrVerifier.ValidateSignature(signature); }
            catch (InvalidOperationException e) { throw Bad(e.Message); }
            exports.Add(name, signature);
        }
        if (at != bytes.Length) throw Bad("NPM2 has trailing bytes.");
        return new(2, module, path, exports, []);
    }
}
