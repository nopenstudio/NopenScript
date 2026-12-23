"""API 3 gate: six spaced Turkish verbs compile without E_AMBIG."""
import pathlib
import subprocess
import sys
import tempfile

verbs = ["İşçi Başlat", "Mesaj Gönder", "Sonuç Bekle", "Süre Kur", "Görev Sabitle", "Sabit Çöz"]
with tempfile.TemporaryDirectory() as directory:
    root = pathlib.Path(directory)
    for index, verb in enumerate(verbs):
        source = root / f"verb{index}.ns"
        source.write_text(f"oluştur |Modül|: {{ fiil oluştur |{verb}|: {{ 7 tut. }} }}\nModül'deki {verb}.\n", encoding="utf-8")
        run = subprocess.run([sys.argv[1], sys.argv[2], "compile", str(source), "-o", str(source.with_suffix('.app'))], capture_output=True, text=True)
        assert run.returncode == 0, (verb, run.stdout, run.stderr)
        assert "E_AMBIG" not in run.stdout + run.stderr
        print("PASS", verb)
