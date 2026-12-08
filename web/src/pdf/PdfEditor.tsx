import { useCallback, useEffect, useRef, useState } from 'react'
import {
  Bold, Download, EyeOff, Highlighter, ImagePlus, MousePointer2, MoveUpRight, PenLine, Redo2, Save, Signature, Square,
  StickyNote, Strikethrough, TextCursorInput, Trash2, Type, Underline, Undo2, X, ZoomIn, ZoomOut, type LucideIcon,
} from 'lucide-react'
import { api, errorOf, type Problem } from '../api'
import { ProblemNotice } from '../components/Problem'
import { PageJobs } from '../components/PageJobs'
import { openPdf, pageSize, renderPage, type PDFDocumentProxy } from './pdfjs'
import {
  applyRedactions, arrowHead, ASCENT, buildPdf, downloadBytes, isEncrypted, LINE_HEIGHT, readFields, saveToOutput, textBox,
  textLines, type Box, type FieldInfo, type Obj,
} from './edits'
import { imageFileToDataUrl, SignaturePad } from './SignaturePad'

type Tool = 'select' | 'text' | 'replace' | 'highlight' | 'underline' | 'strike' | 'draw' | 'rect' | 'arrow' | 'note' | 'redact'

const tools: { id: Tool; label: string; icon: LucideIcon; group: number }[] = [
  { id: 'select', label: 'Seç ve taşı', icon: MousePointer2, group: 0 },
  { id: 'text', label: 'Metin ekle', icon: Type, group: 0 },
  { id: 'replace', label: 'Metni değiştir (üstünü örtüp yeniden yaz)', icon: TextCursorInput, group: 0 },
  { id: 'highlight', label: 'Vurgula', icon: Highlighter, group: 1 },
  { id: 'underline', label: 'Altını çiz', icon: Underline, group: 1 },
  { id: 'strike', label: 'Üstünü çiz', icon: Strikethrough, group: 1 },
  { id: 'draw', label: 'Serbest çizim', icon: PenLine, group: 2 },
  { id: 'rect', label: 'Dikdörtgen', icon: Square, group: 2 },
  { id: 'arrow', label: 'Ok', icon: MoveUpRight, group: 2 },
  { id: 'note', label: 'Yapışkan not', icon: StickyNote, group: 2 },
  { id: 'redact', label: 'Karart (kalıcı olarak siler)', icon: EyeOff, group: 3 },
]

const NOTE_SIZE = 18

let counter = 0
const newId = () => `o${Date.now().toString(36)}${counter++}`

function bbox(o: Obj): Box {
  switch (o.kind) {
    case 'text': return textBox(o)
    case 'note': return { x: o.x, y: o.y, w: NOTE_SIZE, h: NOTE_SIZE }
    case 'ink': {
      const xs = o.points.map((p) => p[0])
      const ys = o.points.map((p) => p[1])
      return { x: Math.min(...xs), y: Math.min(...ys), w: Math.max(...xs) - Math.min(...xs), h: Math.max(...ys) - Math.min(...ys) }
    }
    case 'arrow': return { x: Math.min(o.x1, o.x2), y: Math.min(o.y1, o.y2), w: Math.abs(o.x2 - o.x1), h: Math.abs(o.y2 - o.y1) }
    default: return { x: o.x, y: o.y, w: o.w, h: o.h }
  }
}

function moved(o: Obj, dx: number, dy: number): Obj {
  switch (o.kind) {
    case 'ink': return { ...o, points: o.points.map(([x, y]) => [x + dx, y + dy] as [number, number]) }
    case 'arrow': return { ...o, x1: o.x1 + dx, y1: o.y1 + dy, x2: o.x2 + dx, y2: o.y2 + dy }
    default: return { ...o, x: o.x + dx, y: o.y + dy } as Obj
  }
}

/** Sürüklemeyle oluşturulan kutuyu normalize eder (sağdan sola çizilse de). */
function normBox(ax: number, ay: number, bx: number, by: number): Box {
  return { x: Math.min(ax, bx), y: Math.min(ay, by), w: Math.abs(bx - ax), h: Math.abs(by - ay) }
}

