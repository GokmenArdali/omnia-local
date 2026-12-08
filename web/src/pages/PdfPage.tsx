import { useEffect, useRef, useState } from 'react'
import {
  Archive, FileCheck2, FileStack, FileUp, Hash, LayoutGrid, Lock, RotateCcw, RotateCw, ScanText, Scissors, Stamp,
  Trash2, Unlock, Wrench, X, type LucideIcon,
} from 'lucide-react'
import { api, errorOf, formatSize, type Problem, type UploadInfo } from '../api'
import { DropZone } from '../components/DropZone'
import { PageJobs } from '../components/PageJobs'
import { ProblemNotice } from '../components/Problem'
import { openPdf, renderPage, type PDFDocumentProxy } from '../pdf/pdfjs'
import { addPageNumbers, addWatermark, saveToOutput, type PageNumberOptions, type WatermarkOptions } from '../pdf/edits'
import { PdfEditor } from '../pdf/PdfEditor'
import { LangPicker } from '../components/LangPicker'

type ToolId = 'merge' | 'split' | 'pages' | 'compress' | 'protect' | 'unlock' | 'watermark' | 'numbers' | 'ocr' | 'pdfa' | 'repair'

const toolList: { id: ToolId; label: string; hint: string; icon: LucideIcon; multi?: boolean }[] = [
  { id: 'merge', label: 'Birleştir', hint: 'Birden çok PDF\'i tek dosya yapar', icon: FileStack, multi: true },
  { id: 'split', label: 'Böl', hint: 'Her sayfa ayrı, aralıklar veya her N sayfada bir', icon: Scissors },
  { id: 'pages', label: 'Sayfaları düzenle', hint: 'Sırala, döndür, sil, çıkar', icon: LayoutGrid },
  { id: 'compress', label: 'Sıkıştır', hint: 'Dosya boyutunu küçültür', icon: Archive },
  { id: 'protect', label: 'Şifrele', hint: 'Açılış parolası ekler (AES-256)', icon: Lock },
  { id: 'unlock', label: 'Şifreyi kaldır', hint: 'Parolayı ve kısıtlamaları kaldırır', icon: Unlock },
  { id: 'watermark', label: 'Filigran', hint: 'Her sayfaya yarı saydam yazı', icon: Stamp },
  { id: 'numbers', label: 'Sayfa numarası', hint: '"Sayfa 1 / 10" gibi', icon: Hash },
  { id: 'ocr', label: 'Aranabilir yap', hint: 'Taranmış PDF\'e seçilebilir metin katmanı', icon: ScanText },
  { id: 'pdfa', label: 'PDF/A', hint: 'Uzun süreli arşiv biçimi', icon: FileCheck2 },
  { id: 'repair', label: 'Onar', hint: 'Bozuk veya açılmayan PDF\'i düzeltir', icon: Wrench },
]

export function PdfPage() {
  const [tab, setTab] = useState<'tools' | 'editor'>('tools')
  const [editFile, setEditFile] = useState<File | null>(null)
  const editInput = useRef<HTMLInputElement>(null)

  if (tab === 'editor' && editFile) return <PdfEditor file={editFile} onClose={() => setEditFile(null)} />

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <h1>PDF</h1>
          <p>Sayfa işlemleri, sıkıştırma, şifreleme ve görsel düzenleyici. Dosyalar bu bilgisayardan çıkmaz.</p>
        </div>
      </header>

      <div className="tabs" role="tablist">
        <button role="tab" aria-selected={tab === 'tools'} className={tab === 'tools' ? 'active' : ''} onClick={() => setTab('tools')}>Araçlar</button>
        <button role="tab" aria-selected={tab === 'editor'} className={tab === 'editor' ? 'active' : ''} onClick={() => setTab('editor')}>Düzenleyici</button>
      </div>

      {tab === 'tools' ? <PdfTools /> : (
        <div
          className="dropzone"
          role="button"
          tabIndex={0}
          onClick={() => editInput.current?.click()}
          onKeyDown={(e) => (e.key === 'Enter' || e.key === ' ') && editInput.current?.click()}
          onDragOver={(e) => e.preventDefault()}
          onDrop={(e) => { e.preventDefault(); const f = e.dataTransfer.files[0]; if (f) setEditFile(f) }}
        >
          <FileUp size={28} />
          <strong>Düzenlenecek PDF'i buraya bırakın</strong>
          <span className="muted">Metin ekleme ve değiştirme, imza, görsel, vurgulama, çizim, not, karartma ve form doldurma</span>
          <input ref={editInput} type="file" accept="application/pdf,.pdf" hidden
            onChange={(e) => { const f = e.target.files?.[0]; e.target.value = ''; if (f) setEditFile(f) }} />
        </div>
      )}
    </div>
  )
}

