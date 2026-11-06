using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NopenCompiler
{
    public static class DataInterface
    {
        public static string Denetle(string VERİ)
        {
            if (VERİ[0] == '"') VERİ = VERİ.Substring(1, VERİ.Length - 2);
            return VERİ;
        }
    }
}