type Drag =
  | { mode: 'create'; id: string; start: [number, number] }
  | { mode: 'move'; id: string; start: [number, number]; orig: Obj; changed: boolean }
  | { mode: 'resize'; id: string; start: [number, number]; orig: Obj }

interface Placing { src: string; w: number; h: number }

export function PdfEditor({ file, onClose }: { file: File; onClose: () => void }) {
  const [bytes, setBytes] = useState<ArrayBuffer | null>(null)
  const [doc, setDoc] = useState<PDFDocumentProxy | null>(null)
  const [sizes, setSizes] = useState<{ width: number; height: number }[]>([])
  const [zoom, setZoom] = useState(1.25)
  const [objs, setObjs] = useState<Obj[]>([])
  const objsRef = useRef(objs)
  objsRef.current = objs
  const history = useRef<{ past: Obj[][]; future: Obj[][] }>({ past: [], future: [] })
  const [tool, setTool] = useState<Tool>('select')
  const [selected, setSelected] = useState<string | null>(null)
  const [editing, setEditing] = useState<string | null>(null)
  const [style, setStyle] = useState({ color: '#c62828', font: 'Arial', size: 14, bold: false, width: 2 })
  const [fonts, setFonts] = useState<string[]>(['Arial'])
  const [fields, setFields] = useState<FieldInfo[]>([])
  const [fieldsDirty, setFieldsDirty] = useState(false)
  const [placing, setPlacing] = useState<Placing | null>(null)
  const [signing, setSigning] = useState(false)
  const [problem, setProblem] = useState<Problem>(null)
  const [busy, setBusy] = useState<string | null>(null)
  const [jobIds, setJobIds] = useState<string[]>([])
  const [current, setCurrent] = useState(0)
  const [, setTick] = useState(0)
  const drag = useRef<Drag | null>(null)
  const pagesBox = useRef<HTMLDivElement>(null)
  const pageEls = useRef<(HTMLDivElement | null)[]>([])
  const imageInput = useRef<HTMLInputElement>(null)

  const stem = file.name.replace(/\.pdf$/i, '')

  // ---- Yükleme ----
  useEffect(() => {
    let cancelled = false
    let opened: PDFDocumentProxy | null = null
    ;(async () => {
      try {
        const data = await file.arrayBuffer()
        if (await isEncrypted(data)) {
          setProblem({ message: 'Bu PDF parolalı veya kısıtlı. Önce Araçlar sekmesindeki "Şifreyi kaldır" ile açın, sonra düzenleyin.' })
          return
        }
        opened = await openPdf(data)
        const list = []
        for (let i = 1; i <= opened.numPages; i++) list.push(pageSize(await opened.getPage(i)))
        if (cancelled) return
        setBytes(data)
        setDoc(opened)
        setSizes(list)
        setFields(await readFields(data))
      } catch (e) {
        setProblem(errorOf(e, 'PDF açılamadı. Dosya bozuk olabilir; Araçlar sekmesindeki "Onar" ile deneyin.'))
      }
    })()
    api<string[]>('/api/fonts').then((f) => f.length && setFonts(f), () => {})
    return () => {
      cancelled = true
      opened?.loadingTask.destroy()
    }
  }, [file])

  // Görünen sayfayı takip et (küçük resimlerde vurgulamak için).
  useEffect(() => {
    if (!doc) return
    const observer = new IntersectionObserver((entries) => {
      for (const e of entries) if (e.isIntersecting) setCurrent(Number((e.target as HTMLElement).dataset.page))
    }, { root: pagesBox.current, threshold: 0.5 })
    pageEls.current.forEach((el) => el && observer.observe(el))
    return () => observer.disconnect()
  }, [doc, sizes.length])

  // ---- Geçmiş ----
  const commit = useCallback((next: Obj[]) => {
    history.current.past.push(objsRef.current)
    history.current.future = []
    setObjs(next)
  }, [])

  const undo = useCallback(() => {
    const prev = history.current.past.pop()
    if (!prev) return
    history.current.future.push(objsRef.current)
    setObjs(prev)
    setEditing(null)
  }, [])

  const redo = useCallback(() => {
    const next = history.current.future.pop()
    if (!next) return
    history.current.past.push(objsRef.current)
    setObjs(next)
  }, [])

  const remove = useCallback((id: string) => {
    commit(objsRef.current.filter((o) => o.id !== id))
    setSelected(null)
    setEditing(null)
  }, [commit])

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.target as HTMLElement).closest('input, textarea, select')) return
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'z') { e.preventDefault(); e.shiftKey ? redo() : undo() }
      else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'y') { e.preventDefault(); redo() }
      else if ((e.key === 'Delete' || e.key === 'Backspace') && selected) { e.preventDefault(); remove(selected) }
      else if (e.key === 'Escape') { setSelected(null); setPlacing(null); setTool('select') }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [selected, undo, redo, remove])

  const selectedObj = objs.find((o) => o.id === selected) ?? null

  // Stil değişikliği seçili nesneye de uygulanır.
  const changeStyle = (patch: Partial<typeof style>) => {
    setStyle((s) => ({ ...s, ...patch }))
    if (!selectedObj) return
    const o = selectedObj as unknown as Record<string, unknown>
    const applicable = Object.fromEntries(Object.entries(patch).filter(([k]) => k in o && !(k === 'width' && selectedObj.kind === 'image')))
    if (Object.keys(applicable).length) commit(objs.map((x) => (x.id === selected ? ({ ...x, ...applicable } as Obj) : x)))
  }

  // ---- İşaretçi ----
  const pointOf = (e: React.PointerEvent): [number, number] => {
    const r = (e.currentTarget as SVGElement).getBoundingClientRect()
    return [(e.clientX - r.left) / zoom, (e.clientY - r.top) / zoom]
  }

  const onDown = (page: number, e: React.PointerEvent<SVGSVGElement>) => {
    if (e.button !== 0) return
    // Fare uyumluluk olaylarını engelle: yoksa mousedown yeni açılan metin kutusundan odağı alır.
    e.preventDefault()
    const [x, y] = pointOf(e)
    const target = (e.target as Element).closest('[data-id]') as HTMLElement | null
    const handle = (e.target as Element).closest('[data-handle]') as HTMLElement | null
    e.currentTarget.setPointerCapture(e.pointerId)
    if (editing) setEditing(null)

    if (placing) {
      const id = newId()
      commit([...objs, { id, page, kind: 'image', src: placing.src, x: x - placing.w / 2, y: y - placing.h / 2, w: placing.w, h: placing.h }])
      setPlacing(null)
      setSelected(id)
      setTool('select')
      return
    }

    if (tool === 'select') {
      if (handle && selectedObj) {
        drag.current = { mode: 'resize', id: selectedObj.id, start: [x, y], orig: selectedObj }
        history.current.past.push(objs)
        history.current.future = []
        return
      }
      const id = target?.dataset.id ?? null
      setSelected(id)
      const orig = objs.find((o) => o.id === id)
      if (orig) drag.current = { mode: 'move', id: orig.id, start: [x, y], orig, changed: false }
      return
    }

    const id = newId()
    const base = { id, page }
    let created: Obj
    switch (tool) {
      case 'text':
        created = { ...base, kind: 'text', x, y: y - style.size * 0.6, text: '', size: style.size, color: style.color, font: style.font, bold: style.bold }
        commit([...objs, created])
        setSelected(id)
        setEditing(id)
        setTool('select')
        return
      case 'note':
        created = { ...base, kind: 'note', x: x - NOTE_SIZE / 2, y: y - NOTE_SIZE / 2, text: '' }
        commit([...objs, created])
        setSelected(id)
        setEditing(id)
        setTool('select')
        return
      case 'draw':
        created = { ...base, kind: 'ink', points: [[x, y]], color: style.color, width: style.width }
        break
      case 'arrow':
        created = { ...base, kind: 'arrow', x1: x, y1: y, x2: x, y2: y, color: style.color, width: style.width }
        break
      case 'replace':
        created = { ...base, kind: 'whiteout', x, y, w: 0, h: 0 }
        break
      case 'redact':
        created = { ...base, kind: 'redact', x, y, w: 0, h: 0 }
        break
      case 'rect':
        created = { ...base, kind: 'rect', x, y, w: 0, h: 0, color: style.color, width: style.width }
        break
      default: // highlight / underline / strike
        created = { ...base, kind: 'mark', style: tool, x, y, w: 0, h: 0, color: tool === 'highlight' ? '#ffeb3b' : style.color }
    }
    history.current.past.push(objs)
    history.current.future = []
    setObjs([...objs, created])
    drag.current = { mode: 'create', id, start: [x, y] }
  }

  const onMove = (e: React.PointerEvent<SVGSVGElement>) => {
    const d = drag.current
    if (!d) return
    const [x, y] = pointOf(e)
    setObjs((list) => list.map((o) => {
      if (o.id !== d.id) return o
      if (d.mode === 'move') {
        d.changed = true
        return moved(d.orig, x - d.start[0], y - d.start[1])
      }
      if (d.mode === 'resize') {
        const b = bbox(d.orig)
        let w = Math.max(6, b.w + (x - d.start[0]))
        let h = Math.max(6, b.h + (y - d.start[1]))
        if (d.orig.kind === 'image') h = (w * b.h) / b.w
        if (d.orig.kind === 'text') return { ...d.orig, size: Math.max(4, Math.round(d.orig.size * (h / b.h))) }
        if ('w' in d.orig) return { ...d.orig, w, h } as Obj
        if (d.orig.kind === 'ink' && b.w > 0 && b.h > 0) {
          w = w / b.w
          h = h / b.h
          return { ...d.orig, points: d.orig.points.map(([px, py]) => [b.x + (px - b.x) * w, b.y + (py - b.y) * h] as [number, number]) }
        }
        return o
      }
      // create
      if (o.kind === 'ink') return { ...o, points: [...o.points, [x, y]] }
      if (o.kind === 'arrow') return { ...o, x2: x, y2: y }
      if (o.kind === 'mark' && o.style !== 'highlight') {
        // Çizgi işaretleri: yükseklik satır yüksekliği gibi davranır.
        const b = normBox(d.start[0], d.start[1], x, y)
        return { ...o, ...b, h: Math.max(b.h, 10) }
      }
      return { ...o, ...normBox(d.start[0], d.start[1], x, y) } as Obj
    }))
  }

  const onUp = () => {
    const d = drag.current
    drag.current = null
    if (!d) return
    if (d.mode === 'move' && !d.changed) return
    if (d.mode !== 'create') return
    const o = objsRef.current.find((x) => x.id === d.id)
    if (!o) return
    const b = bbox(o)
    const tiny = o.kind === 'ink' ? o.points.length < 2 : o.kind === 'arrow' ? Math.hypot(b.w, b.h) < 6 : b.w < 4 || b.h < 4
    if (tiny) {
      history.current.past.pop()
      setObjs(objsRef.current.filter((x) => x.id !== d.id))
      return
    }
    if (o.kind === 'whiteout') {
      // Örtünün içine, kutuya sığan boyutta yeni metin.
      const size = Math.max(6, Math.min(72, Math.round(b.h / LINE_HEIGHT)))
      const id = newId()
      setObjs([...objsRef.current, {
        id, page: o.page, kind: 'text', x: b.x + 1, y: b.y + (b.h - size * LINE_HEIGHT) / 2, text: '', size,
        color: '#000000', font: style.font, bold: style.bold,
      }])
      setSelected(id)
      setEditing(id)
      setTool('select')
    }
  }

  // ---- Metin düzenleme ----
  const editObj = objs.find((o) => o.id === editing) ?? null
  const editStart = useRef<string | null>(null)
  useEffect(() => {
    if (editing && editStart.current !== editing) editStart.current = editing
    if (!editing && editStart.current) {
      // Boş kalan metin/not silinir.
      const id = editStart.current
      editStart.current = null
      const o = objsRef.current.find((x) => x.id === id)
      if (o && (o.kind === 'text' || o.kind === 'note') && !o.text.trim()) setObjs(objsRef.current.filter((x) => x.id !== id))
    }
  }, [editing])

  const setText = (text: string) => setObjs((list) => list.map((o) => (o.id === editing && 'text' in o ? { ...o, text } : o)))

  // ---- Görsel ve imza ----
  const startPlacing = (src: string, maxW: number) => {
    const img = new Image()
    img.onload = () => {
      const w = Math.min(maxW, img.width)
      setPlacing({ src, w, h: (w * img.height) / img.width })
      setTool('select')
      setSelected(null)
    }
    img.src = src
  }

  // ---- Kaydetme ----
  const produce = async () => {
    const visible = objs.filter((o) => o.kind !== 'redact')
    const redacts = objs.filter((o): o is Extract<Obj, { kind: 'redact' }> => o.kind === 'redact')
    let out = await buildPdf(bytes!, visible, fieldsDirty ? fields : [], style.font)
    if (redacts.length > 0) out = await applyRedactions(out, redacts)
    return out
  }

  const save = async (mode: 'output' | 'download') => {
    setEditing(null)
    setBusy(mode)
    setProblem(null)
    try {
      const out = await produce()
      const name = `${stem} (düzenlendi).pdf`
      if (mode === 'download') downloadBytes(out, name)
      else {
        const id = await saveToOutput(out, name)
        setJobIds((p) => [id, ...p])
      }
    } catch (e) {
      setProblem(errorOf(e, 'PDF kaydedilemedi.'))
    } finally {
      setBusy(null)
    }
  }

  const scrollTo = (i: number) => pageEls.current[i]?.scrollIntoView({ behavior: 'smooth', block: 'start' })
  const hasRedactions = objs.some((o) => o.kind === 'redact')
  const changed = objs.length > 0 || fieldsDirty

  const cursor = placing ? 'copy' : tool === 'select' ? 'default' : 'crosshair'

  return (
    <div className="editor">
      <div className="editor-toolbar">
        <div className="editor-title" title={file.name}>
          <button className="icon-btn" onClick={onClose} title="Kapat" aria-label="Düzenleyiciyi kapat"><X size={16} /></button>
          <span>{file.name}</span>
        </div>

        <div className="tool-group">
          {tools.map((t, i) => (
            <span key={t.id} style={{ display: 'contents' }}>
              {i > 0 && tools[i - 1].group !== t.group && <span className="tool-sep" />}
              <button className={`tool-btn ${tool === t.id && !placing ? 'active' : ''}`} title={t.label} aria-label={t.label}
                onClick={() => { setTool(t.id); setPlacing(null); if (t.id !== 'select') setSelected(null) }}>
                <t.icon size={17} />
              </button>
            </span>
          ))}
          <span className="tool-sep" />
          <button className="tool-btn" title="Görsel ekle" aria-label="Görsel ekle" onClick={() => imageInput.current?.click()}><ImagePlus size={17} /></button>
          <button className="tool-btn" title="İmza ekle" aria-label="İmza ekle" onClick={() => setSigning(true)}><Signature size={17} /></button>
          <input ref={imageInput} type="file" accept="image/*" hidden
            onChange={async (e) => { const f = e.target.files?.[0]; e.target.value = ''; if (f) startPlacing(await imageFileToDataUrl(f), 220) }} />
        </div>

        <div className="tool-group">
          <input type="color" className="color-input" value={style.color} title="Renk" aria-label="Renk" onChange={(e) => changeStyle({ color: e.target.value })} />
          <select className="select select-sm" value={style.font} aria-label="Yazı tipi" onChange={(e) => changeStyle({ font: e.target.value })}>
            {fonts.map((f) => <option key={f} value={f}>{f}</option>)}
          </select>
          <input type="number" className="input-sm num-sm" min={4} max={144} value={style.size} title="Yazı boyutu" aria-label="Yazı boyutu"
            onChange={(e) => changeStyle({ size: Number(e.target.value) || 12 })} />
          <button className={`tool-btn ${style.bold ? 'active' : ''}`} title="Kalın" aria-label="Kalın" onClick={() => changeStyle({ bold: !style.bold })}><Bold size={16} /></button>
          <select className="select select-sm" value={style.width} title="Çizgi kalınlığı" aria-label="Çizgi kalınlığı" onChange={(e) => changeStyle({ width: Number(e.target.value) })}>
            {[1, 2, 3, 5, 8].map((w) => <option key={w} value={w}>{w} pt</option>)}
          </select>
        </div>

        <div className="tool-group">
          <button className="tool-btn" title="Geri al (Ctrl+Z)" aria-label="Geri al" onClick={() => { undo(); setTick((t) => t + 1) }} disabled={history.current.past.length === 0}><Undo2 size={17} /></button>
          <button className="tool-btn" title="Yinele (Ctrl+Y)" aria-label="Yinele" onClick={() => { redo(); setTick((t) => t + 1) }} disabled={history.current.future.length === 0}><Redo2 size={17} /></button>
          {selected && <button className="tool-btn" title="Seçileni sil (Delete)" aria-label="Seçileni sil" onClick={() => remove(selected)}><Trash2 size={17} /></button>}
          <span className="tool-sep" />
          <button className="tool-btn" title="Uzaklaştır" aria-label="Uzaklaştır" onClick={() => setZoom((z) => Math.max(0.5, +(z - 0.25).toFixed(2)))}><ZoomOut size={17} /></button>
          <span className="zoom-label">%{Math.round(zoom * 100)}</span>
          <button className="tool-btn" title="Yakınlaştır" aria-label="Yakınlaştır" onClick={() => setZoom((z) => Math.min(4, +(z + 0.25).toFixed(2)))}><ZoomIn size={17} /></button>
        </div>

        <div className="tool-group" style={{ marginLeft: 'auto' }}>
          <button className="btn btn-sm" onClick={() => save('download')} disabled={!bytes || busy !== null || !changed}><Download size={14} /> İndir</button>
          <button className="btn btn-sm btn-primary" onClick={() => save('output')} disabled={!bytes || busy !== null || !changed}>
            <Save size={14} /> {busy ? 'Kaydediliyor…' : 'Kaydet'}
          </button>
        </div>
      </div>

      {(placing || hasRedactions || problem) && (
        <div className="editor-notices">
          <ProblemNotice problem={problem} />
          {placing && <div className="notice notice-info">Yerleştirmek için sayfada bir yere tıklayın. Esc ile vazgeçin.</div>}
          {hasRedactions && <div className="notice notice-warn">Karartılan sayfalar kaydederken görüntüye çevrilir; o sayfalardaki metin seçilemez hale gelir, alttaki içerik dosyadan tamamen silinir.</div>}
        </div>
      )}

      <div className="editor-body">
        <div className="thumbs">
          {doc && sizes.map((_, i) => (
            <button key={i} className={`thumb ${current === i ? 'active' : ''}`} onClick={() => scrollTo(i)} aria-label={`Sayfa ${i + 1}`}>
              <LazyPage doc={doc} index={i} scale={110 / sizes[i].width} root={null} />
              <span>{i + 1}</span>
            </button>
          ))}
        </div>

        <div className="pages" ref={pagesBox}>
          {doc && sizes.map((size, i) => (
            <div key={i} className="page-wrap" data-page={i} ref={(el) => { pageEls.current[i] = el }}
              style={{ width: size.width * zoom, height: size.height * zoom }}>
              <LazyPage doc={doc} index={i} scale={zoom} root={pagesBox.current} className="page-canvas" />
              <svg className="overlay" viewBox={`0 0 ${size.width} ${size.height}`} style={{ cursor }}
                onPointerDown={(e) => onDown(i, e)} onPointerMove={onMove} onPointerUp={onUp} onPointerCancel={onUp}>
                {objs.filter((o) => o.page === i).map((o) => (
                  <ObjView key={o.id} o={o} hidden={o.id === editing && o.kind === 'text'} selectable={tool === 'select' && !placing} />
                ))}
                {selectedObj && selectedObj.page === i && !editing && <Selection o={selectedObj} zoom={zoom} />}
              </svg>
              {editObj && editObj.page === i && (
                <TextEditor o={editObj} zoom={zoom} onChange={setText} onDone={() => setEditing(null)} />
              )}
            </div>
          ))}
        </div>

        {fields.length > 0 && (
          <aside className="editor-side">
            <h3>Form alanları</h3>
            {fields.map((f, i) => (
              <label key={f.name} className="field">
                <span className="field-hint">{f.name}</span>
                {f.type === 'check' ? (
                  <input type="checkbox" checked={f.value} onChange={(e) => { setFields(fields.map((x, j) => (j === i ? { ...f, value: e.target.checked } : x))); setFieldsDirty(true) }} />
                ) : f.type === 'choice' ? (
                  <select className="select" value={f.value} onChange={(e) => { setFields(fields.map((x, j) => (j === i ? { ...f, value: e.target.value } : x))); setFieldsDirty(true) }}>
                    <option value="">—</option>
                    {f.options.map((o) => <option key={o} value={o}>{o}</option>)}
                  </select>
                ) : f.multiline ? (
                  <textarea className="textarea" rows={3} value={f.value} onChange={(e) => { setFields(fields.map((x, j) => (j === i ? { ...f, value: e.target.value } : x))); setFieldsDirty(true) }} />
                ) : (
                  <input type="text" value={f.value} onChange={(e) => { setFields(fields.map((x, j) => (j === i ? { ...f, value: e.target.value } : x))); setFieldsDirty(true) }} />
                )}
              </label>
            ))}
          </aside>
        )}
      </div>

      {jobIds.length > 0 && <div className="editor-jobs"><PageJobs ids={jobIds} title="Kaydedilenler" /></div>}

      {signing && <SignaturePad onClose={() => setSigning(false)} onPick={(src) => { setSigning(false); startPlacing(src, 160) }} />}
    </div>
  )
}

