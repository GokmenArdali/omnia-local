import { useCallback, useEffect, useRef, useState } from 'react'
import { Download, ExternalLink, RefreshCw } from 'lucide-react'
import { api, ApiError, type ToolStatus } from '../api'
import { ProgressBar } from '../components/JobItem'
import { useOmnia } from '../store'

export function ToolsPage({ onChange }: { onChange: (tools: ToolStatus[]) => void }) {
  const { jobs } = useOmnia()
  const [tools, setTools] = useState<ToolStatus[] | null>(null)
  const [scanning, setScanning] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [installing, setInstalling] = useState<Record<string, string>>({}) // araç → iş id

  const load = useCallback(async (refresh = false) => {
    setError(null)
    if (refresh) setScanning(true)
    try {
      const list = refresh ? await api<ToolStatus[]>('/api/tools/refresh', 'POST') : await api<ToolStatus[]>('/api/tools')
      setTools(list)
      onChange(list)
      setInstalling(Object.fromEntries(list.filter((t) => t.installJobId).map((t) => [t.id, t.installJobId!])))
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Araçlar okunamadı.')
    } finally {
      setScanning(false)
    }
  }, [onChange])

  useEffect(() => {
    load()
  }, [load])

  // Bir kurulum işi bitince listeyi tazele.
  const finishedInstalls = jobs.filter((j) => j.type === 'tool-install' && j.status !== 'running' && j.status !== 'queued')
  const seen = useRef(new Set<string>())
  useEffect(() => {
    const ids = Object.values(installing)
    const done = finishedInstalls.filter((j) => ids.includes(j.id) && !seen.current.has(j.id))
    if (done.length === 0) return
    done.forEach((j) => seen.current.add(j.id))
    load()
  }, [finishedInstalls, installing, load])

  const install = async (tool: ToolStatus) => {
    setError(null)
    try {
      const { jobId } = await api<{ jobId: string }>(`/api/tools/${tool.id}/install`, 'POST')
      setInstalling((prev) => ({ ...prev, [tool.id]: jobId }))
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'İndirme başlatılamadı.')
    }
  }

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <h1>Araçlar</h1>
          <p>Omnia'nın kullandığı harici programlar. Eksik olanlar buradan indirilebilir veya kurulum sayfası açılabilir.</p>
        </div>
        <div className="page-actions">
          <button className="btn" onClick={() => load(true)} disabled={scanning}>
            <RefreshCw size={16} className={scanning ? 'spin' : ''} /> Yeniden tara
          </button>
        </div>
      </header>

      {error && <div className="notice notice-error">{error}</div>}

      {!tools ? (
        <p className="empty">Araçlar taranıyor…</p>
      ) : (
        <div className="card list">
          {tools.map((tool) => {
            const job = jobs.find((j) => j.id === installing[tool.id])
            const busy = job && (job.status === 'queued' || job.status === 'running')
            const failed = job?.status === 'failed' ? job : null
            return (
              <div className="tool" key={tool.id}>
                <span className={`dot ${tool.installed ? 'dot-ok' : tool.required ? 'dot-err' : 'dot-off'}`} aria-hidden />
                <div className="tool-main">
                  <div className="tool-title">
                    <strong>{tool.name}</strong>
                    <span className={`chip ${tool.required ? 'chip-strong' : ''}`}>{tool.requirement}</span>
                  </div>
                  <div className="tool-purpose">{tool.purpose}</div>
                  {tool.installed ? (
                    <div className="tool-path" title={tool.path ?? ''}>
                      {tool.version ? `Sürüm ${tool.version} · ` : ''}
                      {tool.bundled ? 'Omnia klasöründe' : tool.path}
                    </div>
                  ) : (
                    tool.note && <div className="tool-note">{tool.note}</div>
                  )}
                  {busy && (
                    <div className="tool-progress">
                      <ProgressBar value={job.progress} />
                      <span>{job.message ?? 'Sırada bekliyor'}</span>
                    </div>
                  )}
                  {failed && (
                    <div className="job-error">
                      <span>{failed.error}</span>
                      {failed.errorDetail && (
                        <details>
                          <summary>Detay</summary>
                          <pre>{failed.errorDetail}</pre>
                        </details>
                      )}
                    </div>
                  )}
                </div>
                <div className="tool-action">
                  {tool.installMode === 'auto' && (
                    <button className={`btn ${tool.installed ? '' : 'btn-primary'}`} disabled={busy} onClick={() => install(tool)}>
                      <Download size={16} /> {tool.installed ? 'Güncelle' : 'İndir'}
                    </button>
                  )}
                  {tool.installMode === 'manual' && !tool.installed && tool.homeUrl && (
                    <a className="btn" href={tool.homeUrl} target="_blank" rel="noreferrer">
                      <ExternalLink size={16} /> İndirme sayfası
                    </a>
                  )}
                  {tool.installed ? (
                    <span className="status-text ok">Hazır</span>
                  ) : tool.installMode === 'later' ? (
                    <span className="status-text">Faz 5'te</span>
                  ) : null}
                </div>
              </div>
            )
          })}
        </div>
      )}
    </div>
  )
}
