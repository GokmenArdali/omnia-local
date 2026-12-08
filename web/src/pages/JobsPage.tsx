import { useState } from 'react'
import { FlaskConical, Trash2 } from 'lucide-react'
import { api, ApiError } from '../api'
import { JobItem } from '../components/JobItem'
import { isActive, useOmnia } from '../store'

export function JobsPage() {
  const { jobs, connected } = useOmnia()
  const [error, setError] = useState<string | null>(null)
  const active = jobs.filter(isActive)
  const finished = jobs.filter((j) => !isActive(j))

  const call = async (path: string) => {
    setError(null)
    try {
      await api(path, 'POST')
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'İşlem yapılamadı.')
    }
  }

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <h1>İşler</h1>
          <p>İndirme, dönüştürme ve kurulum işleri burada sıraya girer.</p>
        </div>
        <div className="page-actions">
          <button className="btn" onClick={() => call('/api/jobs/test')} title="Kuyruğu ve iptali denemek için 10 saniyelik bir iş">
            <FlaskConical size={16} /> Test işi
          </button>
          <button className="btn" disabled={finished.length === 0} onClick={() => call('/api/jobs/clear')}>
            <Trash2 size={16} /> Bitenleri temizle
          </button>
        </div>
      </header>

      {!connected && <div className="notice notice-warn">Bağlantı koptu, yeniden bağlanılıyor…</div>}
      {error && <div className="notice notice-error">{error}</div>}

      <section className="section">
        <h2>Aktif <span className="count">{active.length}</span></h2>
        {active.length === 0 ? (
          <p className="empty">Şu anda çalışan iş yok.</p>
        ) : (
          <div className="card list">{active.map((j) => <JobItem key={j.id} job={j} />)}</div>
        )}
      </section>

      <section className="section">
        <h2>Geçmiş <span className="count">{finished.length}</span></h2>
        {finished.length === 0 ? (
          <p className="empty">Biten iş yok.</p>
        ) : (
          <div className="card list">{finished.map((j) => <JobItem key={j.id} job={j} />)}</div>
        )}
      </section>
    </div>
  )
}
