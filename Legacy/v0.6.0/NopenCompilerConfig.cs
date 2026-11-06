using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Text;
using System.Net.Configuration;
using NopenCompiler.Lexer;

namespace NopenCompiler.Config
{
    public class NopenCompilerConfig
    {
        public Dictionary<string, Etken> Etkenler = new Dictionary<string, Etken>();
        private List<(char başlangıç, char bitiş)> Operatörler = new List<(char başlangıç, char bitiş)>() { ( '$', ';' ), ( '#', '\n' ) };
        public string Yol;
        public string İsim;
        public string Script, Config = "";
        public Dictionary<string, Action<string>> Komutlar;
        public string DURUM = "";
        public List<dynamic> Kitaplar = new List<dynamic>();
        public int ID = 0;

        

//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////



//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////

        public void Depocu(string VERİ)
        {
            if (VERİ[0] == '|')
            {
                try
                {
                    DURUM = VERİ.Split(new char[] { ' ' }, 2)[1];
                }
                catch
                {
                    throw new ArgumentNullException("|'den sonra boşluk koymayı mı unuttun yoksa Etken adı vermeyi mi unuttun? NCC komut verisi: " + VERİ);
                }
            }
            else if (VERİ[0] == '!')
            {
                if (DURUM == "") Console.WriteLine("Açık durum bulunamadı, ciddi değil; devam ediliyor... NCC komut verisi: " + VERİ);
                DURUM = "";
            }
            else
            {
                if (DURUM == "")
                {
                    throw new InvalidOperationException("Açık durum bulunamadı, önce durum açmalısın! NCC komut verisi: " + VERİ);
                }
                else
                {
                    Etkenler[DURUM].KomutDeposu.Add(VERİ);
                }
            }
        }

//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////



//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////

