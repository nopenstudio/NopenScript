using NopenCompiler.Config;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;

namespace NopenCompiler
{
    public class NopenCompiler
    {
        public Dictionary<string, string> Nesneler;
        public List<NopenNode> Script;
        public NopenCompilerConfig NCC;
        public Dictionary<string, byte> Komutlar = new Dictionary<string, byte>();

        public NopenCompiler(NopenCompilerConfig NCC, List<NopenNode> Script)
        {
            this.NCC = NCC;
            this.Script = Script;
            Komutlar = new Dictionary<string, byte>()
            {
                { "DATA_STORAGE_ADD", 0 },
                { "COMMAND_STORAGE_ADD", 1 },
                { "CLEAR", 2 },
                { "REFERENCE", 3 },
                { "CAUGHT_LEFT", 4 },
                { "CAUGHT_RIGHT", 5 },
                { "FACTOR", 6 },

                { "NEW_FACTOR", 255 },
            };

            
            File.WriteAllBytes("factors.nbf", Factors().ToArray());
            File.WriteAllBytes("nodes.nbn", Nodes(Script).ToArray());
        }

        public List<byte> Nodes(List<NopenNode> Script)
        {
            List<byte> İçerik = new List<byte>();
            foreach (NopenNode Node in Script)
            {
                byte[] BaytID = BitConverter.GetBytes(Node.ID);
                if (BaytID.Length != 4) throw new ArgumentOutOfRangeException($"Bytecode olarak her bir Etken ID'si 4 byte veri olarak kaydedilmelidir ama burada {BaytID.Length} tane byte var.");
                İçerik.AddRange(BaytID);

                if (Node.Tür == NopenNode.SAYI)
                {
                    byte[] SAYI = BitConverter.GetBytes(Node.SayıDeposu);
                    if (SAYI.Length != 4) throw new ArgumentOutOfRangeException($"Sayılar bu NopenCompiler sürümünde 4 byte olarak desteklenir ama burada {SAYI.Length} tane byte var.");
                    İçerik.Add(NopenNode.SAYI);
                    İçerik.AddRange(SAYI);
                }

                else if (Node.Tür == NopenNode.ONDALIK)
                {
                    byte[] ONDALIK = BitConverter.GetBytes(Node.OndalıkDeposu);
                    if (ONDALIK.Length != 4) throw new ArgumentOutOfRangeException($"Sayılar bu NopenCompiler sürümünde 4 byte olarak desteklenir ama burada {ONDALIK.Length} tane byte var.");
                    İçerik.Add(NopenNode.ONDALIK);
                    İçerik.AddRange(ONDALIK);
                }
                else if (Node.Tür == NopenNode.KARAKTER)
                {
                    byte[] KARAKTER = BitConverter.GetBytes(Node.KarakterDeposu);
                    if (KARAKTER.Length != 2) throw new ArgumentOutOfRangeException($"Karakterler bu NopenCompiler sürümünde 2 byte olarak desteklenir ama burada {KARAKTER.Length} tane byte var.");
                    İçerik.Add(NopenNode.KARAKTER);
                    İçerik.AddRange(KARAKTER);
                }
                else if (Node.Tür == NopenNode.YAZI)
                {
                    byte[] YAZI = Encoding.UTF8.GetBytes(Node.YazıDeposu);
                    byte[] UZUNLUK = BitConverter.GetBytes(YAZI.Length);
                    if (UZUNLUK.Length != 4) throw new ArgumentOutOfRangeException($"Sayılar bu NopenCompiler sürümünde 4 byte olarak desteklenir ama bu metnin uzunluk değerini depolayan sayı {UZUNLUK.Length} byte çünkü metnin (hey MaşaAllah) {YAZI.Length} byte!");
                    İçerik.Add(NopenNode.YAZI);
                    İçerik.AddRange(UZUNLUK);
                    İçerik.AddRange(YAZI);
                }
                else if (Node.Tür == NopenNode.ETKEN)
                {
                    byte[] ETKEN = BitConverter.GetBytes(Node.EtkenDeposu.ID);
                    if (ETKEN.Length != 4) throw new ArgumentOutOfRangeException($"Bu programında çok fazla Etken var ve bu kadar 4 byte'ı aşıyor. Sayılar bu NopenCompiler sürümünde 4 byte olarak desteklenir ama burada {ETKEN.Length} tane byte var.");
                    İçerik.Add(NopenNode.ETKEN);
                    İçerik.AddRange(ETKEN);
                }
                else if (Node.Tür == NopenNode.ÖNERME)
                {
                    byte ÖNERME = BitConverter.GetBytes(Node.ÖnermeDeposu)[0];
                    İçerik.Add(NopenNode.ÖNERME);
                    İçerik.Add(ÖNERME);
                }
                else if (Node.Tür == NopenNode.CÜMLE)
                {
                    İçerik.Add(NopenNode.CÜMLE);
                    İçerik.AddRange(Nodes(new List<NopenNode>(Node.CümleDeposu)));
                    İçerik.Add(NopenNode.CÜMLE_BİTİR);
                }
                else if (Node.Tür == NopenNode.LİSTE)
                {
                    İçerik.Add(NopenNode.LİSTE);
                    İçerik.AddRange(Nodes(new List<NopenNode>(Node.ListeDeposu)));
                    İçerik.Add(NopenNode.LİSTE_BİTİR);
                }
            }
            return İçerik;
        }

