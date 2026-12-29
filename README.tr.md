# Claude Usage Bar

Claude aboneliğinin 5 saatlik ve haftalık limiti, doğrudan Windows 10 veya 11 görev çubuğunda.

![Göstergenin koyu ve açık görev çubuğundaki tüm renkleri](docs/preview.tr.png)

[English](README.md)

- **Giriş bilgilerine dokunmaz.** Sayıları resmi `claude` programına sorar, onun giriş dosyasını okumaz.
- **Claude ile birlikte görünür.** Claude penceresi açıkken çıkar, kapatınca gizlenir.
- **Küçüktür.** Tek kaynak dosyası, tek küçük `.exe`. Başka bir şey kurman gerekmez.

Resmi değildir. Anthropic ile bağlantısı yoktur ve Anthropic tarafından onaylanmamıştır.

## Gerekenler

- Windows 11 veya Windows 10 1809 ve üstü
- Claude masaüstü uygulaması
- Claude aboneliği. Kuruluysa [Claude Code](https://claude.com/claude-code), değilse masaüstü uygulamasının Code sekmesi için indirdiği kopya kullanılır.

## Kurulum

1. [Releases](https://github.com/NeGitNeGel/claude-usage-bar/releases) sayfasından `ClaudeUsageBar.zip` dosyasını indir ve klasöre çıkar.
2. `install.cmd` dosyasını çalıştır. Yalnızca senin kullanıcına kurulur, yönetici izni istemez. Claude Code girişi yoksa tarayıcı açılır: bir kez onayla. Bu, masaüstü uygulamasındaki girişten ayrıdır.

Dosyalar imzalı değil. Bu yüzden Windows SmartScreen uyarısı gösterebilir, Akıllı Uygulama Denetimi programı engelleyebilir. Sürümler GitHub Actions ile bu kaynaktan derlenir. İndirdiğin dosyayı doğrulamak için:

```
gh attestation verify ClaudeUsageBar.zip --repo NeGitNeGel/claude-usage-bar
```

İstersen repoyu indirip `install.cmd` dosyasını orada da çalıştırabilirsin. Programı Windows ile gelen derleyiciyle derler.

Kaldırmak için `uninstall.cmd` dosyasını çalıştır.

## Kullanım

- **Giriş yap:** gösterge giriş gerektiğini yazıyorsa tıkla. kalan yüzde ve sıfırlanma zamanları.
- **Tıkla:** hemen yenile. Kendiliğinden de 5 dakikada bir yenilenir.
- **Sürükle:** görev çubuğunda taşı. Sola yaslı ve ortalı düzenin konumu ayrı hatırlanır.
- **Sağ tıkla:** kalanı göster, konumu sıfırla veya kapat.

Görev çubuğu neredeyse doluysa dar görünüm kendiliğinden devreye girer. Küçük görev çubuğunda (Windows 10 küçük simgeler) gösterge küçülür.

| Renk | Kullanılan |
|---|---|
| Yeşil | %50'nin altı |
| Sarı | %50-79 |
| Kırmızı | %80 ve üstü |
| Gri | 20 dakikadır güncellenemedi |

## Nasıl çalışır

Oturum açılışında gizli bir süreç başlar ve Claude penceresini bekler. Pencere açıkken 5 dakikada bir `claude -p /usage` çalıştırır; bu komut modele istek göndermez. Programın kendisi internete bağlanmaz.

## Bilinen sınırlar

- Yalnızca ana ekranda görünür.
- Dikey görev çubuğu desteklenmez.
- Windows 10 desteği, aynı görev çubuğuna sahip Windows Server 2022 üzerinde otomatik denetlenir; gerçek bir Windows 10 bilgisayarda denenmedi. Bir sorun görürsen issue aç.
- Windows 10'da görev çubuğu ortalanamadığı için bu menü seçeneği gizlenir.
- Windows'ta görev çubuğuna yerleşmenin resmi bir yolu yok; bir Windows güncellemesi yerleşimi bozabilir.
- Görev çubuğunu değiştiren programlar desteklenmez.
- Sayılar `/usage` metninden okunur. Metin değişirse program güncellenene kadar "veri yok" yazar.

## Lisans

[MIT](LICENSE)