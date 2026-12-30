# NopenScript v2 kitaplık kullanımı

`.ns` kaynak dosyasıdır. `.nbl` derlenmiş kitaplıktır, `.app` ise çalışma zamanının açtığı giriş paketidir. NopenScript v2, uygulamalar ve fiil kitaplıkları için ABI 1.1 kullanır. Dışa açık şablon veya sabit bildirimleri ABI 1.2 kitaplık uzantısını kullanır. Uygulama ve kitaplık için aynı derleyici/Runtime revizyonunu seçin. [İkili paket belirtimi](../Specifications/NS-004-ABI-v1.1.md)

## Kitaplık yazın ve çağırın

NopenScript kökünde [.NET 10 ve C11 araçlarını](../README.md#gereksinimler) hazırlayın. Aşağıdaki komutlar tüm örnek dosyalarını `build/kitaplik-ornek` dizinine yazar.

```sh
dotnet build Compiler/Nopen.Compiler.csproj -c Release -nologo
cmake -S Runtime -B build/kitaplik-runtime
cmake --build build/kitaplik-runtime

mkdir -p build/kitaplik-ornek
cat > build/kitaplik-ornek/hesap.ns <<'NS'
Nesne oluştur Ölçü Kutusu: { Boyut: 2. }
Fiil oluştur topla: Tam İlk, Tam İkinci { (İlk + İkinci) tut. }
NS
cat > build/kitaplik-ornek/örnek.ns <<'NS'
kat "hesap".

Ölçü Kutusu oluştur Kutu: {}
40, Kutu'daki Boyut >> topla tut.
NS

compiler=Compiler/bin/Release/net10.0/Nopen.Compiler.dll
kitaplik=build/kitaplik-ornek/hesap.nbl
uygulama=build/kitaplik-ornek/örnek.app
dotnet "$compiler" compile build/kitaplik-ornek/hesap.ns \
  --katı --module hesap --export topla -o "$kitaplik"
dotnet "$compiler" inspect-library "$kitaplik"
dotnet "$compiler" compile build/kitaplik-ornek/örnek.ns \
  --katı --reference "$kitaplik" -o "$uygulama"
build/kitaplik-runtime/nopen-runtime verify --lib "$kitaplik" "$uygulama"
build/kitaplik-runtime/nopen-runtime run --lib "$kitaplik" "$uygulama"
```

Örnek `42` döndürür. `--module` kitaplığın içerideki modül adıdır ve `kat "hesap".` bunu çözer. Üst düzey nesne bildirimleri ve sabitler kütüphane şablon kataloğunda yer alır. Üst düzey fiillerin dışa açılması için her fiile ayrı `--export` verin. Bir projede hazır `.nbl` bağımlılıkları `nopen.project.json` içindeki `dependencies` dizisine, proje köküne göre dosya yolları olarak yazılabilir. Örneğin `"dependencies": ["paketler/hesap.nbl"]` ve `"strict": true` ile `nopen build` aynı katı derleme yolunu kullanır.

## Dışarıdan gelen bir kitaplığı devralın

Aşağıdaki inceleme adımları, dosya sağlandığında `topluyo.nbl` için de uygulanır. Bir yapay zekâ veya uygulama geliştiricisine kullanım örneği vermeden önce kitaplık üreticisinden dosyayı, üretildiği NopenScript revizyonunu ve bir örnek çağrı isteyin.

1. Dosyayı proje kökünün altında bir bağımlılık dizinine koyun. `dotnet "$compiler" inspect-library paketler/topluyo.nbl` ile `module`, `exports`, `imports`, `templates` ve `constants` alanlarını kaydedin. Derleyici modül adını ve çağrılabilir fiilleri bu katalogdan okur.
2. Kaynakta `kat "topluyo".` kullanmadan önce inceleme çıktısındaki `module` alanının `topluyo` olduğunu doğrulayın. Çağrılarda katalogdaki gerçek Türkçe fiil adını ve açık parametre sırasını kullanın. Örnek çağrıyı `--katı --reference paketler/topluyo.nbl` ile derleyin.
3. Aynı dosyayı Runtime'a `--lib paketler/topluyo.nbl` ile verin. Kitaplık başka bir `.nbl`ye başvuruyorsa derleyiciye ve Runtime'a ilgili bağımlılıkları da verin. `imports` altında yerel sağlayıcılar görünüyorsa o sağlayıcıların manifesti ve Runtime kayıtları, tüketen uygulamanın gereksinimlerine eklenir.
4. Sonraki geliştiriciye modül adını, incelenen dosyanın SHA-256 özetini, derleyici/Runtime revizyonunu ve geçen `.ns` örneğini teslim edin. Editor ve Runtime APK uyumluluğu, güncellenmiş kitaplık paketiyle Android tarafında ayrıca doğrulanır.

`E_LINK` bağımlılık yolu, modül adı veya ABI uyumsuzluğu için ilk denetim noktasıdır. `E_ÇAKIŞMA` aynı kapsamdaki adların iki kaynak konumunu gösterir. Yerel sağlayıcı hatalarında `imports` alanındaki sağlayıcıyı uygulamayı çalıştıran host ile karşılaştırın.

## Arayüz ve işletim sistemi sağlayıcıları

`arayüz.nbl` bileşen ağacı için NopenEngine belge derleyicisi ve `nopen.ui.tree` sağlayıcısı kullanılır. Hazır uygulamalar ve özel pencere örneği [NopenEngine kılavuzunda](https://github.com/nopenstudio/NopenEngine/blob/main/docs/arayuz-kullanim.md) yer alır. Dosya, ağ ve süreç sağlayıcılarının sözleşmeleri [NopenOS SDK kataloğunda](https://github.com/nopenstudio/nopenos/blob/main/api/v4/README.md) yer alır.