/** Görünür olunca (ve ölçek değişince) sayfayı çizer. */
function LazyPage({ doc, index, scale, root, className }: { doc: PDFDocumentProxy; index: number; scale: number; root: Element | null; className?: string }) {
  const canvas = useRef<HTMLCanvasElement>(null)
  const [visible, setVisible] = useState(false)

  useEffect(() => {
    const el = canvas.current!.parentElement!
    const observer = new IntersectionObserver(([e]) => e.isIntersecting && setVisible(true), { root, rootMargin: '600px' })
    observer.observe(el)
    return () => observer.disconnect()
  }, [root])

  useEffect(() => {
    if (!visible) return
    let cancelled = false
    doc.getPage(index + 1).then((page) => { if (!cancelled) return renderPage(page, canvas.current!, scale) })
    return () => { cancelled = true }
  }, [visible, doc, index, scale])

  return <canvas ref={canvas} className={className} />
}

function ObjView({ o, hidden, selectable }: { o: Obj; hidden: boolean; selectable: boolean }) {
  const common = { 'data-id': o.id, style: { pointerEvents: selectable ? 'auto' : 'none', cursor: selectable ? 'move' : undefined } } as const
  switch (o.kind) {
    case 'whiteout':
      return <rect {...common} x={o.x} y={o.y} width={o.w} height={o.h} fill="#fff" />
    case 'redact':
      return <rect {...common} x={o.x} y={o.y} width={o.w} height={o.h} fill="#000" fillOpacity={0.82} stroke="#e53935" strokeDasharray="4 3" strokeWidth={1} />
    case 'image':
      return <image {...common} href={o.src} x={o.x} y={o.y} width={o.w} height={o.h} preserveAspectRatio="none" />
    case 'mark':
      return (
        <g {...common}>
          <rect x={o.x} y={o.y} width={o.w} height={o.h} fill={o.style === 'highlight' ? o.color : 'transparent'} fillOpacity={o.style === 'highlight' ? 0.4 : 1}
            style={{ mixBlendMode: 'multiply' }} />
          {o.style !== 'highlight' && (
            <line x1={o.x} x2={o.x + o.w} y1={o.style === 'underline' ? o.y + o.h - 1 : o.y + o.h / 2} y2={o.style === 'underline' ? o.y + o.h - 1 : o.y + o.h / 2}
              stroke={o.color} strokeWidth={Math.max(1, o.h / 14)} />
          )}
        </g>
      )
    case 'rect':
      return <rect {...common} x={o.x} y={o.y} width={o.w} height={o.h} fill="transparent" stroke={o.color} strokeWidth={o.width} />
    case 'ink': {
      const pts = o.points.map((p) => p.join(',')).join(' ')
      return (
        <g {...common}>
          <polyline points={pts} fill="none" stroke="transparent" strokeWidth={o.width + 8} />
          <polyline points={pts} fill="none" stroke={o.color} strokeWidth={o.width} strokeLinecap="round" strokeLinejoin="round" />
        </g>
      )
    }
    case 'arrow':
      return (
        <g {...common} stroke={o.color} strokeWidth={o.width} strokeLinecap="round" fill="none">
          <line x1={o.x1} y1={o.y1} x2={o.x2} y2={o.y2} stroke="transparent" strokeWidth={o.width + 8} />
          <line x1={o.x1} y1={o.y1} x2={o.x2} y2={o.y2} />
          <polyline points={[arrowHead(o)[0], [o.x2, o.y2], arrowHead(o)[1]].map((p) => p.join(',')).join(' ')} />
        </g>
      )
    case 'note':
      return (
        <g {...common}>
          <title>{o.text}</title>
          <rect x={o.x} y={o.y} width={NOTE_SIZE} height={NOTE_SIZE} rx={3} fill="#ffd54f" stroke="#c49000" />
          <line x1={o.x + 4} x2={o.x + 14} y1={o.y + 6.5} y2={o.y + 6.5} stroke="#7a5a00" />
          <line x1={o.x + 4} x2={o.x + 14} y1={o.y + 10} y2={o.y + 10} stroke="#7a5a00" />
          <line x1={o.x + 4} x2={o.x + 10} y1={o.y + 13.5} y2={o.y + 13.5} stroke="#7a5a00" />
        </g>
      )
    case 'text': {
      if (hidden) return null
      const b = textBox(o)
      return (
        <g {...common}>
          <rect x={b.x} y={b.y} width={b.w} height={b.h} fill="transparent" />
          <text fontFamily={o.font} fontSize={o.size} fontWeight={o.bold ? 700 : 400} fill={o.color} style={{ whiteSpace: 'pre' }}>
            {textLines(o.text).map((line, i) => (
              <tspan key={i} x={o.x} y={o.y + o.size * ASCENT + i * o.size * LINE_HEIGHT}>{line || ' '}</tspan>
            ))}
          </text>
        </g>
      )
    }
  }
}

