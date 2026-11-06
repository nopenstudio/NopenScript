using NopenCompiler.Config;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NopenCompiler
{
    public class Etken
    {
        public string VeriDeposu = "";
        public List<string> KomutDeposu = new List<string>();
        public string ÖnBellek = "";
        public string ReferansBelleği = "";

        public string İsim;
        public int Katman = 0, SolYakalama = 0, SağYakalama = 0, ID;

        public Etken(string İsim, int ID)
        {
            this.İsim = İsim;
            this.ID = ID;
        }
    }
}