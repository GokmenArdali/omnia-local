# Omnia Local

**Türkçe** | [English](README.en.md)

> **In English:** Omnia Local is a Windows toolbox that converts files, edits PDFs, transcribes video, runs OCR, downloads videos and translates text from one interface. Files are processed on your own computer. Built with C# / .NET 10, React and TypeScript. See the [English README](README.en.md) for features, architecture and setup.

Windows için, dosyalarınızı kendi bilgisayarınızda işleyen araç kutusu. Video indirme, dosya dönüştürme, PDF düzenleme, videodan yazıya, OCR ve çeviri tek bir arayüzde toplanır.

Dönüştürme, PDF, OCR ve yazıya dökme işlemlerinde dosyalarınız hiçbir sunucuya yüklenmez. İnternet yalnızca video indirirken, araç ve modelleri kurup güncellerken ve bir çeviri servisi ayarladıysanız metni ona gönderirken kullanılır.

![Dönüştür sayfası: farklı türde üç dosya ve hedef biçimleri](docs/images/donustur.png)

## Özellikler

- **İndir:** yt-dlp'nin desteklediği sitelerden video veya ses, altyazı ve oynatma listesi.
- **Dönüştür:** belge, PDF, görsel, video, ses, e-kitap ve arşiv; toplu dönüştürme; Real-ESRGAN ile görseli 2, 3 veya 4 kat büyütme.
- **PDF:** birleştirme, bölme, sıkıştırma, şifreleme, filigran, PDF/A ve onarma. Düzenleyicide metin, imza, vurgu, not, form doldurma ve kalıcı karartma.
- **Videodan yazıya:** Whisper ile metin ve altyazı; ekran kartı Vulkan destekliyorsa GPU'da çalışır.
- **OCR:** görsel, taranmış PDF, pano veya ekran görüntüsünden metin.
- **Çeviri:** görsel, metin ve video altyazısı; DeepL veya LibreTranslate ile.
- **Windows sağ tık menüsü:** dosyayı Omnia'yı açmadan dönüştürme.

| PDF düzenleyici | OCR |
|---|---|
| ![PDF düzenleyici: araç çubuğu ve açık bir belge](docs/images/pdf-duzenleyici.png) | ![OCR sayfası: taranmış belge ve çıkarılan metin](docs/images/ocr.png) |

![Araçlar sayfası: harici programlar ve durumları](docs/images/araclar.png)

## Hızlı başlangıç

