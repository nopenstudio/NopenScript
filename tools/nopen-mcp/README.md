# nopen-mcp — NopenScript v2 Yerel MCP Sunucusu

`nopen-mcp`, NopenScript v2 kodunu `--katı` ile derleyen ve SDK başvuru verilerini sunan yerel `stdio` MCP sunucusudur. Python 3.10+ ve .NET 10 gerekir. Katalog, depoda sürümlenen 20 sağlayıcı ve 273 fiilden oluşur.

## Araçlar

1. `nopen_compile_strict` — Kodu gerçek `Nopen.Compiler.dll --katı` ile derleyip yapılandırılmış tanı listesi döndürür (`core`, `arayuz`, `topluyo`, `os` modları).
2. `nopen_style_check` — `scripts/ns-style-check.py` Dil Anayasası kapısını çalıştırır.
3. `nopen_catalog` — 20 NopenOS sağlayıcısı / 273 kısa Türkçe fiil, `arayüz.nbl` ve `topluyo-bot.nbl` v2.0.0 şablon/fiil kataloğunu arar.
4. `nopen_examples` — `--katı` doğrulanmış 6 kategorilik (`temel`, `arayuz`, `bot`, `ag`, `dosya`, `sistem`) altın örnek havuzunu döndürür.

## İstemci Yapılandırması (stdio)

Önce depo kökünde `dotnet build Compiler -c Release` çalıştırın. Aşağıdaki yolu kendi depo yolunuzla değiştirin. İstemcinin çalışma dizini değişse de sunucu kendi kaynaklarını bulur.

```json
{
  "mcpServers": {
    "nopen-mcp": {
      "command": "python3",
      "args": ["/tam/yol/NopenScript/tools/nopen-mcp/server.py"]
    }
  }
}
```

Çekirdek derleme ve stil denetimi yalnızca bu depoyu kullanır. SDK örnekleri için aşağıdaki yolları istemciye ortam değişkeni olarak verin. Depolar yan yana duruyorsa sunucu aynı yolları otomatik bulur.

| Değişken | Dosya veya dizin |
| --- | --- |
| `NOPENOS_SDK_DIR` | nopenos içinde `make api4-sdk` ile üretilen `build/api4-sdk` |
| `NOPEN_ARAYUZ_NBL` | NopenEngine içinde `make arayuz` ile üretilen `build/arayüz.nbl` |
| `NOPEN_ARAYUZ_MANIFEST` | Aynı Engine derlemesinden `build/nopen.ui.tree.npm2` |
| `NOPEN_TOPLUYO_NBL` | Topluyo Bot SDK v2.0.0 sürümündeki `topluyo-bot.nbl` |
| `NOPEN_COMPILER`, `DOTNET` | İsteğe bağlı özel derleyici DLL ve `dotnet` yolları |

SDK örnekleri için [NopenOS kılavuzuna](https://github.com/nopenstudio/nopenos), [arayüz.nbl kılavuzuna](https://github.com/nopenstudio/NopenEngine/blob/main/docs/arayuz-kullanim.md) ve [Topluyo Bot SDK sürümlerine](https://github.com/nopenstudio/topluyo-ns/releases) bakın. Derleme aracı örnekleri çalıştırmaz. Bot çalıştırırken NopenOS ağ politikasını ayrıca yapılandırın.

## Doğrulama

```bash
python3 tools/nopen-mcp/test_mcp_e2e.py
python3 docs/portal/verify_portal.py
```

Portal doğrulayıcısı, örnekler geçince Cloudflare Pages arşivini `build/script-nopenstudio-net-v2.zip` yoluna yazar. Çıktı yolunu `--output` ile değiştirebilirsiniz.