        public List<byte> Factors()
        {
            List<byte> İçerik = new List<byte>();
            foreach (KeyValuePair<string, Etken> Etken in NCC.Etkenler)
            {
                byte[] BaytID = BitConverter.GetBytes(Etken.Value.ID);
                if (BaytID.Length != 4) throw new ArgumentOutOfRangeException($"Bytecode olarak her bir Etken ID'si 4 byte veri olarak kaydedilmelidir ama burada {BaytID.Length} tane byte var.");
                İçerik.AddRange(BaytID);

                foreach (string Satır in Etken.Value.KomutDeposu)
                {
                    string BİRİKİNTİ = "";
                    foreach (string Sözcük in Satır.Split(' '))
                    {
                        if (String.IsNullOrEmpty(Sözcük)) continue;
                        if (BİRİKİNTİ != "")
                        {
                            bool VARDIR = false;
                            bool İÇERİYOR = false;
                            if (BİRİKİNTİ == "FACTOR") BİRİKİNTİ = Sözcük;
                            foreach (string ETKEN in NCC.Etkenler.Keys)
                            {
                                if (ETKEN == BİRİKİNTİ)
                                {
                                    VARDIR = true;
                                }
                                else if (ETKEN.StartsWith(BİRİKİNTİ))
                                {
                                    İÇERİYOR = true;
                                }
                            }

                            if (İÇERİYOR)
                            {
                                BİRİKİNTİ += " " + Sözcük;
                                continue;
                            }
                            else if (VARDIR)
                            {
                                byte[] ID = BitConverter.GetBytes(NCC.Etkenler[BİRİKİNTİ].ID);
                                if (ID.Length != 4) throw new ArgumentOutOfRangeException($"Bytecode olarak her bir Etken ID'si 4 byte veri olarak kaydedilmelidir ama burada {ID.Length} tane byte var.");
                                İçerik.AddRange(ID);
                            }
                            else
                            {
                                throw new ArgumentException($"Bilinmeyen bir hata oluştu. Sözcük: {Sözcük}, Etken arama sonucu (Birikinti): {BİRİKİNTİ}");
                            }
                        }

                        else if (Komutlar.ContainsKey(Sözcük))
                        {
                            İçerik.Add(Komutlar[Sözcük]);
                            if (Sözcük == "FACTOR")
                            {
                                BİRİKİNTİ = Sözcük;
                            }
                        }
                        else if (Sözcük[0] == '$')
                        {
                            BİRİKİNTİ = Sözcük.Substring(1);
                            İçerik.Add(Komutlar["FACTOR"]);
                        }
                    }
                }
                İçerik.Add(Komutlar["NEW_FACTOR"]);
            }
            return İçerik;
        }
    }
}