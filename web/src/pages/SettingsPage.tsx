import { useEffect, useState, type FormEvent } from 'react'
import { FolderOpen } from 'lucide-react'
import { api, ApiError, type Settings } from '../api'
import { ThemeSwitch } from '../components/ThemeSwitch'

export function SettingsPage() {
  const [settings, setSettings] = useState<Settings | null>(null)
  const [form, setForm] = useState({ outputDir: '', maxConcurrentJobs: 2, processTimeoutMinutes: 120, port: 5791 })
  const [status, setStatus] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null)
  const [saving, setSaving] = useState(false)

  const fill = (s: Settings) => {
    setSettings(s)
    setForm({ outputDir: s.outputDir, maxConcurrentJobs: s.maxConcurrentJobs, processTimeoutMinutes: s.processTimeoutMinutes, port: s.port })
  }

  useEffect(() => {
    api<Settings>('/api/settings').then(fill, () => setStatus({ kind: 'error', text: 'Ayarlar okunamadı.' }))
  }, [])

  const save = async (e: FormEvent) => {
    e.preventDefault()
    setSaving(true)
    setStatus(null)
    try {
      fill(await api<Settings>('/api/settings', 'PUT', form))
      setStatus({ kind: 'ok', text: 'Ayarlar kaydedildi.' })
    } catch (err) {
      setStatus({ kind: 'error', text: err instanceof ApiError ? err.message : 'Kaydedilemedi.' })
    } finally {
      setSaving(false)
    }
  }

  if (!settings) return <div className="page"><p className="empty">{status?.text ?? 'Yükleniyor…'}</p></div>

  const local = settings.mode === 'local'
  const portChanged = form.port !== settings.activePort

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
                  onChange={(e) => setForm({ ...form, outputDir: e.target.value })} />
                <button type="button" className="btn" onClick={() => api('/api/system/open-output', 'POST')}>
                  <FolderOpen size={16} /> Aç
                </button>
              </div>
              <span className="field-hint">Boş bırakılırsa varsayılan klasör kullanılır: {settings.resolvedOutputDir}</span>
            </label>
          </section>
        )}

        <section className="card form-section">
          <h2>İşler</h2>
          <label className="field">
            <span className="field-label">Aynı anda çalışacak iş sayısı</span>
            <input type="number" min={1} max={8} value={form.maxConcurrentJobs}
              onChange={(e) => setForm({ ...form, maxConcurrentJobs: Number(e.target.value) })} />
            <span className="field-hint">Fazlası kuyrukta bekler. Video işleri için 2 önerilir.</span>
          </label>
          <label className="field">
            <span className="field-label">Süreç zaman aşımı (dakika)</span>
            <input type="number" min={1} max={1440} value={form.processTimeoutMinutes}
              onChange={(e) => setForm({ ...form, processTimeoutMinutes: Number(e.target.value) })} />
            <span className="field-hint">Bu süreyi aşan harici işlem (ffmpeg vb.) durdurulur.</span>
          </label>
        </section>

        <section className="card form-section">
          <h2>Bağlantı</h2>
          <label className="field">
            <span className="field-label">Port</span>
            <input type="number" min={1024} max={65535} value={form.port}
              onChange={(e) => setForm({ ...form, port: Number(e.target.value) })} />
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
