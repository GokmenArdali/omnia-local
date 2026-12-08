# Omnia Local

Kendi bilgisayarında çalışan, tüm işlemleri yerelde yapan kişisel araç kutusu: video indirme, dosya dönüştürme, PDF araçları, videodan yazıya, OCR ve çeviri.

Spesifikasyon ve alınan kararlar: [docs/SPEC.md](docs/SPEC.md)

**Durum:** Faz 1 (iskelet) tamamlandı. Modül sayfaları sonraki fazlarda dolacak.

## Gereksinimler (geliştirme)

- .NET 10 SDK
- Node.js 20+ (npm)

## Çalıştırma

```powershell
dotnet build src/Omnia
```

`dotnet build` arayüzü de derler (`web/` → `web/dist` → çıktı klasöründe `wwwroot/`). Arayüz kaynağı değişmediyse npm adımı atlanır; tamamen atlamak için `-p:SkipWebBuild=true` verin.

Ardından `src/Omnia/bin/Debug/net10.0-windows/Omnia.exe` çift tıklanır: konsol açılmaz, tray'de ikon belirir, varsayılan tarayıcıda Omnia açılır.

Komut satırı seçenekleri:

| Seçenek | Ne yapar |
|---|---|
| `--no-browser` | Açılışta tarayıcıyı açmaz (ör. Windows ile otomatik başlatma). |
| `--set-password <şifre>` | Server modu şifresini ayarlar (hash'lenip `data/settings.json`'a yazılır). |

### Arayüz geliştirme (anlık yenileme)

Backend 5791 portunda çalışırken:

```powershell
cd web; npm run dev
```

`http://localhost:5173` açılır, `/api` istekleri backend'e yönlenir.

## Klasörler (exe'nin yanında)

| Klasör | İçerik |
|---|---|
| `tools/` | Omnia'nın indirdiği harici araçlar (yt-dlp, ffmpeg, qpdf, 7-Zip) |
| `temp/` | İş başına geçici dosyalar; iş bitince ve her açılışta temizlenir |
| `logs/` | Günlük log dosyaları (14 gün tutulur) |
| `data/` | Arayüzden kaydedilen ayarlar (`settings.json`) ve iş geçmişi (`jobs.json`) |
| `results/` | Sadece Server modu: indirilmeyi bekleyen sonuçlar (süresi dolunca silinir) |

## Ayarlar

`appsettings.json` → `Omnia` bölümü. Arayüzden değiştirilenler `data/settings.json`'a yazılır ve onu ezer. `Mode` sadece `appsettings.json`'dan okunur.

| Ayar | Varsayılan | Açıklama |
|---|---|---|
| `Mode` | `Local` | `Local`: 127.0.0.1, tarayıcı + tray, şifre yok. `Server`: 0.0.0.0, şifreli, Windows Service olarak çalışabilir. |
| `Port` | `5791` | Local modda doluysa boş port seçilir. |
| `OutputDir` | boş | Boşsa `%USERPROFILE%\Downloads\Omnia`. |
| `MaxConcurrentJobs` | `2` | Aynı anda çalışan iş sayısı (anında uygulanır). |
| `ProcessTimeoutMinutes` | `120` | Harici süreç zaman aşımı. |
| `Server.MaxUploadMb` | `2048` | Server modunda yükleme sınırı. |
| `Server.ResultRetentionMinutes` | `60` | Server modunda sonuçların silinme süresi. |

## Server modu (Windows Service)

> Ayrıntılı kurulum ve publish adımları Faz 7'de tamamlanacak. Özet:

```powershell
# appsettings.json içinde "Mode": "Server" yapın, sonra:
.\Omnia.exe --set-password "güçlü-bir-şifre"
sc.exe create Omnia binPath= "C:\Omnia\Omnia.exe" start= auto
sc.exe start Omnia
New-NetFirewallRule -DisplayName "Omnia" -Direction Inbound -Protocol TCP -LocalPort 5791 -Action Allow
```
