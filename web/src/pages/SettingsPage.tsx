import { useEffect, useRef, useState, type FormEvent } from 'react'
import { FolderOpen, Trash2, Upload } from 'lucide-react'
import { api, ApiError, type Settings } from '../api'
import { ThemeSwitch } from '../components/ThemeSwitch'

const browsers: [string, string][] = [
  ['', 'Kullanma'], ['edge', 'Microsoft Edge'], ['chrome', 'Google Chrome'], ['firefox', 'Firefox'],
  ['brave', 'Brave'], ['opera', 'Opera'], ['vivaldi', 'Vivaldi'], ['chromium', 'Chromium'],
]

const whisperModels: [string, string][] = [
  ['tiny', 'tiny: en hızlı, en zayıf (75 MB)'],
  ['base', 'base: hızlı (142 MB)'],
  ['small', 'small: dengeli, önerilen (466 MB)'],
  ['medium', 'medium: daha doğru, yavaş (514 MB)'],
  ['large-v3-turbo', 'large-v3-turbo: en doğru (547 MB)'],
]

interface Form {
  outputDir: string
  maxConcurrentJobs: number
  processTimeoutMinutes: number
  port: number
  cookiesBrowser: string
  whisperModel: string
  contextMenu: boolean
  translationProvider: string
  libreTranslateUrl: string
  deepLApiKey: string
  libreTranslateApiKey: string
}

