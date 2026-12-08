import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { ArrowRight, Captions, Languages } from 'lucide-react'
import { api, errorOf, fetchJobText, type Problem, type UploadInfo } from '../api'
import { ImageInput } from '../components/ImageInput'
import { ProblemNotice } from '../components/Problem'
import { CopyButton } from '../components/CopyButton'
import { JobItem } from '../components/JobItem'
import { useOmnia } from '../store'
import { MediaSource, ModelSelect, TranscriptResult, useTranscribeMeta } from './TranscribePage'

const languages: [string, string][] = [
  ['tr', 'Türkçe'], ['en', 'İngilizce'], ['ru', 'Rusça'], ['uk', 'Ukraynaca'], ['pl', 'Lehçe'],
  ['de', 'Almanca'], ['fr', 'Fransızca'], ['es', 'İspanyolca'], ['ar', 'Arapça'],
]

// Çeviri dil kodu → Tesseract dil paketi.
const ocrLang: Record<string, string> = { tr: 'tur', en: 'eng', ru: 'rus', uk: 'ukr', pl: 'pol', de: 'deu', fr: 'fra', es: 'spa', ar: 'ara' }

interface Status { available: boolean; provider: string | null; reason: string | null }

export function TranslatePage() {
  const [tab, setTab] = useState<'text' | 'video'>('text')
  const [status, setStatus] = useState<Status | null>(null)
  const [source, setSource] = useState('auto')
  const [target, setTarget] = useState('tr')

  useEffect(() => { api<Status>('/api/translate/status').then(setStatus, () => {}) }, [])

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <h1>Çeviri</h1>
          <p>Görseldeki yazıyı veya videodaki konuşmayı çevirin. {status?.provider ? `Sağlayıcı: ${status.provider}.` : ''}</p>
        </div>
      </header>

      {status && !status.available && (
        <div className="notice notice-warn">
          {status.reason} <Link to="/settings">Ayarlar'a git</Link>
          {tab === 'video' && ' · Hedef İngilizce ise Whisper çeviri servisi olmadan da çevirebilir.'}
        </div>
      )}

      <div className="tabs" role="tablist">
        <button role="tab" aria-selected={tab === 'text'} className={tab === 'text' ? 'active' : ''} onClick={() => setTab('text')}>Görsel ve metin</button>
        <button role="tab" aria-selected={tab === 'video'} className={tab === 'video' ? 'active' : ''} onClick={() => setTab('video')}>Video</button>
      </div>

      <div className="row section">
        <label className="field">
          <span className="field-hint">Kaynak dil</span>
          <select className="select" value={source} onChange={(e) => setSource(e.target.value)}>
            <option value="auto">Otomatik</option>
            {languages.map(([c, n]) => <option key={c} value={c}>{n}</option>)}
          </select>
        </label>
        <ArrowRight size={16} className="muted" style={{ marginTop: 18 }} />
        <label className="field">
          <span className="field-hint">Hedef dil</span>
          <select className="select" value={target} onChange={(e) => setTarget(e.target.value)}>
            {languages.map(([c, n]) => <option key={c} value={c}>{n}</option>)}
          </select>
        </label>
      </div>

      {tab === 'text'
        ? <TextTranslate source={source} target={target} available={!!status?.available} />
        : <VideoTranslate source={source} target={target} available={!!status?.available} />}
    </div>
  )
}