Hazır kurulum dosyası yok, uygulama kaynaktan derlenir. 64 bit Windows, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) ve [Node.js 20+](https://nodejs.org) gerekir.

```powershell
git clone https://github.com/GokmenArdali/omnia-local.git
cd omnia-local
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

Derleme bitince proje kökünde oluşan **`Omnia.lnk`** kısayoluna çift tıklayın. Tray'de ikon belirir ve Omnia varsayılan tarayıcıda açılır. Kapatmak için tray ikonuna sağ tıklayıp **Çıkış**'ı seçin. İlk açılışta **Araçlar** sayfasından FFmpeg gibi eksik araçları kurun.

- Omnia Windows başlangıcına kendini eklemez; siz açmadıkça çalışmaz.
- Omnia zaten çalışırken exe'yi tekrar açarsanız ikinci bir sunucu başlamaz. Çalışan örneğin adresi tarayıcıda yeni sekmede açılır ve ikinci süreç hemen kapanır.

## Durum

Kişisel kullanım için geliştirilen bir projedir. Şu parçalar henüz uçtan uca denenmedi: Server modu, Calibre ile e-kitap dönüşümü, LibreOffice ile Word (docx) dönüşümü ve gerçek bir DeepL hesabıyla çeviri.

## Publish (kullanılacak exe)

```powershell
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

Script şunları yapar:

- `publish\Omnia.exe`'yi üretir: Release, win-x64, self-contained, araçlar hariç ~226 MB.
- Proje kökünde `Omnia.lnk` kısayolunu oluşturur.
- `publish\` çalışıyorsa önce kapatır.
- İsteğe bağlı `-SeedFromDebug` verilirse, `publish\` içinde henüz yoksa geliştirme derlemesinin indirdiği `tools\` klasörünü ve `data\settings.json` dosyasını kopyalar. Böylece ffmpeg, Whisper modelleri ve diğer araçlar yeniden inmez.

Yeniden publish'te `publish\` içindeki `tools\`, `data\` ve `logs\` korunur. `publish\` klasörü başka bir yere de taşınabilir; tek bir klasör olarak çalışır.

## Geliştirme

```powershell
dotnet build src/Omnia
```

`dotnet build` arayüzü de derler: `web/` → `web/dist` → çıktı klasöründe `wwwroot/`. Arayüz kaynağı değişmediyse npm adımı atlanır. Tamamen atlamak için `-p:SkipWebBuild=true` verin. Debug exe: `src/Omnia/bin/Debug/net10.0-windows/Omnia.exe`.

Arayüzü anlık yenilemeyle geliştirmek için backend 5791 portunda çalışırken şunu çalıştırın:

```powershell
cd web; npm run dev
```

`http://localhost:5173` açılır ve `/api` istekleri backend'e yönlenir.

### Komut satırı

| Seçenek | Ne yapar |
|---|---|
| `--no-browser` | Açılışta tarayıcıyı açmaz. |
| `--convert "<dosya>" --to <format>` | Sağ tık menüsünün kullandığı hızlı dönüştürme. Çıktı kaynak dosyanın yanına yazılır. |
| `--open "<dosya>"` | Dosyayı Dönüştür sayfasında açar ("Omnia'da aç…"). |
| `--set-password <şifre>` | Server modu şifresini ayarlar. Şifre hash'lenip `data/settings.json`'a yazılır. |

## Klasörler (exe'nin yanında)

| Klasör | İçerik |
|---|---|
| `tools/` | Omnia'nın indirdiği harici araçlar (yt-dlp, ffmpeg, qpdf, 7-Zip, Real-ESRGAN). Alt klasörler: `tessdata/` (OCR dil paketleri, ilk kullanımda iner) ve `whisper-models/` (Whisper modelleri). |
| `temp/` | İş başına geçici dosyalar. İş bitince ve her açılışta temizlenir. |
| `logs/` | Günlük log dosyaları (14 gün tutulur). |
| `data/` | Arayüzden kaydedilen ayarlar (`settings.json`), iş geçmişi (`jobs.json`) ve yüklenen `cookies.txt`. |
| `results/` | Sadece Server modunda: indirilmeyi bekleyen sonuçlar. Süresi dolunca silinir. |

Sonuçlar varsayılan olarak `%USERPROFILE%\Downloads\Omnia` klasörüne yazılır (Ayarlar → Çıktı klasörü).

## Harici araçlar

Araçlar sayfası her aracın durumunu gösterir.

- **Otomatik iner (SHA-256 doğrulanır):** yt-dlp, FFmpeg, qpdf, 7-Zip, Real-ESRGAN (görsel büyütme).
- **Siz kurarsınız:** Omnia resmi indirme sayfasını açar, kurulumdan sonra aracı kendisi bulur.
  - LibreOffice: Office belgeleri.
  - Ghostscript: PDF sıkıştırma, PDF/A, PDF→görsel, karartma.
  - Tesseract: OCR.
  - Calibre: e-kitap.
- **Gömülü:** Whisper (Whisper.net). Ekran kartı Vulkan destekliyorsa GPU'da, değilse işlemcide çalışır. Modeller Videodan yazıya sayfasından indirilir.

## Ayarlar

Kalıcı ayarların çoğu arayüzün **Ayarlar** sayfasından değişir ve `data/settings.json`'a yazılır:

- Çıktı klasörü
- Sağ tık menüsü
- Tarayıcı çerezleri ve `cookies.txt`
- Whisper modeli
- Çeviri sağlayıcısı
- Aynı anda çalışan iş sayısı

`appsettings.json` → `Omnia` bölümündeki değerler varsayılandır. `data/settings.json` bunları ezer. `Mode` sadece `appsettings.json`'dan okunur.

| Ayar | Varsayılan | Açıklama |
|---|---|---|
| `Mode` | `Local` | `Local`: 127.0.0.1, tarayıcı ve tray, şifre yok. `Server`: 0.0.0.0, şifreli, Windows Service olarak çalışabilir. |
| `Port` | `5791` | Local modda port doluysa boş bir port seçilir. |
| `OutputDir` | boş | Boşsa `%USERPROFILE%\Downloads\Omnia`. |
| `MaxConcurrentJobs` | `2` | Aynı anda çalışan iş sayısı. Değişiklik anında uygulanır. |
| `ProcessTimeoutMinutes` | `120` | Harici süreç zaman aşımı. |
| `Server.MaxUploadMb` | `2048` | Server modunda yükleme sınırı. |
| `Server.ResultRetentionMinutes` | `60` | Server modunda sonuçların silinme süresi. |

### Çeviri

Çeviri için bir sağlayıcı gerekir. Ayarlar → Çeviri bölümünde şunlardan biri girilir:

- **DeepL API anahtarı:** Ücretsiz plan anahtarları `:fx` ile biter.
- **LibreTranslate adresi ve isteğe bağlı API anahtarı:** Kendi bilgisayarınızda Docker ile de çalıştırabilirsiniz.

Sağlayıcı olmadan da iki şey çalışır:

- **Video → İngilizce:** Whisper'ın kendi çevirisi kullanılabilir.
- **Görsel çevirisinin OCR adımı:** Metin çıkarılır, sadece çevrilmez.

## Windows sağ tık menüsü

Ayarlar → **Sağ tık menüsü** anahtarıyla açılıp kapanır. Kayıt sadece mevcut kullanıcıya yazılır (`HKCU\Software\Classes\SystemFileAssociations\<.uzantı>\shell\Omnia`) ve yönetici izni gerekmez.

- Dosyaya sağ tıklayınca **Omnia ile dönüştür** alt menüsü çıkar. Hızlı dönüşümlerde çıktı kaynak dosyanın yanına yazılır ve bitince bildirim gelir. **Omnia'da aç…** dosyayı Dönüştür sayfasına götürür.
- Menü, Omnia her açıldığında **o an çalışan exe'nin yoluna** yeniden kaydedilir. Debug derlemesini çalıştırırsanız menü onu gösterir. `Omnia.lnk` ile publish exe'yi bir kez açmak menüyü geri düzeltir.
- Windows 11'de menü "Daha fazla seçenek göster" altındadır.
- Omnia'yı silecekseniz önce Ayarlar'dan menüyü kapatın.

## Server modu (Windows Service)

> Bu mod henüz gerçek bir kurulumda denenmedi.

Server modu başka cihazlardan tarayıcıyla erişim içindir. Bu modda tray, tarayıcı açma ve sağ tık menüsü yoktur, girişte şifre sorulur ve sonuçlar indirilerek alınır.

1. `publish\` klasörünü kalıcı bir yere kopyalayın (ör. `C:\Omnia`).
2. `C:\Omnia\appsettings.json` içinde `"Mode": "Server"` yapın.
3. Şifreyi ayarlayın, servisi kurun ve başlatın. Firewall'da portu açın. Bu adımlar yönetici PowerShell'de yapılır.

```powershell
C:\Omnia\Omnia.exe --set-password "güçlü-bir-şifre"
```

```powershell
sc.exe create Omnia binPath= "C:\Omnia\Omnia.exe" start= auto DisplayName= "Omnia Local"
```

```powershell
sc.exe start Omnia
```

```powershell
New-NetFirewallRule -DisplayName "Omnia" -Direction Inbound -Protocol TCP -LocalPort 5791 -Action Allow -Profile Private
```

Ardından aynı ağdaki bir cihazdan `http://<bilgisayar-ip>:5791` adresine gidin.

- `-Profile Private`: Kural sadece ev ve iş ağı gibi özel ağlarda geçerli olur. Bağlantı HTTP'dir; internete açmak isterseniz önüne HTTPS sağlayan bir ters vekil (ör. Caddy) koyun.
- Servis `LocalSystem` hesabıyla çalışır. Tarayıcı çerezleri (`CookiesBrowser`) bu hesapta bulunmaz; gerekirse `cookies.txt` yükleyin.

Servisi kaldırmak için:

```powershell
sc.exe stop Omnia
```

```powershell
sc.exe delete Omnia
```

```powershell
Remove-NetFirewallRule -DisplayName "Omnia"
```

## Sorumlu kullanım

Yalnızca size ait olan veya indirme hakkınız bulunan içerikleri indirin. Telif haklarına ve kullandığınız sitelerin koşullarına uymak kullanıcının sorumluluğundadır.

## Lisans

Kod [MIT lisansı](LICENSE) ile dağıtılır. Omnia'nın kullandığı harici araçlar (yt-dlp, FFmpeg, qpdf, 7-Zip, Ghostscript, Tesseract, LibreOffice, Calibre, Real-ESRGAN) bu depoda yer almaz; her biri kendi lisansına tabidir.
