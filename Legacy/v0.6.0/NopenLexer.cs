using NopenCompiler.Config;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace NopenCompiler.Lexer
{
    public class NopenLexer
    {
        public List<(char başlangıç, char bitiş)> OPERATÖRLER = new List<(char başlangıç, char bitiş)>()
        {
            ('$', ';'), ('#', '\n'), ('"', '"'), ('|', '|')
        };

        public List<Tuple<int, string>> KOMUTLAR = new List<Tuple<int, string>>();
        public Dictionary<string, Etken> Etkenler = new Dictionary<string, Etken>();
        string Script;

        public NopenLexer(string Script, Dictionary<string, Etken> Etkenler, int Log = 0, int Mode = 0)
        {
            this.Etkenler = Etkenler;
            this.Script = Script;
            Pointer(Log, Mode);
        }

        public void Pointer(int Log=0, int Mode=0)
        {
            (char başlangıç, char bitiş) OPERATÖR = ('\0', '\0');
            bool RAKAM = false;
            string BİRİKİNTİ = "", HATA_BİRİKİNTİSİ = "", BULUNAN_KOMUT = "", RAKAMLAR = "0123456789";

            for (int i = 0; i < Script.Length; i++)
            {
                char Karakter = Script[i];

                if (HATA_BİRİKİNTİSİ != "" && Mode == 0)
                {
                    if (HATA_BİRİKİNTİSİ.Length < 10) HATA_BİRİKİNTİSİ += Karakter;
                    else throw new FormatException('|' + HATA_BİRİKİNTİSİ + "..." + '|' + " ifadesinin ne olduğunu anlayamadım. Eğer doğru yazdığın bir veri türü ise kullandığın NopenCompiler'ı güncelle. Eğer bir Etken ise kütüphanelerini kontrol et");
                }

                // Şu anki yakalanan veri TAMSAYI'dır.
                else if (RAKAM && Mode == 0)
                {
                    bool DURUM = false;
                    if (char.IsWhiteSpace(Karakter))
                    {
                        KOMUTLAR.Add(Tuple.Create((int)NopenNode.SAYI, BİRİKİNTİ));
                        if (Log == 1) Console.WriteLine("RAKAM'dan komut eklendi: " + BİRİKİNTİ);
                        BİRİKİNTİ = "";
                        RAKAM = false;
                    }
                    else
                    {
                        foreach (char rakam in RAKAMLAR)
                        {
                            if (Karakter == rakam)
                            {
                                DURUM = true;
                            }
                        }

                        if (DURUM)
                        {
                            BİRİKİNTİ += Karakter;
                        }

                        else
                        {
                            KOMUTLAR.Add(Tuple.Create((int)NopenNode.SAYI, BİRİKİNTİ));
                            if (Log == 1) Console.WriteLine("2-RAKAM'dan komut eklendi: " + BİRİKİNTİ);
                            BİRİKİNTİ = "" + Karakter;
                            RAKAM = false;
                        }
                    }
                        
                }

                // Şu anki yakalanan veri bir VERİ'dir.
                else if (OPERATÖR != ('\0', '\0'))
                {
                    if (Karakter == OPERATÖR.bitiş)
                    {
                        KOMUTLAR.Add(Tuple.Create((int)NopenNode.YAZI, BİRİKİNTİ + Karakter));
                        if (Log == 1) Console.WriteLine("OPERATÖR'den komut eklendi: " + BİRİKİNTİ + Karakter);
                        BİRİKİNTİ = "";
                        OPERATÖR = ('\0', '\0');
                    }
                    else
                    {
                        BİRİKİNTİ += Karakter;
                    }
                }

                // Şu anki yakalanan veri bir KOMUT'tur.
                else if (BİRİKİNTİ != "" && Mode == 0)
                {
                    bool EKLENDİ = false;

                    // Önce Etken'leri tek tek sıralamamız gerekecek.
                    foreach (string Etken in Etkenler.Keys)
                    {
                        if (BİRİKİNTİ.Length < Etken.Length && Etken.StartsWith(BİRİKİNTİ))
                        {
                            EKLENDİ = true;
                        }
                        else if (BİRİKİNTİ == Etken)
                        {
                            BULUNAN_KOMUT = BİRİKİNTİ;
                        }
                    }

                    if (EKLENDİ)
                    {
                        BİRİKİNTİ += Karakter;
                        continue;
                    }
                    else
                    {
                        if (BULUNAN_KOMUT == "")
                        {
                            throw new ArgumentException("Aramaya çalışıyorum ama Etkenini bulamıyorum. Elde ettiğim sonuç: " + BİRİKİNTİ);
                        }
                        else
                        {
                            // BULUNAN_KOMUT'tan kurtulalım.
                            KOMUTLAR.Add(Tuple.Create((int)NopenNode.ETKEN,BULUNAN_KOMUT));
                            if (Log == 1) Console.WriteLine("2-KOMUT'tan komut eklendi: " + BİRİKİNTİ);
                            BİRİKİNTİ = BİRİKİNTİ.Substring(BULUNAN_KOMUT.Length);
                            BULUNAN_KOMUT = "";

                            // BİRİKİNTİ'nin başındaki boşlukları temizleyelim.
                            if (BİRİKİNTİ.Length > 0)
                            {
                                while (char.IsWhiteSpace(BİRİKİNTİ[0]))
                                {
                                    BİRİKİNTİ = BİRİKİNTİ.Substring(1);
                                    if (BİRİKİNTİ.Length == 0) break;
                                }
                            }

                            if (char.IsWhiteSpace(Karakter))
                            {
                                continue;
                            }

                            if (BİRİKİNTİ.Length == 0)
                            {
                                BİRİKİNTİ += Karakter;
                                EKLENDİ = true;
                                continue;
                            }

                            // VERİ mi diye bak:
                            foreach ((char başlangıç, char bitiş) Operatör in OPERATÖRLER)
                            {
                                if (Operatör.başlangıç == BİRİKİNTİ[0])
                                {
                                    OPERATÖR = Operatör;
                                    if (!EKLENDİ) BİRİKİNTİ += Karakter;
                                }
                            }
                            if (OPERATÖR == ('\0', '\0')) continue;

                            bool SAYIDIR1 = false, SAYIDIR2 = false;
                            foreach (char Rakam in RAKAMLAR)
                            {
                                if (!EKLENDİ && Karakter == Rakam) SAYIDIR2 = true;
                                if (Rakam == BİRİKİNTİ[0]) SAYIDIR1 = true;
                            }

                            if (SAYIDIR1)
                            {
                                if (SAYIDIR2)
                                {
                                    RAKAM = true;
                                    if (!EKLENDİ) BİRİKİNTİ += Karakter;
                                    continue;
                                }
                                else if (EKLENDİ)
                                {
                                    RAKAM = true;
                                    continue;
                                }

                                else
                                {
                                    if (Log == 1) Console.WriteLine("3-KOMUT'tan komut eklendi: " + BİRİKİNTİ);
                                    BİRİKİNTİ = "" + Karakter;
                                    continue;
                                }
                            }
                        }
                    }
                }

                // Şu an bir veri yakalanmaktadır.
                else
                {
                    if (char.IsWhiteSpace(Karakter)) continue;
                    // ETKEN mi diye bak:
                    foreach (string Etken in Etkenler.Keys)
                    {
                        if (Etken == "")
                        {
                            throw new ArgumentNullException("Bu listeyi nerden elde ettin bilmiyorum ama verdiğin Etken boş! kabul edilemez, program sonlanacak.");
                        }
                        if (Karakter == Etken[0])
                        {
                            BİRİKİNTİ += Karakter;
                            break;
                        }
                    }

                    if (BİRİKİNTİ != "")
                    {
                        continue;
                    }

                    // VERİ mi diye bak:
                    foreach ((char başlangıç, char bitiş) Operatör in OPERATÖRLER)
                    {
                        if (Operatör.başlangıç == Karakter)
                        {
                            OPERATÖR = Operatör;
                            BİRİKİNTİ += Karakter;
                            break;
                        }
                    }

                    if (BİRİKİNTİ != "")
                    {
                        continue;
                    }

                    foreach (char Rakam in RAKAMLAR)
                    {
                        if (Rakam == Karakter)
                        {
                            RAKAM = true;
                            BİRİKİNTİ += Karakter;
                            break;
                        }
                    }

                    if (BİRİKİNTİ != "")
                    {
                        continue;
                    }
                    
                    if (Mode == 0)
                    {
                        HATA_BİRİKİNTİSİ += Karakter;
                    }
                    else
                    {
                        BİRİKİNTİ = "";
                    }
                }
            }
            if (BİRİKİNTİ != "" && HATA_BİRİKİNTİSİ == "")
            {
                string biriken;
                bool VAR = false;

                foreach(string ETKEN in Etkenler.Keys)
                {
                    if (ETKEN == BİRİKİNTİ)
                    {
                        VAR = true;
                    }
                }

                if (VAR)
                {
                    KOMUTLAR.Add(Tuple.Create((int)NopenNode.ETKEN, BİRİKİNTİ));
                    return;
                }

                if (BİRİKİNTİ.Length > 9)
                {
                    biriken = BİRİKİNTİ.Substring(0, 10);
                }
                else
                {
                    biriken = BİRİKİNTİ;
                }
                
                throw new ArgumentException("BİRİKİNTİ sonuca kavuşamamış, bir şeyi açık unutmuşsun: " + biriken);
            }
            else if (HATA_BİRİKİNTİSİ.Length > 0)
            {
                throw new FormatException('|' + HATA_BİRİKİNTİSİ + "..." + '|' + " ifadesinin ne olduğunu anlayamadım. Eğer doğru yazdığın bir veri türü ise kullandığın NopenCompiler'ı güncelle. Eğer bir Etken ise kütüphanelerini kontrol et");
            }
        }
    }
}