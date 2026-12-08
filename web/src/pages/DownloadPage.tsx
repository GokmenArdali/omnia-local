import { useState } from 'react'
import { Link } from 'react-router-dom'
import { Download, Search } from 'lucide-react'
import { api, ApiError, formatDuration, formatSize } from '../api'
import { PageJobs } from '../components/PageJobs'
import { ProblemNotice } from '../components/Problem'

interface FormatInfo { id: string; ext: string; label: string; height: number | null; hasVideo: boolean; hasAudio: boolean; size: number | null; watermark: boolean }
interface Analysis {
  url: string; title: string; thumbnail: string | null; duration: number | null; uploader: string | null; platform: string | null
  isPlaylist: boolean; entries: { title: string | null; url: string | null; duration: number | null }[]; formats: FormatInfo[]; subtitles: string[]
}

type Mode = 'best' | 'height' | 'audio' | 'format'
const heights = [2160, 1440, 1080, 720, 480, 360]

export function DownloadPage() {
  const [text, setText] = useState('')
  const [mode, setMode] = useState<Mode>('best')
  const [height, setHeight] = useState(1080)
  const [audioFormat, setAudioFormat] = useState('mp3')
  const [formatId, setFormatId] = useState<string | null>(null)
  const [subtitles, setSubtitles] = useState(false)
  const [subLangs, setSubLangs] = useState('tr,en')
  const [playlist, setPlaylist] = useState(false)
  const [analysis, setAnalysis] = useState<Analysis | null>(null)
  const [busy, setBusy] = useState<'analyze' | 'download' | null>(null)
  const [error, setError] = useState<{ message: string; detail?: string } | null>(null)
  const [jobIds, setJobIds] = useState<string[]>([])

  const urls = text.split(/\s+/).map((u) => u.trim()).filter(Boolean)

  const analyze = async () => {
    setBusy('analyze')
    setError(null)
    setAnalysis(null)
    try {
      const result = await api<Analysis>('/api/download/analyze', 'POST', { url: urls[0] })
      setAnalysis(result)
      setPlaylist(result.isPlaylist)
      setFormatId(null)
    } catch (e) {
      setError(e instanceof ApiError ? { message: e.message, detail: e.detail } : { message: 'Analiz başarısız.' })
    } finally {
      setBusy(null)
    }
  }

  const download = async () => {
    setBusy('download')
    setError(null)
    const format = analysis?.formats.find((f) => f.id === formatId)
    try {
      const { jobIds: ids } = await api<{ jobIds: string[] }>('/api/download', 'POST', {
        urls, mode, height, audioFormat, formatId, formatHasAudio: format?.hasAudio ?? false,
        subtitles, subLangs, playlist,
      })
      setJobIds((prev) => [...ids, ...prev])
    } catch (e) {
      setError(e instanceof ApiError ? { message: e.message, detail: e.detail } : { message: 'İndirme başlatılamadı.' })
    } finally {
      setBusy(null)
    }
  }

  const canDownload = urls.length > 0 && !(mode === 'format' && !formatId)

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <h1>İndir</h1>
          <p>YouTube, TikTok, Instagram, X ve yüzlerce siteden video veya ses indirin. Her satıra bir link.</p>
        </div>
      </header>

      <div className="card form-section">
        <textarea className="textarea" rows={3} value={text} placeholder="https://…"
          onChange={(e) => { setText(e.target.value); setAnalysis(null) }} />

        <div className="field">
          <span className="field-label">Ne indirilsin?</span>
          <div className="segmented">
            {([['best', 'En iyi kalite'], ['height', 'Çözünürlük'], ['audio', 'Sadece ses'], ['format', 'Format seç']] as const).map(([m, label]) => (
              <button key={m} type="button" className={mode === m ? 'active' : ''} onClick={() => setMode(m)}
                disabled={m === 'format' && !analysis}>{label}</button>
            ))}
          </div>
          {mode === 'height' && (
            <select className="select" value={height} onChange={(e) => setHeight(Number(e.target.value))}>
              {heights.map((h) => <option key={h} value={h}>{h}p ve altı</option>)}
            </select>
          )}
          {mode === 'audio' && (
            <select className="select" value={audioFormat} onChange={(e) => setAudioFormat(e.target.value)}>
              <option value="mp3">MP3</option>
              <option value="m4a">M4A (yeniden kodlamasız, daha hızlı)</option>
            </select>
          )}
          {mode === 'format' && !analysis && <span className="field-hint">Önce "Analiz et" ile formatları listeleyin.</span>}
        </div>

        <div className="checks">
          <label className="check">
            <input type="checkbox" checked={subtitles} onChange={(e) => setSubtitles(e.target.checked)} /> Altyazı indir
          </label>
          {subtitles && <input type="text" className="input-sm" value={subLangs} onChange={(e) => setSubLangs(e.target.value)} title="Dil kodları, virgülle" />}
          <label className="check">
            <input type="checkbox" checked={playlist} onChange={(e) => setPlaylist(e.target.checked)} /> Oynatma listesinin tamamı
          </label>
        </div>

        <ProblemNotice problem={error} />

        <div className="form-footer">
          <span className="muted">
            Giriş isteyen siteler için <Link to="/settings">Ayarlar</Link>'dan tarayıcı çerezlerini açın.
          </span>
          <button className="btn" onClick={analyze} disabled={urls.length === 0 || busy !== null}>
            <Search size={16} className={busy === 'analyze' ? 'spin' : ''} /> Analiz et
          </button>
          <button className="btn btn-primary" onClick={download} disabled={!canDownload || busy !== null}>
            <Download size={16} /> İndir{urls.length > 1 ? ` (${urls.length})` : ''}
          </button>
        </div>
      </div>

      {analysis && (
        <section className="section" style={{ marginTop: 24 }}>
          <div className="card analysis">
            {analysis.thumbnail && <img src={analysis.thumbnail} alt="" referrerPolicy="no-referrer" />}
            <div className="analysis-body">
              <strong>{analysis.title}</strong>
              <span className="muted">
                {[analysis.platform, analysis.uploader, analysis.duration ? formatDuration(analysis.duration) : null,
                  analysis.isPlaylist ? `${analysis.entries.length} öğe` : null].filter(Boolean).join(' · ')}
              </span>
              {analysis.subtitles.length > 0 && <span className="muted">Altyazılar: {analysis.subtitles.slice(0, 12).join(', ')}</span>}
            </div>
          </div>

          {mode === 'format' && analysis.formats.length > 0 && (
            <div className="card list formats">
              {analysis.formats.map((f) => (
                <label key={f.id} className={`format-row ${formatId === f.id ? 'selected' : ''}`}>
                  <input type="radio" name="format" checked={formatId === f.id} onChange={() => setFormatId(f.id)} />
                  <span className="format-label">{f.label}</span>
                  {f.watermark && <span className="chip chip-warn">filigranlı</span>}
                  {!f.hasAudio && f.hasVideo && <span className="chip">ses eklenecek</span>}
                  <span className="file-size">{f.size ? formatSize(f.size) : ''}</span>
                </label>
              ))}
            </div>
          )}
          {analysis.isPlaylist && (
            <div className="card list entries">
              {analysis.entries.slice(0, 50).map((e, i) => (
                <div key={i} className="entry"><span className="muted">{i + 1}.</span> {e.title ?? e.url}
                  {e.duration ? <span className="file-size">{formatDuration(e.duration)}</span> : null}</div>
              ))}
              {analysis.entries.length > 50 && <div className="entry muted">… ve {analysis.entries.length - 50} öğe daha</div>}
            </div>
          )}
        </section>
      )}

      <PageJobs ids={jobIds} title="İndirmeler" />
    </div>
  )
}
