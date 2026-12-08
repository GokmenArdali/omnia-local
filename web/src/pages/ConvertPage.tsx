import { useEffect, useMemo, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { ArrowLeftRight, FileStack, GripVertical, Subtitles, X } from 'lucide-react'
import { api, errorOf, formatSize, uploadFiles, type Problem, type ToolStatus, type UploadInfo } from '../api'
import { DropZone } from '../components/DropZone'
import { PageJobs } from '../components/PageJobs'
import { ProblemNotice } from '../components/Problem'

interface Item extends UploadInfo { target: string }

interface Options {
  width: string; height: string; quality: string; background: string; stripMetadata: boolean
  videoQuality: string; maxHeight: string; targetSizeMb: string; trimStart: string; trimEnd: string; removeAudio: boolean
  subtitle: { id: string; name: string } | null; burnSubtitles: boolean
  audioBitrate: string; normalize: boolean; dpi: string; upscale: string; upscaleModel: string
}

const defaults: Options = {
  width: '', height: '', quality: '', background: '', stripMetadata: false,
  videoQuality: 'medium', maxHeight: '', targetSizeMb: '', trimStart: '', trimEnd: '', removeAudio: false,
  subtitle: null, burnSubtitles: true, audioBitrate: '192', normalize: false, dpi: '150', upscale: '', upscaleModel: 'photo',
}

const num = (v: string) => (v.trim() === '' ? null : Number(v))
const defaultTarget = (u: UploadInfo) => u.targets.find((t) => t.available && !t.same)?.format ?? u.targets.find((t) => t.available)?.format ?? ''

export function ConvertPage() {
  const [items, setItems] = useState<Item[]>([])
  const [options, setOptions] = useState<Options>(defaults)
  const [mergePdf, setMergePdf] = useState(false)
  const [problem, setProblem] = useState<Problem>(null)
  const [busy, setBusy] = useState(false)
  const [jobIds, setJobIds] = useState<string[]>([])
  const [dragIndex, setDragIndex] = useState<number | null>(null)
  const [params, setParams] = useSearchParams()
  const subtitleInput = useRef<HTMLInputElement>(null)

  const add = (files: UploadInfo[]) => setItems((prev) => [...prev, ...files.map((f) => ({ ...f, target: defaultTarget(f) }))])

  // Sağ tık menüsündeki "Omnia'da aç…" buraya ?pending= ile gelir.
  useEffect(() => {
    const pending = params.get('pending')
    if (!pending) return
    setParams({}, { replace: true })
    api<UploadInfo[]>(`/api/uploads/pending/${pending}`).then(add, (e) => setProblem(errorOf(e, 'Dosyalar alınamadı.')))
  }, [])

  const remove = (id: string) => {
    setItems((prev) => prev.filter((i) => i.id !== id))
    api(`/api/uploads/${id}`, 'DELETE').catch(() => {})
  }

  const categories = useMemo(() => new Set(items.map((i) => i.category)), [items])
  const targets = useMemo(() => new Set(items.map((i) => i.target)), [items])
  const allImages = items.length > 1 && items.every((i) => i.category === 'image')
  const merging = allImages && mergePdf

  // Tüm dosyalarda ortak olan hedefler (toplu seçim için).
  const common = useMemo(() => {
    if (items.length < 2) return []
    return items[0].targets.filter((t) => t.available && items.every((i) => i.targets.some((x) => x.format === t.format && x.available)))
  }, [items])

  const show = {
    image: categories.has('image') && !merging,
    video: categories.has('video') && [...targets].some((t) => ['mp4', 'mkv', 'webm', 'mov', 'avi', 'wmv', 'm4v', 'flv', 'gif'].includes(t)),
    audio: (categories.has('audio') || categories.has('video')) && [...targets].some((t) => ['mp3', 'wav', 'm4a', 'aac', 'ogg', 'opus', 'flac', 'wma'].includes(t)),
    pdfImages: categories.has('pdf') && [...targets].some((t) => ['png', 'jpg', 'webp', 'tiff'].includes(t)),
  }

  // Büyütme aracı kurulu mu? Görsel seçenekleri ilk göründüğünde bir kez sorulur.
  const [upscaler, setUpscaler] = useState<boolean | null>(null)
  useEffect(() => {
    if (show.image && upscaler === null)
      api<ToolStatus[]>('/api/tools').then((list) => setUpscaler(!!list.find((t) => t.id === 'realesrgan')?.installed), () => {})
  }, [show.image])

  const setOpt = (patch: Partial<Options>) => setOptions((o) => ({ ...o, ...patch }))

  const uploadSubtitle = async (file: File) => {
    try {
      const [sub] = await uploadFiles<UploadInfo>([file])
      if (sub.category !== 'subtitle') {
        setProblem({ message: 'Altyazı dosyası .srt veya .vtt olmalı.' })
        return
      }
      setOpt({ subtitle: { id: sub.id, name: sub.name } })
    } catch (e) {
      setProblem(errorOf(e, 'Altyazı yüklenemedi.'))
    }
  }

  const start = async () => {
    setBusy(true)
    setProblem(null)
    try {
      let ids: string[]
      if (merging) {
        ({ jobIds: ids } = await api<{ jobIds: string[] }>('/api/convert/images-to-pdf', 'POST', { uploadIds: items.map((i) => i.id) }))
      } else {
        const o = options
        ;({ jobIds: ids } = await api<{ jobIds: string[] }>('/api/convert', 'POST', {
          items: items.map((i) => ({ uploadId: i.id, target: i.target })),
          options: {
            width: num(o.width), height: num(o.height), quality: num(o.quality), background: o.background || null,
            stripMetadata: o.stripMetadata, maxHeight: num(o.maxHeight), videoQuality: o.videoQuality,
            targetSizeMb: num(o.targetSizeMb), trimStart: o.trimStart || null, trimEnd: o.trimEnd || null,
            removeAudio: o.removeAudio, subtitleUploadId: o.subtitle?.id ?? null, burnSubtitles: o.burnSubtitles,
            audioBitrate: num(o.audioBitrate), normalize: o.normalize, dpi: num(o.dpi),
            upscale: num(o.upscale), upscaleModel: o.upscaleModel,
          },
        }))
      }
      setJobIds((prev) => [...ids, ...prev])
      setItems([])
      setOptions(defaults)
      setMergePdf(false)
    } catch (e) {
      setProblem(errorOf(e, 'Dönüştürme başlatılamadı.'))
    } finally {
      setBusy(false)
    }
  }

  const move = (from: number, to: number) => {
    if (from === to) return
    setItems((prev) => {
      const next = [...prev]
      const [x] = next.splice(from, 1)
      next.splice(to, 0, x)
      return next
    })
    setDragIndex(to)
  }

  const canStart = items.length > 0 && (merging || items.every((i) => i.target))

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <h1>Dönüştür</h1>
          <p>Belge, görsel, video, ses, e-kitap ve arşivleri dönüştürün. Dosya türü içeriğinden tespit edilir, uzantıya bakılmaz.</p>
        </div>
      </header>

      <section className="section">
        <DropZone onUploaded={add} onError={setProblem} />
      </section>

      <ProblemNotice problem={problem} />

      {items.length > 0 && (
        <>
          <section className="section">
            <h2>
              Dosyalar <span className="count">{items.length}</span>
              {common.length > 0 && !merging && (
                <select className="select" style={{ marginLeft: 'auto', height: 30, fontSize: 13 }} value=""
                  onChange={(e) => setItems((prev) => prev.map((i) => ({ ...i, target: e.target.value })))}>
                  <option value="" disabled>Tümünü şuna çevir…</option>
                  {common.map((t) => <option key={t.format} value={t.format}>{t.label}</option>)}
                </select>
              )}
            </h2>
            <div className="card list">
              {items.map((item, index) => {
                const target = item.targets.find((t) => t.format === item.target)
                return (
                  <div key={item.id} className={`file-row ${dragIndex === index ? 'dragging' : ''}`}
                    draggable={merging}
                    onDragStart={() => setDragIndex(index)}
                    onDragOver={(e) => { e.preventDefault(); if (dragIndex !== null) move(dragIndex, index) }}
                    onDragEnd={() => setDragIndex(null)}>
                    {merging && <span className="handle" title="Sırayı değiştirmek için sürükleyin"><GripVertical size={16} /></span>}
                    <div className="file-row-main">
                      <span className="file-name" title={item.name}>{item.name}</span>
                      <span className="file-note">
                        {item.formatLabel} · {formatSize(item.size)}
                        {!merging && target?.note ? ` · ${target.note}` : ''}
                      </span>
                    </div>
                    {!merging && (
                      item.targets.length === 0
                        ? <span className="chip chip-warn">Bu tür dönüştürülemiyor</span>
                        : (
                          <select className="select" value={item.target} aria-label={`${item.name} hedef biçim`}
                            onChange={(e) => setItems((prev) => prev.map((i) => (i.id === item.id ? { ...i, target: e.target.value } : i)))}>
                            {item.targets.map((t) => (
                              <option key={t.format} value={t.format} disabled={!t.available} title={t.reason ?? undefined}>
                                {t.label}{t.same ? ' (yeniden kodla)' : ''}{!t.available ? ` (${t.reason ?? 'kullanılamıyor'})` : ''}
                              </option>
                            ))}
                          </select>
                        )
                    )}
                    <button className="icon-btn" title="Listeden çıkar" aria-label="Listeden çıkar" onClick={() => remove(item.id)}><X size={16} /></button>
                  </div>
                )
              })}
            </div>
            {allImages && (
              <label className="check" style={{ marginTop: 12 }}>
                <input type="checkbox" checked={mergePdf} onChange={(e) => setMergePdf(e.target.checked)} />
                <FileStack size={15} /> Görselleri tek bir PDF'te birleştir (sırayı sürükleyerek değiştirin)
              </label>
            )}
          </section>

          {(show.image || show.video || show.audio || show.pdfImages) && (
            <section className="card form-section section">
              <h2>Seçenekler</h2>

              {show.image && (
                <div className="field">
                  <span className="field-label">Görsel</span>
                  <div className="options-grid">
                    <label className="field"><span className="field-hint">Genişlik (px)</span>
                      <input type="number" min={1} value={options.width} placeholder="Aynı" onChange={(e) => setOpt({ width: e.target.value })} /></label>
                    <label className="field"><span className="field-hint">Yükseklik (px)</span>
                      <input type="number" min={1} value={options.height} placeholder="Aynı" onChange={(e) => setOpt({ height: e.target.value })} /></label>
                    <label className="field"><span className="field-hint">Kalite (1-100, JPG/WebP/AVIF)</span>
                      <input type="number" min={1} max={100} value={options.quality} placeholder="Otomatik" onChange={(e) => setOpt({ quality: e.target.value })} /></label>
                    <label className="field"><span className="field-hint">Arka plan (şeffaflık yerine)</span>
                      <input type="text" value={options.background} placeholder="#ffffff" onChange={(e) => setOpt({ background: e.target.value })} /></label>
                    <label className="field"><span className="field-hint">Yapay zekâ ile büyüt</span>
                      <select className="select" value={options.upscale} onChange={(e) => setOpt({ upscale: e.target.value })}>
                        <option value="">Kapalı</option>
                        <option value="2">2 kat</option>
                        <option value="3">3 kat</option>
                        <option value="4">4 kat</option>
                      </select></label>
                    {options.upscale && (
                      <label className="field"><span className="field-hint">Görsel türü</span>
                        <select className="select" value={options.upscaleModel} onChange={(e) => setOpt({ upscaleModel: e.target.value })}>
                          <option value="photo">Fotoğraf</option>
                          <option value="anime">Çizim / anime</option>
                        </select></label>
                    )}
                  </div>
                  {options.upscale && (
                    <span className="field-hint">
                      Real-ESRGAN ile ekran kartında büyütülür ve netleştirilir; küçük, düşük çözünürlüklü görseller içindir (en fazla ~6 MP).
                      {upscaler === false && <> Önce <Link to="/tools">Araçlar</Link> sayfasından Real-ESRGAN'ı indirin (45 MB).</>}
                    </span>
                  )}
                  <span className="field-hint">Sadece genişlik veya yükseklik verirseniz oran korunur.</span>
                  <label className="check"><input type="checkbox" checked={options.stripMetadata} onChange={(e) => setOpt({ stripMetadata: e.target.checked })} />
                    Konum ve kamera bilgilerini (EXIF) sil</label>
                </div>
              )}

              {show.video && (
                <div className="field">
                  <span className="field-label">Video</span>
                  <div className="options-grid">
                    <label className="field"><span className="field-hint">Kalite</span>
                      <select className="select" value={options.videoQuality} onChange={(e) => setOpt({ videoQuality: e.target.value })}>
                        <option value="high">Yüksek (büyük dosya)</option>
                        <option value="medium">Orta</option>
                        <option value="low">Düşük (küçük dosya)</option>
                      </select></label>
                    <label className="field"><span className="field-hint">En fazla yükseklik</span>
                      <select className="select" value={options.maxHeight} onChange={(e) => setOpt({ maxHeight: e.target.value })}>
                        <option value="">Aynı</option>
                        {[2160, 1440, 1080, 720, 480, 360].map((h) => <option key={h} value={h}>{h}p</option>)}
                      </select></label>
                    <label className="field"><span className="field-hint">Hedef boyut (MB)</span>
                      <input type="number" min={1} value={options.targetSizeMb} placeholder="Yok" onChange={(e) => setOpt({ targetSizeMb: e.target.value })} /></label>
                    <label className="field"><span className="field-hint">Başlangıç (ör. 0:30)</span>
                      <input type="text" value={options.trimStart} placeholder="Baştan" onChange={(e) => setOpt({ trimStart: e.target.value })} /></label>
                    <label className="field"><span className="field-hint">Bitiş (ör. 1:45)</span>
                      <input type="text" value={options.trimEnd} placeholder="Sona kadar" onChange={(e) => setOpt({ trimEnd: e.target.value })} /></label>
                  </div>
                  <span className="field-hint">Hedef boyut verilirse kalite ayarı yerine iki geçişli kodlama kullanılır (Discord için 10 MB gibi).</span>
                  <div className="checks">
                    <label className="check"><input type="checkbox" checked={options.removeAudio} onChange={(e) => setOpt({ removeAudio: e.target.checked })} /> Sesi kaldır</label>
                    {options.subtitle ? (
                      <>
                        <span className="chip chip-strong"><Subtitles size={12} /> {options.subtitle.name}</span>
                        <label className="check"><input type="checkbox" checked={options.burnSubtitles} onChange={(e) => setOpt({ burnSubtitles: e.target.checked })} />
                          Görüntüye göm (kapatılırsa ayrı altyazı izi olarak eklenir)</label>
                        <button className="btn btn-sm btn-ghost" onClick={() => setOpt({ subtitle: null })}>Altyazıyı kaldır</button>
                      </>
                    ) : (
                      <button className="btn btn-sm" onClick={() => subtitleInput.current?.click()}><Subtitles size={14} /> Altyazı ekle (.srt/.vtt)</button>
                    )}
                    <input ref={subtitleInput} type="file" accept=".srt,.vtt" hidden
                      onChange={(e) => { const f = e.target.files?.[0]; if (f) uploadSubtitle(f); e.target.value = '' }} />
                  </div>
                </div>
              )}

              {show.audio && (
                <div className="field">
                  <span className="field-label">Ses</span>
                  <div className="options-grid">
                    <label className="field"><span className="field-hint">Bit hızı (MP3/AAC/OGG)</span>
                      <select className="select" value={options.audioBitrate} onChange={(e) => setOpt({ audioBitrate: e.target.value })}>
                        {[96, 128, 160, 192, 256, 320].map((b) => <option key={b} value={b}>{b} kbps</option>)}
                      </select></label>
                    {!show.video && <>
                      <label className="field"><span className="field-hint">Başlangıç</span>
                        <input type="text" value={options.trimStart} placeholder="Baştan" onChange={(e) => setOpt({ trimStart: e.target.value })} /></label>
                      <label className="field"><span className="field-hint">Bitiş</span>
                        <input type="text" value={options.trimEnd} placeholder="Sona kadar" onChange={(e) => setOpt({ trimEnd: e.target.value })} /></label>
                    </>}
                  </div>
                  <label className="check"><input type="checkbox" checked={options.normalize} onChange={(e) => setOpt({ normalize: e.target.checked })} />
                    Ses seviyesini eşitle (loudnorm)</label>
                </div>
              )}

              {show.pdfImages && (
                <label className="field">
                  <span className="field-label">PDF → görsel çözünürlüğü</span>
                  <select className="select" value={options.dpi} onChange={(e) => setOpt({ dpi: e.target.value })}>
                    <option value="96">96 DPI (ekran)</option>
                    <option value="150">150 DPI</option>
                    <option value="300">300 DPI (baskı)</option>
                  </select>
                  <span className="field-hint">Her sayfa ayrı bir görsel olur.</span>
                </label>
              )}
            </section>
          )}

          <div className="form-footer section">
            <button className="btn btn-ghost" onClick={() => { items.forEach((i) => remove(i.id)); setOptions(defaults) }}>Temizle</button>
            <button className="btn btn-primary" onClick={start} disabled={!canStart || busy}>
              {merging ? <><FileStack size={16} /> PDF oluştur</> : <><ArrowLeftRight size={16} /> Dönüştür{items.length > 1 ? ` (${items.length})` : ''}</>}
            </button>
          </div>
        </>
      )}

      <PageJobs ids={jobIds} title="Dönüştürmeler" />
    </div>
  )
}