function PdfTools() {
  const [tool, setTool] = useState<ToolId>('merge')
  const [files, setFiles] = useState<UploadInfo[]>([])
  const [problem, setProblem] = useState<Problem>(null)
  const [busy, setBusy] = useState(false)
  const [jobIds, setJobIds] = useState<string[]>([])
  const [opt, setOpt] = useState({
    splitMode: 'each', ranges: '', every: 2, level: 'medium', password: '', password2: '',
    langs: ['tur', 'eng'] as string[],
  })
  const [watermark, setWatermark] = useState<WatermarkOptions>({ text: 'GİZLİ', size: 64, opacity: 0.18, color: '#c62828', diagonal: true, font: 'Arial' })
  const [numbers, setNumbers] = useState<PageNumberOptions>({ format: 'Sayfa {n} / {total}', position: 'bottom-center', size: 10, start: 1, skipFirst: false, font: 'Arial' })
  const [pages, setPages] = useState<{ page: number; rotate: number }[]>([])

  const meta = toolList.find((t) => t.id === tool)!

  const choose = (id: ToolId) => {
    setTool(id)
    setProblem(null)
    if (!toolList.find((t) => t.id === id)!.multi && files.length > 1) setFiles(files.slice(0, 1))
  }

  const add = (list: UploadInfo[]) => {
    const bad = list.find((f) => f.format !== 'pdf')
    if (bad) setProblem({ message: `${bad.name} bir PDF değil.` })
    const pdfs = list.filter((f) => f.format === 'pdf')
    setFiles((prev) => (meta.multi ? [...prev, ...pdfs] : pdfs.slice(0, 1)))
  }

  const remove = (id: string) => {
    setFiles((prev) => prev.filter((f) => f.id !== id))
    api(`/api/uploads/${id}`, 'DELETE').catch(() => {})
  }

  const post = async (path: string, body: object) => {
    const { jobIds: ids } = await api<{ jobIds: string[] }>(path, 'POST', body)
    setJobIds((p) => [...ids, ...p])
  }

  // Filigran ve sayfa numarası tarayıcıda yapılır, sonuç çıktı klasörüne kaydedilir.
  const clientSide = async (apply: (bytes: ArrayBuffer) => Promise<Uint8Array>, suffix: string) => {
    const f = files[0]
    const res = await fetch(`/api/uploads/${f.id}/content`)
    if (!res.ok) throw new Error('Dosya okunamadı.')
    const out = await apply(await res.arrayBuffer())
    const id = await saveToOutput(out, `${f.name.replace(/\.pdf$/i, '')} (${suffix}).pdf`)
    setJobIds((p) => [id, ...p])
  }

  const run = async () => {
    setBusy(true)
    setProblem(null)
    const id = files[0]?.id
    try {
      switch (tool) {
        case 'merge': await post('/api/pdf/merge', { uploadIds: files.map((f) => f.id) }); break
        case 'split': await post('/api/pdf/split', { uploadId: id, mode: opt.splitMode, ranges: opt.ranges, every: opt.every }); break
        case 'pages': await post('/api/pdf/pages', { uploadId: id, pages }); break
        case 'compress': await post('/api/pdf/compress', { uploadId: id, level: opt.level }); break
        case 'protect':
          if (opt.password !== opt.password2) { setProblem({ message: 'Parolalar aynı değil.' }); return }
          await post('/api/pdf/protect', { uploadId: id, password: opt.password })
          break
        case 'unlock': await post('/api/pdf/unlock', { uploadId: id, password: opt.password }); break
        case 'ocr': await post('/api/pdf/ocr', { uploadId: id, langs: opt.langs }); break
        case 'pdfa': await post('/api/pdf/pdfa', { uploadId: id }); break
        case 'repair': await post('/api/pdf/repair', { uploadId: id }); break
        case 'watermark': await clientSide((b) => addWatermark(b, watermark), 'filigranlı'); break
        case 'numbers': await clientSide((b) => addPageNumbers(b, numbers), 'numaralı'); break
      }
    } catch (e) {
      setProblem(errorOf(e, 'İşlem başlatılamadı. Parolalı bir PDF ise önce şifreyi kaldırın.'))
    } finally {
      setBusy(false)
    }
  }

  const ready = files.length >= (tool === 'merge' ? 2 : 1)
    && !(tool === 'protect' && !opt.password)
    && !(tool === 'split' && opt.splitMode === 'ranges' && !opt.ranges.trim())
    && !(tool === 'pages' && pages.length === 0)
    && !(tool === 'ocr' && opt.langs.length === 0)
    && !(tool === 'watermark' && !watermark.text.trim())

  return (
    <>
      <div className="tool-cards">
        {toolList.map((t) => (
          <button key={t.id} className={`tool-card ${tool === t.id ? 'active' : ''}`} onClick={() => choose(t.id)}>
            <t.icon size={18} />
            <span><strong>{t.label}</strong><span>{t.hint}</span></span>
          </button>
        ))}
      </div>

      <section className="section">
        {files.length === 0 || meta.multi
          ? <DropZone onUploaded={add} onError={setProblem} accept="application/pdf,.pdf" multiple={!!meta.multi}
              hint={meta.multi ? 'Birleştirme sırası listedeki sıradır; sürükleyerek değiştirin' : undefined} />
          : null}
      </section>

      <ProblemNotice problem={problem} />

      {files.length > 0 && (
        <section className="section">
          {tool !== 'pages' && <FileList files={files} setFiles={setFiles} onRemove={remove} sortable={tool === 'merge'} />}
          {tool === 'pages' && <PageOrganizer file={files[0]} onChange={setPages} onRemove={() => remove(files[0].id)} />}
        </section>
      )}

      {files.length > 0 && (
        <section className="card form-section section">
          <h2>{meta.label}</h2>

          {tool === 'split' && (
            <>
              <div className="segmented" style={{ alignSelf: 'flex-start' }}>
                {([['each', 'Her sayfa ayrı'], ['ranges', 'Aralıklar'], ['every', 'Her N sayfada']] as const).map(([m, l]) => (
                  <button key={m} className={opt.splitMode === m ? 'active' : ''} onClick={() => setOpt({ ...opt, splitMode: m })}>{l}</button>
                ))}
              </div>
              {opt.splitMode === 'ranges' && (
                <label className="field"><span className="field-hint">Her aralık ayrı bir dosya olur. Örnek: 1-3, 5, 8-z (z = son sayfa)</span>
                  <input type="text" value={opt.ranges} placeholder="1-3, 5, 8-z" onChange={(e) => setOpt({ ...opt, ranges: e.target.value })} /></label>
              )}
              {opt.splitMode === 'every' && (
                <label className="field"><span className="field-hint">Kaç sayfada bir bölünsün?</span>
                  <input type="number" min={1} value={opt.every} onChange={(e) => setOpt({ ...opt, every: Number(e.target.value) })} /></label>
              )}
            </>
          )}

          {tool === 'pages' && <span className="field-hint">Sürükleyerek sıralayın; döndürme ve silme düğmeleri küçük resmin üzerinde. Sadece istediğiniz sayfaları bırakarak sayfa çıkarabilirsiniz.</span>}

          {tool === 'compress' && (
            <div className="segmented" style={{ alignSelf: 'flex-start' }}>
              {([['low', 'Az (baskı kalitesi)'], ['medium', 'Orta (önerilen)'], ['high', 'Çok (ekran kalitesi)']] as const).map(([m, l]) => (
                <button key={m} className={opt.level === m ? 'active' : ''} onClick={() => setOpt({ ...opt, level: m })}>{l}</button>
              ))}
            </div>
          )}

          {(tool === 'protect' || tool === 'unlock') && (
            <div className="options-grid">
              <label className="field"><span className="field-hint">{tool === 'protect' ? 'Parola' : 'Mevcut parola (kısıtlama varsa boş bırakın)'}</span>
                <input type="password" autoComplete="new-password" value={opt.password} onChange={(e) => setOpt({ ...opt, password: e.target.value })} /></label>
              {tool === 'protect' && (
                <label className="field"><span className="field-hint">Parola (tekrar)</span>
                  <input type="password" autoComplete="new-password" value={opt.password2} onChange={(e) => setOpt({ ...opt, password2: e.target.value })} /></label>
              )}
            </div>
          )}

          {tool === 'watermark' && (
            <div className="options-grid">
              <label className="field"><span className="field-hint">Yazı</span>
                <input type="text" value={watermark.text} onChange={(e) => setWatermark({ ...watermark, text: e.target.value })} /></label>
              <label className="field"><span className="field-hint">Boyut</span>
                <input type="number" min={8} max={300} value={watermark.size} onChange={(e) => setWatermark({ ...watermark, size: Number(e.target.value) })} /></label>
              <label className="field"><span className="field-hint">Saydamlık (%{Math.round(watermark.opacity * 100)})</span>
                <input type="range" min={5} max={80} value={watermark.opacity * 100} onChange={(e) => setWatermark({ ...watermark, opacity: Number(e.target.value) / 100 })} /></label>
              <label className="field"><span className="field-hint">Renk</span>
                <input type="color" className="color-input" value={watermark.color} onChange={(e) => setWatermark({ ...watermark, color: e.target.value })} /></label>
              <label className="check"><input type="checkbox" checked={watermark.diagonal} onChange={(e) => setWatermark({ ...watermark, diagonal: e.target.checked })} /> Çapraz</label>
            </div>
          )}

          {tool === 'numbers' && (
            <div className="options-grid">
              <label className="field"><span className="field-hint">Biçim ({'{n}'} = sayfa, {'{total}'} = toplam)</span>
                <input type="text" value={numbers.format} onChange={(e) => setNumbers({ ...numbers, format: e.target.value })} /></label>
              <label className="field"><span className="field-hint">Konum</span>
                <select className="select" value={numbers.position} onChange={(e) => setNumbers({ ...numbers, position: e.target.value as PageNumberOptions['position'] })}>
                  <option value="bottom-center">Alt orta</option>
                  <option value="bottom-right">Alt sağ</option>
                  <option value="bottom-left">Alt sol</option>
                  <option value="top-right">Üst sağ</option>
                </select></label>
              <label className="field"><span className="field-hint">Boyut</span>
                <input type="number" min={6} max={36} value={numbers.size} onChange={(e) => setNumbers({ ...numbers, size: Number(e.target.value) })} /></label>
              <label className="field"><span className="field-hint">Başlangıç numarası</span>
                <input type="number" min={0} value={numbers.start} onChange={(e) => setNumbers({ ...numbers, start: Number(e.target.value) })} /></label>
              <label className="check"><input type="checkbox" checked={numbers.skipFirst} onChange={(e) => setNumbers({ ...numbers, skipFirst: e.target.checked })} /> Kapak sayfasını atla</label>
            </div>
          )}

          {tool === 'ocr' && (
            <div className="field">
              <span className="field-hint">Belgedeki diller (eksik dil paketi ilk kullanımda indirilir)</span>
              <LangPicker value={opt.langs} onChange={(langs) => setOpt({ ...opt, langs })} />
            </div>
          )}

          {tool === 'pdfa' && <span className="field-hint">PDF/A-2b üretilir. Yazı tipleri gömülür, renkler RGB'ye çevrilir.</span>}
          {tool === 'repair' && <span className="field-hint">Önce qpdf ile yapı onarılır; olmazsa Ghostscript ile PDF yeniden oluşturulur.</span>}
          {tool === 'merge' && files.length < 2 && <span className="field-hint">En az iki PDF ekleyin.</span>}

          <div className="form-footer">
            <button className="btn btn-primary" onClick={run} disabled={!ready || busy}>
              <meta.icon size={16} /> {meta.label}
            </button>
          </div>
        </section>
      )}

      <PageJobs ids={jobIds} title="PDF işleri" />
    </>
  )
}

function FileList({ files, setFiles, onRemove, sortable }: {
  files: UploadInfo[]; setFiles: (f: UploadInfo[]) => void; onRemove: (id: string) => void; sortable: boolean
}) {
  const [dragIndex, setDragIndex] = useState<number | null>(null)
  return (
    <div className="card list">
      {files.map((f, i) => (
        <div key={f.id} className={`file-row ${dragIndex === i ? 'dragging' : ''}`} draggable={sortable}
          onDragStart={() => setDragIndex(i)} onDragEnd={() => setDragIndex(null)}
          onDragOver={(e) => {
            e.preventDefault()
            if (dragIndex === null || dragIndex === i) return
            const next = [...files]
            const [x] = next.splice(dragIndex, 1)
            next.splice(i, 0, x)
            setFiles(next)
            setDragIndex(i)
          }}>
          {sortable && <span className="handle muted">{i + 1}</span>}
          <div className="file-row-main">
            <span className="file-name">{f.name}</span>
            <span className="file-note">{formatSize(f.size)}</span>
          </div>
          <button className="icon-btn" aria-label="Listeden çıkar" onClick={() => onRemove(f.id)}><X size={16} /></button>
        </div>
      ))}
    </div>
  )
}

/** Sayfa küçük resimleri: sürükleyerek sıralama, döndürme, silme. */
function PageOrganizer({ file, onChange, onRemove }: { file: UploadInfo; onChange: (p: { page: number; rotate: number }[]) => void; onRemove: () => void }) {
  const [doc, setDoc] = useState<PDFDocumentProxy | null>(null)
  const [items, setItems] = useState<{ page: number; rotate: number }[]>([])
  const [dragIndex, setDragIndex] = useState<number | null>(null)
  const [problem, setProblem] = useState<Problem>(null)

  useEffect(() => {
    let d: PDFDocumentProxy | null = null
    openPdf(`/api/uploads/${file.id}/content`).then((x) => {
      d = x
      setDoc(x)
      setItems(Array.from({ length: x.numPages }, (_, i) => ({ page: i + 1, rotate: 0 })))
    }, (e) => setProblem(errorOf(e, 'PDF açılamadı. Parolalıysa önce şifreyi kaldırın.')))
    return () => { d?.loadingTask.destroy() }
  }, [file.id])

  useEffect(() => { onChange(items) }, [items])

  const update = (i: number, patch: Partial<{ rotate: number }>) => setItems(items.map((x, j) => (j === i ? { ...x, ...patch } : x)))

  return (
    <div className="card form-section">
      <div className="row">
        <strong className="grow">{file.name}</strong>
        <span className="muted">{items.length}{doc && items.length !== doc.numPages ? ` / ${doc.numPages}` : ''} sayfa</span>
        {doc && <button className="btn btn-sm btn-ghost" onClick={() => setItems(Array.from({ length: doc.numPages }, (_, i) => ({ page: i + 1, rotate: 0 })))}><RotateCcw size={14} /> Sıfırla</button>}
        <button className="icon-btn" aria-label="Dosyayı kaldır" onClick={onRemove}><X size={16} /></button>
      </div>
      <ProblemNotice problem={problem} />
      <div className="page-grid">
        {doc && items.map((item, i) => (
          <div key={`${item.page}-${i}`} className={`page-tile ${dragIndex === i ? 'dragging' : ''}`} draggable
            onDragStart={() => setDragIndex(i)} onDragEnd={() => setDragIndex(null)}
            onDragOver={(e) => {
              e.preventDefault()
              if (dragIndex === null || dragIndex === i) return
              const next = [...items]
              const [x] = next.splice(dragIndex, 1)
              next.splice(i, 0, x)
              setItems(next)
              setDragIndex(i)
            }}>
            <div className="page-thumb" style={{ transform: `rotate(${item.rotate}deg)` }}>
              <Thumb doc={doc} page={item.page} />
            </div>
            <div className="page-tile-bar">
              <span>{item.page}</span>
              <button className="icon-btn" title="Sola döndür" aria-label="Sola döndür" onClick={() => update(i, { rotate: item.rotate - 90 })}><RotateCcw size={14} /></button>
              <button className="icon-btn" title="Sağa döndür" aria-label="Sağa döndür" onClick={() => update(i, { rotate: item.rotate + 90 })}><RotateCw size={14} /></button>
              <button className="icon-btn" title="Sayfayı çıkar" aria-label="Sayfayı çıkar" disabled={items.length === 1}
                onClick={() => setItems(items.filter((_, j) => j !== i))}><Trash2 size={14} /></button>
            </div>
          </div>
        ))}
      </div>
    </div>
  )
}

function Thumb({ doc, page }: { doc: PDFDocumentProxy; page: number }) {
  const canvas = useRef<HTMLCanvasElement>(null)
  useEffect(() => {
    let cancelled = false
    const el = canvas.current!
    const observer = new IntersectionObserver(([e]) => {
      if (!e.isIntersecting) return
      observer.disconnect()
      doc.getPage(page).then((p) => {
        if (cancelled) return
        const v = p.getViewport({ scale: 1 })
        return renderPage(p, el, 130 / Math.max(v.width, v.height))
      })
    }, { rootMargin: '300px' })
    observer.observe(el)
    return () => { cancelled = true; observer.disconnect() }
  }, [doc, page])
  return <canvas ref={canvas} />
}

