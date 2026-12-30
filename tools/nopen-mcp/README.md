# nopen-mcp — NopenScript v2 Yerel MCP Sunucusu

`nopen-mcp`, yapay zekâ kodlama ajanlarının NopenScript v2 (`--katı`) kodunu doğrudan derlemesi, stil anayasasını denetlemesi, canlı SDK kataloğunu (20 NopenOS sağlayıcısı / 273 fiil + `arayüz.nbl` + `topluyo-bot.nbl` v2.0.0) sorgulaması ve doğrulanmış altın örnekleri çekmesi için sıfır bağımlılıklı yerel `stdio` MCP sunucusudur.

## Araçlar

1. `nopen_compile_strict` — Kodu gerçek `Nopen.Compiler.dll --katı` ile derleyip yapılandırılmış tanı listesi döndürür (`core`, `arayuz`, `topluyo`, `os` modları).
2. `nopen_style_check` — `scripts/ns-style-check.py` Dil Anayasası kapısını çalıştırır.
3. `nopen_catalog` — 20 NopenOS sağlayıcısı / 273 kısa Türkçe fiil, `arayüz.nbl` ve `topluyo-bot.nbl` v2.0.0 şablon/fiil kataloğunu arar.
4. `nopen_examples` — `--katı` doğrulanmış 6 kategorilik (`temel`, `arayuz`, `bot`, `ag`, `dosya`, `sistem`) altın örnek havuzunu döndürür.

## İstemci Yapılandırması (stdio)

```json
{
  "mcpServers": {
    "nopen-mcp": {
      "command": "python3",
      "args": ["tools/nopen-mcp/server.py"]
    }
  }
}
```

## Doğrulama

```bash
python3 tools/nopen-mcp/test_mcp_e2e.py
```
