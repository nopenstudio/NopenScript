using NopenCompiler.Config;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NopenCompiler
{
    public class NopenNode
    {
        public static byte SAYI = 0, ONDALIK = 1, KARAKTER = 2, YAZI = 3, ETKEN = 4, ÖNERME = 5, CÜMLE = 6, LİSTE = 7, CÜMLE_BİTİR = 8, LİSTE_BİTİR = 9;
        public int Tür;                         // Türler alttaki gibidir:
        public int SayıDeposu;                  // 0 = Sayı
        public float OndalıkDeposu;             // 1 = Ondalıklı
        public char KarakterDeposu;             // 2 = Karakter
        public string YazıDeposu;               // 3 = Yazı
        public Etken EtkenDeposu;               // 4 = Etken
        public bool ÖnermeDeposu;               // 5 = İkilik
        public NopenNode[] CümleDeposu;         // 6 = Cümle
        public List<NopenNode> ListeDeposu;     // 7 = Liste

        public int ID;
        public NopenNode(int ID, string VERİ, int Tür, Etken Etken = null, List<NopenNode> Dizin = null)
        {
            this.ID = ID;
            this.Tür = Tür;
            if (Tür == 0) SayıDeposu = int.Parse(VERİ);
            else if (Tür == 1) OndalıkDeposu = float.Parse(VERİ);
            else if (Tür == 2) KarakterDeposu = VERİ[0];
            else if (Tür == 3) YazıDeposu = VERİ;
            else if (Tür == 4) EtkenDeposu = Etken;
            else if (Tür == 5) { if (VERİ == "evet") ÖnermeDeposu = true; else ÖnermeDeposu = false; }
            else if (Tür == 6) CümleDeposu = Dizin.ToArray();
            else if (Tür == 7) ListeDeposu = Dizin;
        }
    }
}