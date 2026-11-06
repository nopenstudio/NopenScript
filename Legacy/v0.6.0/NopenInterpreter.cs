// Bu interpreter, yarının görevidir.

using NopenCompiler.Config;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Text;
using System.Threading.Tasks;

namespace NopenCompiler
{
    public class NopenInterpreter
    {
        //Durum değişkenleri
        Dictionary<string, string> Nesneler;
        int Sıra = 0;
        string[] Satır;
        Etken Etken;

        //Sınıf değişkenleri
        NopenCompilerConfig NCC;
        Dictionary<string, Action> Komutlar = new Dictionary<string, Action>();

        public NopenInterpreter(NopenCompilerConfig NCC)
        {
            this.NCC = NCC;
            Komutlar = new Dictionary<string, Action>()
            {
                { "DATA_STORAGE_ADD", Ekleyici },
                { "CLEAR", Temizleyici },
                { "REFERENCE", Tetikleyici },
            };
        }

        public void Ekleyici()
        {
            try
            {
                string[] NESNELER = Satır[1].Split(' ');

                if (NESNELER.Length == 1) throw new ArgumentNullException($"{Etken.İsim} içindeki {Sıra}. satırda ikinci (içerik) değişken bulunmuyor. Hatanın derleyicide olduğunu düşünüyorsan derleyiciyi güncelle. Satır: |{String.Join(" ", Satır)}|");

                else
                {
                    string HEDEF = "";
                    string İÇERİK = "";

                    foreach (KeyValuePair<string, string> Object in Nesneler)
                    {
                        if (NESNELER[0] == Object.Key)
                        {
                            HEDEF = Object.Value;
                        }
                        if (NESNELER[1] == Object.Key)
                        {
                            İÇERİK = Object.Value;
                        }
                    }

                    if (NCC.Etkenler.ContainsKey(HEDEF))
                    {
                        
                    }
                }
            }
            catch
            {

            }
        }

        public void Temizleyici()
        {
            if (Satır[1] == "DATA")
            {
                Etken.VeriDeposu = "";
            }
            else if (Satır[1] == "COMMAND")
            {
                Etken.KomutDeposu = new List<string>();
            }
            else
            {
                throw new ArgumentException("Argüman yanlış!");
            }
        }

        public void Tetikleyici()
        {
            string ARGÜMAN = Satır[1].Split(new char[] { ' ' }, 2)[1];
            bool KONTROL = false;
            foreach (dynamic Kitap in NCC.Kitaplar)
            {
                foreach (var Metot in Kitap.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (Metot.Name == ARGÜMAN)
                    {
                        Metot.Invoke(Kitap, new object[] { NCC.Etkenler["Ekran"].VeriDeposu });
                        KONTROL = true;
                    }
                }
            }
            if (!KONTROL) { throw new ArgumentNullException("Referans verilen fonksiyon bulunamadı. Fonksiyon: " + ARGÜMAN); }

        }

        public void Çalıştır(string İSİM, string Sol = "", string Sağ = "")
        {
            Nesneler = new Dictionary<string, string>()
            {
                { "CAUGHT_LEFT", Sol },
                { "CAUGHT_RIGHT", Sağ }
            };

            Etken = NCC.Etkenler[İSİM];
            string[] KomutDeposu = Etken.KomutDeposu.ToArray();
            for (Sıra = 0; Sıra < KomutDeposu.Length; Sıra++)
            {
                Satır = KomutDeposu[Sıra].Split(new char[] { ' ' }, 2);
                if (Satır.Length == 1)
                {
                    throw new ArgumentNullException($"{Etken.İsim} içindeki {Sıra.ToString()} satırı ana argümanı içermiyor. Satır: |{String.Join(" ", Satır)}|");
                }

                foreach (KeyValuePair<string, Action> Komut in Komutlar)
                {
                    if (Satır[0] == Komut.Key)
                    {
                        Komut.Value();
                        return;
                    }
                }

                throw new ArgumentNullException($"{Etken.İsim} içindeki {Sıra.ToString()}. satırına ait olan {Satır[0]} ana komutu NopenInterpreter tarafından bulunamıyor, eğer doğru yazdıysanız lütfen NopenCompiler'ı güncelleyiniz. Satır: |{String.Join(" ", Satır)}|");
            }
        }
    }
}