        public void Alıcı(string VERİ)
        {
            string[] Araçlar;
            try
            {
                Araçlar = Directory.GetFiles(VERİ);
            }
            catch (Exception e1)
            {

                try
                {
                    Araçlar = Directory.GetFiles(Path.Combine(Yol, VERİ));
                }
                catch (Exception e2)
                {
                    throw new FileNotFoundException($"NopenCompiler köküne ve çalışma dizinine baktım ama projeye erişemedim: {VERİ}\n" +
                        $"Sistem kütüphanesini yoklarken şu hataya rastladım: {e1}\nProje (şu an derlediğimiz proje) kütüphanesine bakarken şu hataya rastladım: {e2}");
                }
            }

            bool KÜTÜPHANE = false;
            foreach (string Araç in Araçlar)
            {
                if (Araç.EndsWith(".dll"))
                {
                    KÜTÜPHANE = true;

                    try
                    {
                        Assembly assembly = Assembly.LoadFrom(Araç);
                        Type tip = assembly.GetType("NopenScriptLibary.Main");
                        Kitaplar.Add(Activator.CreateInstance(tip));
                    }
                    catch (Exception e)
                    {
                        throw new IOException("Kütüphane açılamadı. Kütüphane: " + Araç + "\n Hata: ", e);
                    }
                }
                else if (Araç.EndsWith(".nbl"))
                {
                    KÜTÜPHANE = true;
                    throw new IOException("NopenScript'in bu sürümü Nopen Bytecode Libary derleyemiyor.");
                }
                else if (Araç.EndsWith(".nnl"))
                {
                    KÜTÜPHANE = true;
                    throw new IOException("NopenScript'in bu sürümü Nopen Native Libary derleyemiyor.");
                }
                else if (Araç.EndsWith(".ncc"))
                {
                    try
                    {
                        string veri = File.ReadAllText(Araç, Encoding.UTF8);
                        if (veri != "")
                        {
                            foreach (string Satır in veri.Split('\n'))
                            {
                                Yorumlayıcı(Satır);
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        throw new FieldAccessException("NCC dosyası açılamadı, Kritik kütüphanede olduğu için sonlanıyor... Kütüphane: " + Araç + "\n hata: " + e);
                    }
                }

            }
            if (Araçlar.Length == 0 || !KÜTÜPHANE) throw new FileNotFoundException("Proje klasöründe hiçbir kütüphaneye rastlanmadı! (NopenScript'te DLL, NBL ve NNL kütüphaneleri geçerlidir.) Kütüphane klasörü: " + String.Join("|", Araçlar));

        }

//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////



//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////

        public void Ayarlayıcı(string VERİ)
        {
            string ETKEN = "";
            string BULUNAN_ETKEN = "";
            foreach (string parça in VERİ.Split(' '))
            {
                if (ETKEN == "") ETKEN = parça;
                else ETKEN += " " + parça;

                bool DEVAM = false;
                foreach (KeyValuePair<string, Etken> etken in Etkenler)
                {
                    if (etken.Key == ETKEN)
                    {
                        BULUNAN_ETKEN = ETKEN;
                    }
                    else if (ETKEN.StartsWith(etken.Key))
                    {
                        DEVAM = true;
                    }
                }
                if (!DEVAM)
                {
                    if (BULUNAN_ETKEN == "")
                    {
                        throw new ArgumentException("Etkenin bulunamadı! Etken:" + ETKEN);
                    }
                    else
                    {
                        ETKEN = BULUNAN_ETKEN;
                        break;
                    }
                }
            }

            if (BULUNAN_ETKEN != ETKEN)
            {
                throw new ArgumentException("Etkenin bulunamadı! Etken: " + ETKEN);
            }

            string KOMUT, SATIR, ARGÜMAN;

            try
            {
                SATIR = VERİ.Substring(ETKEN.Length + 1);
            }
            catch (Exception e) { throw new ArgumentNullException("Tuhaf bir hata oluştu, ne olduğunu bilmiyorum.\nRapor: " + e); }

            try
            {
                ARGÜMAN = SATIR.Split(new char[] { ' ' }, 2)[1];
                KOMUT = SATIR.Split(new char[] { ' ' }, 2)[0];
            }
            catch
            {
                throw new ArgumentNullException("Yan komutun argümanı yok! satır: " + SATIR);
            }
            if (KOMUT == "LAYER")
            {
                int DEĞER;
                try
                {
                    DEĞER = int.Parse(ARGÜMAN);
                }
                catch
                {
                    throw new ArgumentException("ARGÜMAN hatalı, sayı olmalıydı! ARGÜMAN: " + ARGÜMAN);
                }
                Etkenler[ETKEN].Katman = DEĞER;
            }
            else
            {
                throw new ArgumentException("Yan komut bulunamadı: " + KOMUT);
            }
        }

//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////



//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////

        public void Oluşturucu(string VERİ)
        {
            if (VERİ.Split('\n').Length > 1)
            {
                throw new ArgumentException("Etkenler satırla ayrılamaz! Etken: " + VERİ);
            }
            if (VERİ == "")
            {
                throw new ArgumentNullException("Etken ismi boş olamaz! (NCC oluşturulurken bir NCC satırında sorun yaşandı: CREATE komutuna argüman girilmemiş.)");
            }

            // Sondaki boşlukları temizle:
            while (char.IsWhiteSpace(VERİ[VERİ.Length - 1]))
            {
                VERİ = VERİ.Substring(0, VERİ.Length - 1);
                if (VERİ == "")
                {
                    throw new ArgumentNullException("Etken ismi boş olamaz! (NCC oluşturulurken bir NCC satırında sorun yaşandı: CREATE komutuna argüman girilmemiş.)");
                }
            }

            // Baştaki boşlukları temizle:
            while (char.IsWhiteSpace(VERİ[0]))
            {
                VERİ = VERİ.Substring(1);
                if (VERİ == "")
                {
                    throw new ArgumentNullException("Etken ismi boş olamaz! (NCC oluşturulurken bir NCC satırında sorun yaşandı: CREATE komutuna argüman girilmemiş.)");
                }
            }
            if (!Etkenler.ContainsKey(VERİ))
            {
                Etkenler.Add(VERİ, new Etken(VERİ, ID));
                ID++;
            }
            else
                throw new ArgumentException($"{VERİ} etkeni zaten tanımlı!");
        }

//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////



//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////

        public NopenCompilerConfig(string YOL)
        {
            Komutlar = new Dictionary<string, Action<string>>()
            {
                { "LOAD", Alıcı },
                { "SET",  Ayarlayıcı },
                { "CREATE", Oluşturucu },
                { "---", Depocu }
            };

            string[] AYIR = YOL.Split('/');
            Yol = string.Join("/", AYIR.Where(s => !string.IsNullOrEmpty(s)).ToArray());
            İsim = Path.GetFileName(Yol);

            // NopenScript dosyası kaydediliyor.
            try
            {
                Script = File.ReadAllText($"{Yol}/{İsim}.ns", Encoding.UTF8);
            }
            catch (Exception e)
            {
                throw new FileNotFoundException($"Üzgünüm ama belirttiğin dosyayı açamadım: {Yol}\n Şöyle bir hata verdi: {e}");
            }

            // NopenCompilerConfig dosyası kaydediliyor.
            try
            {
                Config = File.ReadAllText($"{Yol}/{İsim}.ncc", Encoding.UTF8);
                if (Config != "")
                {
                    foreach (string Satır in Config.Split('\n'))
                    {
                        Yorumlayıcı(Satır);
                    }
                }
            }
            catch
            {

            }

            NopenLexer ÖnLexer = new NopenLexer(Script, new Dictionary<string, Etken>(), Mode: 1);
            List<string> KOMUTLAR = new List<string>();

            foreach (Tuple<int, string> Komut in ÖnLexer.KOMUTLAR)
            {
                if (Komut.Item2.StartsWith("#")) KOMUTLAR.Add(Komut.Item2);
                else if (Komut.Item2.StartsWith("$")) KOMUTLAR.Insert(0, Komut.Item2);
            }

            foreach (string Komut in KOMUTLAR)
            {
                Okuyucu(Komut);
            }
        }

//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////



//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////

        public void Okuyucu(string KOMUT)
        {
            if (KOMUT.Length < 2) throw new InvalidOperationException($"'{KOMUT}' satır komutun çok kısa, bunu nasıl başardın bilmiyorum!");
            string ARGÜMAN = KOMUT.Substring(1, KOMUT.Length - 2);
            if (KOMUT[0] == '$')
            {
                if (!Etkenler.ContainsKey(ARGÜMAN)) Oluşturucu(ARGÜMAN);

                else
                    throw new ArgumentException($"Bu {ARGÜMAN} etkeni zaten tanımlı! Bilgi için: {KOMUT}");
            }
            else if (KOMUT[0] == '#')
            {
                Yorumlayıcı(KOMUT.Substring(1));
            }
        }

//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////



//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////

        public void Yorumlayıcı(string SATIR)
        {
            if (string.IsNullOrWhiteSpace(SATIR)) return;
            var parts = SATIR.Split(new[] { ' ' }, 2);
            string KOMUT = parts[0];
            string ARGÜMAN = parts.Length > 1 ? parts[1].Trim() : throw new ArgumentException($"'{SATIR}' komutun argüman almamış!");
            

            bool ÇALIŞTI = false;
            foreach (KeyValuePair<string, Action<string>> komut in Komutlar)
            {
                if (KOMUT == komut.Key)
                {
                    komut.Value(ARGÜMAN);
                    ÇALIŞTI = true;
                }
            }

            if (!ÇALIŞTI)
            {
                throw new InvalidOperationException($"'{KOMUT}' komutun burada görünmüyor.");
            }

        }

//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////



//////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
    }
}