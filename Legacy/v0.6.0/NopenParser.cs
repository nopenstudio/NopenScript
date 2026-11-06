using NopenCompiler.Config;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace NopenCompiler.Parser
{
    public class NopenParser
    {
        public NopenCompilerConfig NCC;
        public List<NopenNode> AST;
        public List<NopenNode> PST;

        
        public NopenParser(NopenCompilerConfig NCC)
        {
            this.NCC = NCC;
        }

        public void Builder(List<NopenNode> PST)
        {
            int ID = 0;
            List<NopenNode> AST = new List<NopenNode>();
            List<NopenNode> Liste = new List<NopenNode>();

            bool LİSTE = false, İÇİÇE = false;
            List<NopenNode> CÜMLE = new List<NopenNode>();
            List<NopenNode> İÇCÜMLE = new List<NopenNode>();

            int Sıra = 0;
            foreach (NopenNode Node in PST)
            {
                if (İÇİÇE)
                {
                    İÇCÜMLE.Add(Node);
                }
                else
                {
                    CÜMLE.Add(Node);
                }

                if (Node.Tür == NopenNode.ETKEN)
                {
                    if (Node.EtkenDeposu.İsim == ";")
                    {
                        CÜMLE.RemoveAt(CÜMLE.Count - 1);
                        if (İÇCÜMLE.Count > 0) throw new ArgumentException($"{Sıra.ToString()}. cümlede, iç içe cümleler ';' içermez. iç içe cümleler: '()'");
                        if (LİSTE)
                        {
                            Liste.Add(new NopenNode(ID, "", NopenNode.CÜMLE, Dizin: CÜMLE));
                            CÜMLE.Clear();
                        }
                        else
                        {
                            AST.Add(new NopenNode(ID, "", NopenNode.CÜMLE, Dizin: CÜMLE));
                            CÜMLE.Clear();
                            Sıra++;
                        }
                        ID++;
                    }
                    else if (Node.EtkenDeposu.İsim == "{")
                    {
                        CÜMLE.RemoveAt(CÜMLE.Count - 1);
                        LİSTE = true;
                    }
                    else if (Node.EtkenDeposu.İsim == "}")
                    {
                        CÜMLE.RemoveAt(CÜMLE.Count - 1);
                        LİSTE = false;
                        AST.Add(new NopenNode(ID, "", NopenNode.LİSTE, Dizin: Liste));
                        if (CÜMLE.Count > 0)
                        {
                            throw new InvalidCastException($"{Sıra.ToString()}. cümledeki listenin cümlesi sonlanmamış. Ciddi hatalara yol açabilir, düzeltmelisin.");
                        }
                        Liste.Clear();
                        ID++;
                    }
                    else if (Node.EtkenDeposu.İsim == "(")
                    {
                        CÜMLE.RemoveAt(CÜMLE.Count - 1);
                        İÇİÇE = true;
                    }
                    else if (Node.EtkenDeposu.İsim == ")")
                    {
                        CÜMLE.Add(new NopenNode(ID, "", NopenNode.CÜMLE, Dizin: İÇCÜMLE));
                        İÇCÜMLE.Clear();
                        Sıra++;
                        İÇİÇE = false;
                        ID++;
                    }
                    continue;
                }

            }

            this.AST = AST;
        }

        public void Parser(List<Tuple<int, string>> Pointler)
        {
            List<NopenNode> PST = new List<NopenNode>();

            int ID = 0;
            string BEKLE = "";
            bool ONDALIK = false;
            int Sıra = 0;
            foreach (Tuple<int, string> Point in Pointler)
            {
                if (Point.Item2 == ";") Sıra += 1;
                if (string.IsNullOrEmpty(Point.Item2)) continue;
                if (Point.Item2[0] == '#' || Point.Item2[0] == '|') continue;

                if (BEKLE != "")
                {
                    if (Point.Item2 == ".")
                    {
                        ONDALIK = true;
                        BEKLE += Point;
                        continue;
                    }
                    else if (ONDALIK)
                    {
                        if (Point.Item1 == NopenNode.SAYI)
                        {
                            PST.Add(new NopenNode(ID, BEKLE + Point, NopenNode.ONDALIK));
                            BEKLE = "";
                            ONDALIK = false;
                            ID++;
                        }
                        else
                        {
                            throw new InvalidCastException($"{Sıra.ToString()}. cümledeki {BEKLE} ifadesi ondalık ifade bekliyor. {Point} maalesef ondalığa dönüştürülemiyor.");
                        }
                        continue;
                    }
                    else
                    {
                        PST.Add(new NopenNode(ID, BEKLE, NopenNode.SAYI));
                        BEKLE = "";
                        ID++;
                    }
                }
                if (Point.Item2[0] == '"')
                {
                    if (Point.Item2.Length == 1) throw new ArgumentNullException($"{Sıra.ToString()}. cümlede tek bir \" işaretine rastlandı. Lütfen desteklenen Lexerı kullanın.");
                    else if (Point.Item2.Length == 2)
                    {
                        if (Point.Item2 == "\"\"") PST.Add(new NopenNode(ID, "", NopenNode.YAZI));
                        else throw new ArgumentNullException($"{Sıra.ToString()}. cümlede \" işaretinden sonra bitiş için olmayan başka bir işarete rastlandı. Lütfen desteklenen Lexerı kullanın.");
                    }
                    else
                    {
                        PST.Add(new NopenNode(ID, Point.Item2.Substring(1, Point.Item2.Length - 2), NopenNode.YAZI));
                    }
                    ID++;

                }
                else if (Point.Item1 == NopenNode.SAYI) { if (BEKLE == "") BEKLE += Point; }
                else if (Point.Item2 == "doğru" || Point.Item2 == "yanlış")
                {
                    PST.Add(new NopenNode(ID, Point.Item2, NopenNode.ÖNERME));
                    ID++;
                }
                else
                {
                    if (Point.Item1 == NopenNode.ETKEN) PST.Add(new NopenNode(ID, "", NopenNode.ETKEN, NCC.Etkenler[Point.Item2]));
                    ID++;
                }
            }

            this.PST = PST;
        }
    }
}