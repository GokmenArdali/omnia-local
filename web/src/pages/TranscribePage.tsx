import { useEffect, useState } from 'react'
import { Captions, Download, X } from 'lucide-react'
import { api, errorOf, fetchJobText, formatSize, type JobInfo, type Problem, type UploadInfo } from '../api'
import { DropZone } from '../components/DropZone'
import { ProblemNotice } from '../components/Problem'
import { CopyButton } from '../components/CopyButton'
import { JobItem } from '../components/JobItem'
import { useOmnia } from '../store'

export interface ModelInfo { name: string; size: string; installed: boolean }
export interface TranscribeMeta { current: string; models: ModelInfo[]; languages: { code: string; name: string }[] }

const modelHints: Record<string, string> = {
  tiny: 'en hızlı, en zayıf',
  base: 'hızlı',
  small: 'dengeli, önerilen',
  medium: 'daha doğru, yavaş',
  'large-v3-turbo': 'en doğru',
}

export function useTranscribeMeta() {
  const [meta, setMeta] = useState<TranscribeMeta | null>(null)
  const reload = () => api<TranscribeMeta>('/api/transcribe/models').then(setMeta, () => {})
  useEffect(() => { reload() }, [])
  return { meta, reload }
}

/** Kaynak seçimi: dosya veya link. Transkript ve video çevirisi sayfalarında ortak. */
export function MediaSource({ upload, setUpload, url, setUrl, onError }: {
  upload: UploadInfo | null; setUpload: (u: UploadInfo | null) => void; url: string; setUrl: (u: string) => void; onError: (p: Problem) => void
}) {
  if (upload) {
    return (
      <div className="card file-row">
        <div className="file-row-main">
          <span className="file-name">{upload.name}</span>
          <span className="file-note">{upload.formatLabel} · {formatSize(upload.size)}</span>
        </div>
        <button className="icon-btn" aria-label="Dosyayı kaldır" onClick={() => setUpload(null)}><X size={16} /></button>
      </div>
    )
  }
  return (
    <div className="field">
      <DropZone multiple={false} onError={onError} accept="video/*,audio/*"
        onUploaded={([f]) => {
          if (f.category !== 'video' && f.category !== 'audio') onError({ message: `${f.name} bir video veya ses dosyası değil.` })
          else { setUpload(f); setUrl('') }
        }} />
      <span className="field-hint" style={{ textAlign: 'center' }}>veya</span>
      <input type="text" value={url} placeholder="Video linki (YouTube, Instagram, X…)" onChange={(e) => setUrl(e.target.value)} />
    </div>
  )
}

export function ModelSelect({ meta, value, onChange, onDownloaded }: {
  meta: TranscribeMeta; value: string; onChange: (m: string) => void; onDownloaded: () => void
}) {
  const { jobs } = useOmnia()
  const [jobId, setJobId] = useState<string | null>(null)
  const job = jobs.find((j) => j.id === jobId)
  const selected = meta.models.find((m) => m.name === value)

  useEffect(() => { if (job?.status === 'completed') { setJobId(null); onDownloaded() } }, [job?.status])

  return (
    <label className="field">
      <span className="field-hint">Model</span>
      <div className="row">
        <select className="select" value={value} onChange={(e) => onChange(e.target.value)}>
          {meta.models.map((m) => (
            <option key={m.name} value={m.name}>{m.name} ({modelHints[m.name] ?? ''}, {m.size}){m.installed ? '' : ' · indirilecek'}</option>
          ))}
        </select>
        {selected && !selected.installed && !job && (
          <button type="button" className="btn btn-sm" onClick={async () => setJobId((await api<{ jobId: string }>(`/api/transcribe/models/${value}`, 'POST')).jobId)}>
            <Download size={14} /> Şimdi indir
          </button>
        )}
        {job && job.status === 'running' && <span className="muted">İndiriliyor %{Math.floor(job.progress ?? 0)}</span>}
      </div>
    </label>
  )
}