function Selection({ o, zoom }: { o: Obj; zoom: number }) {
  const b = bbox(o)
  const pad = 3 / zoom
  const handle = 8 / zoom
  const resizable = o.kind !== 'note' && o.kind !== 'arrow'
  return (
    <g pointerEvents="none">
      <rect x={b.x - pad} y={b.y - pad} width={b.w + pad * 2} height={b.h + pad * 2} fill="none" stroke="#5b4ff5" strokeWidth={1 / zoom} strokeDasharray={`${4 / zoom} ${3 / zoom}`} />
      {resizable && (
        <rect data-handle="1" pointerEvents="auto" style={{ cursor: 'nwse-resize' }}
          x={b.x + b.w + pad - handle / 2} y={b.y + b.h + pad - handle / 2} width={handle} height={handle} fill="#fff" stroke="#5b4ff5" strokeWidth={1.5 / zoom} />
      )}
    </g>
  )
}

function TextEditor({ o, zoom, onChange, onDone }: { o: Obj; zoom: number; onChange: (t: string) => void; onDone: () => void }) {
  const ref = useRef<HTMLTextAreaElement>(null)
  useEffect(() => {
    const id = requestAnimationFrame(() => ref.current?.focus())
    return () => cancelAnimationFrame(id)
  }, [])
  const keys = (e: React.KeyboardEvent) => {
    if (e.key === 'Escape' || (e.key === 'Enter' && (e.ctrlKey || e.metaKey))) { e.preventDefault(); onDone() }
  }

  if (o.kind === 'note') {
    return (
      <div className="note-editor" style={{ left: (o.x + NOTE_SIZE + 4) * zoom, top: o.y * zoom }}>
        <textarea ref={ref} rows={4} value={o.text} placeholder="Not…" onChange={(e) => onChange(e.target.value)} onBlur={onDone} onKeyDown={keys} />
        <span className="field-hint">Ctrl+Enter ile bitir</span>
      </div>
    )
  }
  if (o.kind !== 'text') return null
  const lines = textLines(o.text)
  const cols = Math.max(4, ...lines.map((l) => l.length + 1))
  return (
    <textarea ref={ref} className="text-editor" value={o.text} placeholder="Metin" rows={lines.length} onChange={(e) => onChange(e.target.value)}
      onBlur={onDone} onKeyDown={keys} spellCheck={false}
      style={{
        left: o.x * zoom - 2, top: o.y * zoom - 2, fontFamily: o.font, fontSize: o.size * zoom, fontWeight: o.bold ? 700 : 400,
        color: o.color, lineHeight: LINE_HEIGHT, width: `calc(${cols}ch + 8px)`,
      }} />
  )
}

