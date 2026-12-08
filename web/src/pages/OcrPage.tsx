import { useEffect, useState } from 'react'
import { api, errorOf, fetchJobText, type Problem, type UploadInfo } from '../api'
import { ImageInput } from '../components/ImageInput'
import { LangPicker } from '../components/LangPicker'
import { ProblemNotice } from '../components/Problem'
import { CopyButton } from '../components/CopyButton'
import { JobItem } from '../components/JobItem'
import { useOmnia } from '../store'

const LANGS_KEY = 'omnia.ocrLangs'

interface Run { jobId: string; upload: UploadInfo }

export function OcrPage() {
  const [langs, setLangs] = useState<string[]>(() => JSON.parse(localStorage.getItem(LANGS_KEY) ?? '["tur","eng"]'))
  const [options, setOptions] = useState({ grayscale: false, contrast: false, deskew: true })
  const [runs, setRuns] = useState<Run[]>([])
  const [problem, setProblem] = useState<Problem>(null)

  useEffect(() => { localStorage.setItem(LANGS_KEY, JSON.stringify(langs)) }, [langs])

  const start = async (files: UploadInfo[]) => {
    if (langs.length === 0) {
      setProblem({ message: 'En az bir dil seçin.' })
      return
    }
    setProblem(null)
    try {
      const { jobIds } = await api<{ jobIds: string[] }>('/api/ocr', 'POST', { uploadIds: files.map((f) => f.id), langs, ...options })
      setRuns((prev) => [...jobIds.map((jobId, i) => ({ jobId, upload: files[i] })), ...prev])
    } catch (e) {
      setProblem(errorOf(e, 'OCR başlatılamadı.'))
    }
  }

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <h1>OCR</h1>
          <p>Görsellerden, ekran görüntülerinden ve taranmış belgelerden metin çıkarın. Çok sayfalı PDF ve TIFF desteklenir.</p>
        </div>
      </header>

      <section className="card form-section section">
        <div className="field">
          <span className="field-label">Diller</span>
          <LangPicker value={langs} onChange={setLangs} />
          <span className="field-hint">Belgedeki tüm dilleri seçin (ör. Türkçe + İngilizce). Eksik dil paketi ilk kullanımda indirilir.</span>
        </div>
        <div className="checks">
          <label className="check"><input type="checkbox" checked={options.deskew} onChange={(e) => setOptions({ ...options, deskew: e.target.checked })} /> Eğriliği düzelt</label>
          <label className="check"><input type="checkbox" checked={options.grayscale} onChange={(e) => setOptions({ ...options, grayscale: e.target.checked })} /> Gri tona çevir</label>
          <label className="check"><input type="checkbox" checked={options.contrast} onChange={(e) => setOptions({ ...options, contrast: e.target.checked })} /> Kontrastı artır</label>
        </div>
        <span className="field-hint">Soluk fotokopi veya fotoğraflarda gri ton ve kontrast sonucu iyileştirir. Taranmış PDF'i aranabilir yapmak için PDF → Araçlar → Aranabilir yap.</span>
      </section>

      <section className="section">
        <ImageInput onUploaded={start} onError={setProblem} />
      </section>

      <ProblemNotice problem={problem} />

      {runs.map((r) => <OcrResult key={r.jobId} run={r} />)}
    </div>
  )
}

function OcrResult({ run }: { run: Run }) {
  const { jobs } = useOmnia()
  const job = jobs.find((j) => j.id === run.jobId)
  const [text, setText] = useState<string | null>(null)
  const [problem, setProblem] = useState<Problem>(null)

  useEffect(() => {
    if (job?.status === 'completed' && text === null) fetchJobText(job.id).then(setText, (e) => setProblem(errorOf(e, 'Sonuç okunamadı.')))
  }, [job?.status])

  if (!job) return null
  const isImage = run.upload.category === 'image'

  return (
    <section className="section">
      {job.status !== 'completed' ? (
        <div className="card"><JobItem job={job} /></div>
      ) : (
        <div className="card form-section">
          <div className="row">
            <strong className="grow">{run.upload.name}</strong>
            {text !== null && <span className="muted">{text.length.toLocaleString('tr-TR')} karakter</span>}
            <CopyButton text={text ?? ''} />
          </div>
          <ProblemNotice problem={problem} />
          <div className={isImage ? 'split' : ''}>
            {isImage && <div><img className="preview-img" src={`/api/uploads/${run.upload.id}/content`} alt={run.upload.name} /></div>}
            <div>
              <textarea className="result-text" value={text ?? 'Yükleniyor…'} onChange={(e) => setText(e.target.value)}
                placeholder="Metin bulunamadı" aria-label="Tanınan metin" />
            </div>
          </div>
          <JobItem job={job} compact />
        </div>
      )}
    </section>
  )
}