export function SettingsPage() {
  const [settings, setSettings] = useState<Settings | null>(null)
  const [form, setForm] = useState<Form | null>(null)
  const [status, setStatus] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null)
  const [saving, setSaving] = useState(false)
  const cookieInput = useRef<HTMLInputElement>(null)

  const fill = (s: Settings) => {
    setSettings(s)
    setForm({
      outputDir: s.outputDir, maxConcurrentJobs: s.maxConcurrentJobs, processTimeoutMinutes: s.processTimeoutMinutes,
      port: s.port, cookiesBrowser: s.cookiesBrowser, whisperModel: s.whisperModel, contextMenu: s.contextMenu,
      translationProvider: s.translationProvider, libreTranslateUrl: s.libreTranslateUrl, deepLApiKey: '', libreTranslateApiKey: '',
    })
  }

  const reload = () => api<Settings>('/api/settings').then(fill, () => setStatus({ kind: 'error', text: 'Ayarlar okunamadı.' }))
  useEffect(() => { reload() }, [])

  const fail = (err: unknown, fallback: string) => setStatus({ kind: 'error', text: err instanceof ApiError ? err.message : fallback })

  const save = async (e: FormEvent) => {
    e.preventDefault()
    if (!form) return
    setSaving(true)
    setStatus(null)
    try {
      // Anahtar alanları boşsa gönderilmez (mevcut anahtar korunur).
      const { deepLApiKey, libreTranslateApiKey, ...rest } = form
      fill(await api<Settings>('/api/settings', 'PUT', {
        ...rest,
        ...(deepLApiKey ? { deepLApiKey } : {}),
        ...(libreTranslateApiKey ? { libreTranslateApiKey } : {}),
      }))
      setStatus({ kind: 'ok', text: 'Ayarlar kaydedildi.' })
    } catch (err) {
      fail(err, 'Kaydedilemedi.')
    } finally {
      setSaving(false)
    }
  }

  const clearKey = async (key: 'deepLApiKey' | 'libreTranslateApiKey') => {
    try {
      fill(await api<Settings>('/api/settings', 'PUT', { [key]: '' }))
      setStatus({ kind: 'ok', text: 'Anahtar silindi.' })
    } catch (err) {
      fail(err, 'Silinemedi.')
    }
  }

  const uploadCookies = async (file: File) => {
    const data = new FormData()
    data.append('file', file)
    const res = await fetch('/api/download/cookies', { method: 'POST', headers: { 'X-Omnia': '1' }, body: data })
    if (res.ok) {
      setStatus({ kind: 'ok', text: 'cookies.txt kaydedildi.' })
      reload()
    } else {
      const body = await res.json().catch(() => ({}))
      setStatus({ kind: 'error', text: body.error ?? 'Yüklenemedi.' })
    }
  }

  const deleteCookies = async () => {
    try {
      await api('/api/download/cookies', 'DELETE')
      reload()
    } catch (err) {
      fail(err, 'Silinemedi.')
    }
  }

  if (!settings || !form) return <div className="page"><p className="empty">{status?.text ?? 'Yükleniyor…'}</p></div>

  const local = settings.mode === 'local'
  const portChanged = form.port !== settings.activePort
  const set = (patch: Partial<Form>) => setForm({ ...form, ...patch })

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <h1>Ayarlar</h1>
          <p>Değişiklikler kaydedildiği anda geçerli olur; port değişikliği yeniden başlatınca uygulanır.</p>
        </div>
      </header>

      <form className="settings" onSubmit={save}>
        {local && (
          <section className="card form-section">
            <h2>Çıktı</h2>
            <label className="field">
              <span className="field-label">Çıktı klasörü</span>
              <div className="field-row">
                <input type="text" value={form.outputDir} placeholder={settings.resolvedOutputDir}
                  onChange={(e) => set({ outputDir: e.target.value })} />
                <button type="button" className="btn" onClick={() => api('/api/system/open-output', 'POST')}>
                  <FolderOpen size={16} /> Aç
                </button>
              </div>
              <span className="field-hint">Boş bırakılırsa varsayılan klasör kullanılır: {settings.resolvedOutputDir}</span>
            </label>
            <label className="check">
              <input type="checkbox" checked={form.contextMenu} onChange={(e) => set({ contextMenu: e.target.checked })} />
              Dosyalara sağ tıklayınca "Omnia ile dönüştür" menüsünü göster
            </label>
            <span className="field-hint" style={{ marginTop: -10 }}>
              Sadece bu Windows kullanıcısı için eklenir, yönetici izni gerekmez. Windows 11'de "Daha fazla seçenek göster" altında görünür.
              Sağ tıkla yapılan dönüştürmelerin çıktısı, kaynak dosyanın yanına yazılır.
            </span>
          </section>
        )}

        <section className="card form-section">
          <h2>İndirme</h2>
          <label className="field">
            <span className="field-label">Tarayıcı çerezleri</span>
            <select className="select" value={form.cookiesBrowser} onChange={(e) => set({ cookiesBrowser: e.target.value })}>
              {browsers.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
            </select>
            <span className="field-hint">
              Instagram, özel veya yaş sınırlı videolar gibi giriş isteyen içerikler için. Chrome ve Edge açıkken çerezleri kilitleyebilir;
              sorun olursa tarayıcıyı kapatın veya aşağıdan cookies.txt yükleyin.
            </span>
          </label>
          <div className="field">
            <span className="field-label">cookies.txt</span>
            <div className="row">
              {settings.cookiesFile
                ? <><span className="chip chip-ok">Yüklü</span>
                  <button type="button" className="btn btn-sm" onClick={deleteCookies}><Trash2 size={14} /> Sil</button></>
                : <span className="muted">Yüklü değil</span>}
              <button type="button" className="btn btn-sm" onClick={() => cookieInput.current?.click()}><Upload size={14} /> Yükle</button>
              <input ref={cookieInput} type="file" accept=".txt" hidden
                onChange={(e) => { const f = e.target.files?.[0]; if (f) uploadCookies(f); e.target.value = '' }} />
            </div>
            <span className="field-hint">Netscape biçiminde dışa aktarılmış çerez dosyası. Varsa tarayıcı seçeneğinden önce kullanılır.</span>
          </div>
        </section>

        <section className="card form-section">
          <h2>Transkript</h2>
          <label className="field">
            <span className="field-label">Varsayılan Whisper modeli</span>
            <select className="select" value={form.whisperModel} onChange={(e) => set({ whisperModel: e.target.value })}>
              {whisperModels.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
            </select>
            <span className="field-hint">Model ilk kullanımda indirilir. Ekran kartı (Vulkan) varsa otomatik kullanılır, yoksa işlemci.</span>
          </label>
        </section>

        <section className="card form-section">
          <h2>Çeviri</h2>
          <label className="field">
            <span className="field-label">Sağlayıcı</span>
            <div className="segmented" style={{ alignSelf: 'flex-start' }}>
              <button type="button" className={form.translationProvider === 'deepl' ? 'active' : ''} onClick={() => set({ translationProvider: 'deepl' })}>DeepL</button>
              <button type="button" className={form.translationProvider === 'libretranslate' ? 'active' : ''} onClick={() => set({ translationProvider: 'libretranslate' })}>LibreTranslate</button>
            </div>
          </label>
          {form.translationProvider === 'deepl' ? (
            <label className="field">
              <span className="field-label">DeepL API anahtarı</span>
              <div className="field-row">
                <input type="password" value={form.deepLApiKey} autoComplete="off"
                  placeholder={settings.deepLApiKeySet ? '•••••••• (kayıtlı, değiştirmek için yazın)' : 'Anahtar yok'}
                  onChange={(e) => set({ deepLApiKey: e.target.value })} />
                {settings.deepLApiKeySet && <button type="button" className="btn" onClick={() => clearKey('deepLApiKey')}>Sil</button>}
              </div>
              <span className="field-hint">
                Ücretsiz anahtar (sonu ":fx") ayda 500.000 karakter çevirir: <a href="https://www.deepl.com/pro-api" target="_blank" rel="noreferrer">deepl.com/pro-api</a>.
                Anahtar sadece bu bilgisayarda saklanır.
              </span>
            </label>
          ) : (
            <>
              <label className="field">
                <span className="field-label">LibreTranslate adresi</span>
                <input type="text" value={form.libreTranslateUrl} placeholder="http://localhost:5000"
                  onChange={(e) => set({ libreTranslateUrl: e.target.value })} />
                <span className="field-hint">Kendi bilgisayarınızda çalışan LibreTranslate (ör. Docker ile) için. Metin dışarı çıkmaz.</span>
              </label>
              <label className="field">
                <span className="field-label">LibreTranslate API anahtarı (isteğe bağlı)</span>
                <div className="field-row">
                  <input type="password" value={form.libreTranslateApiKey} autoComplete="off"
                    placeholder={settings.libreTranslateApiKeySet ? '•••••••• (kayıtlı)' : 'Gerekmiyorsa boş bırakın'}
                    onChange={(e) => set({ libreTranslateApiKey: e.target.value })} />
                  {settings.libreTranslateApiKeySet && <button type="button" className="btn" onClick={() => clearKey('libreTranslateApiKey')}>Sil</button>}
                </div>
              </label>
            </>
          )}
        </section>

        <section className="card form-section">
          <h2>İşler</h2>
          <label className="field">
            <span className="field-label">Aynı anda çalışacak iş sayısı</span>
            <input type="number" min={1} max={8} value={form.maxConcurrentJobs}
              onChange={(e) => set({ maxConcurrentJobs: Number(e.target.value) })} />
            <span className="field-hint">Fazlası kuyrukta bekler. Video işleri için 2 önerilir.</span>
          </label>
          <label className="field">
            <span className="field-label">Süreç zaman aşımı (dakika)</span>
            <input type="number" min={1} max={1440} value={form.processTimeoutMinutes}
              onChange={(e) => set({ processTimeoutMinutes: Number(e.target.value) })} />
            <span className="field-hint">Bu süreyi aşan harici işlem (ffmpeg vb.) durdurulur.</span>
          </label>
        </section>

        <section className="card form-section">
          <h2>Bağlantı</h2>
          <label className="field">
            <span className="field-label">Port</span>
            <input type="number" min={1024} max={65535} value={form.port}
              onChange={(e) => set({ port: Number(e.target.value) })} />
            <span className="field-hint">
              Şu an kullanılan port: {settings.activePort}. {local && 'Port doluysa Omnia boş bir port seçer.'}
              {portChanged && ' Yeni port, Omnia yeniden başlatılınca geçerli olur.'}
            </span>
          </label>
          <div className="field">
            <span className="field-label">Çalışma modu</span>
            <span className="field-value">{local ? 'Yerel (bu bilgisayar)' : 'Sunucu (ağ üzerinden, şifreli)'}</span>
            <span className="field-hint">appsettings.json içindeki "Mode" ile değiştirilir.</span>
          </div>
        </section>

        <section className="card form-section">
          <h2>Görünüm</h2>
          <div className="field">
            <span className="field-label">Tema</span>
            <ThemeSwitch />
          </div>
        </section>

        <div className="form-footer">
          <span className="muted">Omnia {settings.version}</span>
          {status && <span className={status.kind === 'ok' ? 'status-text ok' : 'status-text err'}>{status.text}</span>}
          <button type="submit" className="btn btn-primary" disabled={saving}>Kaydet</button>
        </div>
      </form>
    </div>
  )
}
