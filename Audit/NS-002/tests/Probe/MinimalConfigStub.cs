// ONLY an isolated Parser probe dependency stand-in, not legacy source nor
// a production feature. The actual NopenCompilerConfig is excluded here,
// and the full-source build separately reports its real status.
using System.Collections.Generic;

namespace NopenCompiler.Config
{
    public class NopenCompilerConfig
    {
        public Dictionary<string, NopenCompiler.Etken> Etkenler = new();
    }
}