function TextTranslate({ source, target, available }: { source: string; target: string; available: boolean }) {
  const { jobs } = useOmnia()
  const [image, setImage] = useState<UploadInfo | null>(null)
  const [ocrJob, setOcrJob] = useState<string | null>(null)
  const [original, setOriginal] = useState('')
  const [translated, setTranslated] = useState('')
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<Problem>(null)
  const job = jobs.find((j) => j.id === ocrJob)

  const translate = async (text = original) => {
    if (!text.trim() || !available) return
    setBusy(true)
    setProblem(null)
    try {
      setTranslated((await api<{ text: string }>('/api/translate/text', 'POST', { text, source, target })).text)
    } catch (e) {
      setProblem(errorOf(e, 'Çevrilemedi.'))
    } finally {
      setBusy(false)
    }
  }

  // OCR bitince metni sol tarafa koy ve çevir.
  useEffect(() => {
    if (job?.status === 'completed') {
      setOcrJob(null)
      fetchJobText(job.id).then((text) => { setOriginal(text); translate(text) }, (e) => setProblem(errorOf(e, 'OCR sonucu okunamadı.')))
    }
  }, [job?.status])

  const runOcr = async ([file]: UploadInfo[]) => {
    if (file.category !== 'image' && file.category !== 'pdf') {
      setProblem({ message: `${file.name} bir görsel değil.` })
      return
    }
    setImage(file)
    setOriginal('')
    setTranslated('')
    setProblem(null)
    const stored: string[] = JSON.parse(localStorage.getItem('omnia.ocrLangs') ?? '["tur","eng"]')
    const langs = source === 'auto' ? stored : [ocrLang[source]]
    try {
      const { jobIds } = await api<{ jobIds: string[] }>('/api/ocr', 'POST', { uploadIds: [file.id], langs, deskew: true, grayscale: false, contrast: false })
      setOcrJob(jobIds[0])
    } catch (e) {
      setProblem(errorOf(e, 'OCR başlatılamadı.'))
    }
  }

  return (
    <>
      <section className="section">
        <ImageInput onUploaded={runOcr} onError={setProblem}
          hint="Yazının olduğu görseli bırakın, Ctrl+V ile yapıştırın veya aşağıya metni kendiniz yazın" />
      </section>
      <ProblemNotice problem={problem} />
      {job && job.status !== 'completed' && <div className="card section"><JobItem job={job} /></div>}

      <section className="split section">
        <div>
          <h3>Orijinal {image && <span className="muted">· {image.name}</span>}</h3>
          {image?.category === 'image' && <img className="preview-img" src={`/api/uploads/${image.id}/content`} alt={image.name} />}
          <textarea className="result-text" value={original} placeholder="Çevrilecek metin" onChange={(e) => setOriginal(e.target.value)} aria-label="Orijinal metin" />
        </div>
        <div>
          <h3>Çeviri <span className="grow" /><CopyButton text={translated} /></h3>
          <textarea className="result-text" value={translated} readOnly placeholder={available ? 'Çeviri burada görünecek' : 'Çeviri sağlayıcısı ayarlanmamış'} aria-label="Çeviri" />
        </div>
      </section>
      <div className="form-footer">
        <button className="btn btn-primary" onClick={() => translate()} disabled={busy || !available || !original.trim()}>
          <Languages size={16} /> {busy ? 'Çevriliyor…' : 'Çevir'}
        </button>
      </div>
    </>
  )
}

function VideoTranslate({ source, target, available }: { source: string; target: string; available: boolean }) {
  const { meta, reload } = useTranscribeMeta()
  const [upload, setUpload] = useState<UploadInfo | null>(null)
  const [url, setUrl] = useState('')
  const [model, setModel] = useState('')
  const [useWhisper, setUseWhisper] = useState(true)
  const [burn, setBurn] = useState(false)
  const [problem, setProblem] = useState<Problem>(null)
  const [busy, setBusy] = useState(false)
  const [jobIds, setJobIds] = useState<string[]>([])

  useEffect(() => { if (meta && !model) setModel(meta.current) }, [meta])

  const whisperOnly = target === 'en' && useWhisper
  const canRun = (available || whisperOnly) && !!model && (!!upload || !!url.trim())

  const start = async () => {
    setBusy(true)
    setProblem(null)
    try {
      const { jobIds: ids } = await api<{ jobIds: string[] }>('/api/translate/video', 'POST', {
        uploadId: upload?.id ?? null, url: upload ? null : url.trim(), source, target, useWhisper: whisperOnly, burn, model,
      })
      setJobIds((p) => [...ids, ...p])
      setUpload(null)
      setUrl('')
    } catch (e) {
      setProblem(errorOf(e, 'Çeviri başlatılamadı.'))
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <section className="section">
        <MediaSource upload={upload} setUpload={setUpload} url={url} setUrl={setUrl} onError={setProblem} />
      </section>
      {meta && (
        <section className="card form-section section">
          <div className="options-grid">
            <ModelSelect meta={meta} value={model} onChange={setModel} onDownloaded={reload} />
          </div>
          <div className="checks">
            {target === 'en' && (
              <label className="check"><input type="checkbox" checked={useWhisper} onChange={(e) => setUseWhisper(e.target.checked)} />
                Whisper'ın kendi İngilizce çevirisini kullan (çeviri servisi gerekmez)</label>
            )}
            <label className="check"><input type="checkbox" checked={burn} onChange={(e) => setBurn(e.target.checked)} /> Çevrilmiş altyazıyı videoya göm</label>
          </div>
          <span className="field-hint">
            Önce konuşma yazıya dökülür (orijinal .srt de kaydedilir), sonra satır satır çevrilir; zamanlamalar korunur.
          </span>
          <ProblemNotice problem={problem} />
          <div className="form-footer">
            <button className="btn btn-primary" onClick={start} disabled={busy || !canRun}><Captions size={16} /> Çevrilmiş altyazı oluştur</button>
          </div>
        </section>
      )}
      {jobIds.map((id) => <TranscriptResult key={id} jobId={id} />)}
    </>
  )
}
