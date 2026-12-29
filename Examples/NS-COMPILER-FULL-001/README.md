# Derleyici envanter örneği

Dokuz kütüphane sırasıyla miktar, rezerv, sevkiyat, paketleme, denetim, depo, dağıtım, mutabakat ve rapor adımlarını çalıştırır. Her modül `f` fiilini dışa aktarır. İlk modülden sonraki modüller bir önceki `f` fiilini `g` adıyla çağırır. Uygulama rapor modülünü kullanır.

Release derlemesinden sonra `node Tests/e2e-v2-runtime.mjs` dokuz modülü katı modda derler ve son uygulamayı C11 çalışma zamanında çalıştırır. Aynı test `exams` ve `project-v1` dizinlerindeki NopenScript kaynaklarını da derler.