export function TranscribePage() {
  const { meta, reload } = useTranscribeMeta()
  const [upload, setUpload] = useState<UploadInfo | null>(null)
  const [url, setUrl] = useState('')
  const [language, setLanguage] = useState('auto')
  const [model, setModel] = useState('')
  const [translate, setTranslate] = useState(false)
  const [burn, setBurn] = useState(false)
  const [problem, setProblem] = useState<Problem>(null)
  const [busy, setBusy] = useState(false)
  const [jobIds, setJobIds] = useState<string[]>([])

  useEffect(() => { if (meta && !model) setModel(meta.current) }, [meta])

  const start = async () => {
    setBusy(true)
    setProblem(null)
    try {
      const { jobIds: ids } = await api<{ jobIds: string[] }>('/api/transcribe', 'POST', {
        uploadId: upload?.id ?? null, url: upload ? null : url.trim(), language: language === 'auto' ? null : language, model, translate, burn,
      })
      setJobIds((p) => [...ids, ...p])
      setUpload(null)
      setUrl('')
    } catch (e) {
      setProblem(errorOf(e, 'Transkript başlatılamadı.'))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <h1>Videodan yazıya</h1>
          <p>Whisper ile konuşmayı yazıya dökün: düz metin, zaman damgalı metin, .srt ve .vtt altyazı. Her şey bu bilgisayarda çalışır.</p>
        </div>
      </header>

      <section className="section">
        <MediaSource upload={upload} setUpload={setUpload} url={url} setUrl={setUrl} onError={setProblem} />
      </section>

      {meta && (
        <section className="card form-section section">
          <div className="options-grid">
            <label className="field">
              <span className="field-hint">Konuşma dili</span>
              <select className="select" value={language} onChange={(e) => setLanguage(e.target.value)}>
                <option value="auto">Otomatik tespit</option>
                {meta.languages.map((l) => <option key={l.code} value={l.code}>{l.name}</option>)}
              </select>
            </label>
            <ModelSelect meta={meta} value={model} onChange={setModel} onDownloaded={reload} />
          </div>
          <div className="checks">
            <label className="check"><input type="checkbox" checked={translate} onChange={(e) => setTranslate(e.target.checked)} /> İngilizceye çevir (Whisper)</label>
            <label className="check"><input type="checkbox" checked={burn} onChange={(e) => setBurn(e.target.checked)} /> Altyazıyı videoya göm</label>
          </div>
          <span className="field-hint">Dil seçmek tespitten daha doğrudur. Ekran kartı (Vulkan) varsa otomatik kullanılır; yoksa işlemcide çalışır ve daha yavaştır.</span>
          <ProblemNotice problem={problem} />
          <div className="form-footer">
            <button className="btn btn-primary" onClick={start} disabled={busy || !model || (!upload && !url.trim())}>
              <Captions size={16} /> Yazıya dök
            </button>
          </div>
        </section>
      )}

      {jobIds.map((id) => <TranscriptResult key={id} jobId={id} />)}
    </div>
  )
}

/** Tamamlanan transkriptin düz metnini gösterir; tüm dosyalar iş kartında. */
export function TranscriptResult({ jobId }: { jobId: string }) {
  const { jobs } = useOmnia()
  const job = jobs.find((j) => j.id === jobId)
  const [text, setText] = useState<string | null>(null)

  useEffect(() => {
    if (job?.status !== 'completed' || text !== null) return
    const index = plainTextIndex(job)
    if (index >= 0) fetchJobText(job.id, index).then(setText, () => setText(''))
  }, [job?.status])

  if (!job) return null
  return (
    <section className="section">
      <div className="card">
        <JobItem job={job} />
        {text !== null && (
          <div className="form-section" style={{ paddingTop: 0 }}>
            <div className="row"><span className="grow field-hint">Önizleme</span><CopyButton text={text} /></div>
            <textarea className="result-text" readOnly value={text} aria-label="Transkript" />
          </div>
        )}
      </div>
    </section>
  )
}

/** Çıktılar arasından düz metin (.txt, zaman damgasız) dosyası. */
function plainTextIndex(job: JobInfo) {
  return job.files.findIndex((f) => f.name.endsWith('.txt') && !f.name.includes('zaman damgalı'))
}
