import { useEffect, useRef, useState } from 'react'
import { Trash2, Upload, X } from 'lucide-react'

const STORE = 'omnia.signatures'

export function loadSignatures(): string[] {
  try {
    return JSON.parse(localStorage.getItem(STORE) ?? '[]')
  } catch {
    return []
  }
}

function storeSignatures(list: string[]) {
  localStorage.setItem(STORE, JSON.stringify(list.slice(0, 6)))
}

/** Saydam kenarları kırpar; imza sayfaya yerleşirken gereksiz boşluk kalmasın. */
function trim(canvas: HTMLCanvasElement): string {
  const ctx = canvas.getContext('2d')!
  const { width, height } = canvas
  const data = ctx.getImageData(0, 0, width, height).data
  let minX = width, minY = height, maxX = -1, maxY = -1
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      if (data[(y * width + x) * 4 + 3] > 10) {
        if (x < minX) minX = x
        if (x > maxX) maxX = x
        if (y < minY) minY = y
        if (y > maxY) maxY = y
      }
    }
  }
  if (maxX < 0) return ''
  const pad = 6
  const out = document.createElement('canvas')
  out.width = maxX - minX + pad * 2
  out.height = maxY - minY + pad * 2
  out.getContext('2d')!.drawImage(canvas, minX - pad, minY - pad, out.width, out.height, 0, 0, out.width, out.height)
  return out.toDataURL('image/png')
}

/** Görsel dosyasını PNG/JPEG veri adresine çevirir (en fazla 2000 px). */
export function imageFileToDataUrl(file: File, transparentWhite = false): Promise<string> {
  return new Promise((resolve, reject) => {
    const url = URL.createObjectURL(file)
    const img = new Image()
    img.onload = () => {
      const scale = Math.min(1, 2000 / Math.max(img.width, img.height))
      const c = document.createElement('canvas')
      c.width = Math.round(img.width * scale)
      c.height = Math.round(img.height * scale)
      const ctx = c.getContext('2d')!
      ctx.drawImage(img, 0, 0, c.width, c.height)
      URL.revokeObjectURL(url)
      if (transparentWhite) {
        // Taranmış imzalarda beyaz arka planı saydam yap.
        const d = ctx.getImageData(0, 0, c.width, c.height)
        for (let i = 0; i < d.data.length; i += 4) {
          const light = (d.data[i] + d.data[i + 1] + d.data[i + 2]) / 3
          if (light > 225) d.data[i + 3] = 0
        }
        ctx.putImageData(d, 0, 0)
        resolve(trim(c))
        return
      }
      resolve(file.type === 'image/jpeg' ? c.toDataURL('image/jpeg', 0.92) : c.toDataURL('image/png'))
    }
    img.onerror = () => {
      URL.revokeObjectURL(url)
      reject(new Error('Görsel okunamadı.'))
    }
    img.src = url
  })
}

export function SignaturePad({ onPick, onClose }: { onPick: (src: string) => void; onClose: () => void }) {
  const canvas = useRef<HTMLCanvasElement>(null)
  const drawing = useRef(false)
  const [saved, setSaved] = useState(loadSignatures)
  const [empty, setEmpty] = useState(true)
  const [color, setColor] = useState('#1a237e')
  const fileInput = useRef<HTMLInputElement>(null)

  useEffect(() => {
    const c = canvas.current!
    c.width = 560 * 2
    c.height = 200 * 2
    const ctx = c.getContext('2d')!
    ctx.scale(2, 2)
    ctx.lineCap = 'round'
    ctx.lineJoin = 'round'
    ctx.lineWidth = 2.4
  }, [])

  const point = (e: React.PointerEvent) => {
    const r = canvas.current!.getBoundingClientRect()
    return [e.clientX - r.left, e.clientY - r.top] as const
  }

  const down = (e: React.PointerEvent) => {
    drawing.current = true
    canvas.current!.setPointerCapture(e.pointerId)
    const ctx = canvas.current!.getContext('2d')!
    ctx.strokeStyle = color
    ctx.beginPath()
    ctx.moveTo(...point(e))
  }

  const move = (e: React.PointerEvent) => {
    if (!drawing.current) return
    const ctx = canvas.current!.getContext('2d')!
    ctx.lineTo(...point(e))
    ctx.stroke()
    setEmpty(false)
  }

  const clear = () => {
    const c = canvas.current!
    c.getContext('2d')!.clearRect(0, 0, c.width, c.height)
    setEmpty(true)
  }

  const use = (src: string, remember: boolean) => {
    if (!src) return
    if (remember) {
      const next = [src, ...saved.filter((s) => s !== src)]
      storeSignatures(next)
      setSaved(next)
    }
    onPick(src)
  }

  const remove = (src: string) => {
    const next = saved.filter((s) => s !== src)
    storeSignatures(next)
    setSaved(next)
  }

  return (
    <div className="modal-backdrop" onPointerDown={(e) => e.target === e.currentTarget && onClose()}>
      <div className="modal card" role="dialog" aria-label="İmza">
        <div className="modal-head">
          <h2>İmza</h2>
          <button className="icon-btn" onClick={onClose} aria-label="Kapat"><X size={16} /></button>
        </div>

        {saved.length > 0 && (
          <div className="field">
            <span className="field-hint">Kayıtlı imzalar (bu tarayıcıda saklanır)</span>
            <div className="signatures">
              {saved.map((s) => (
                <div key={s} className="signature">
                  <button onClick={() => use(s, false)} title="Yerleştir"><img src={s} alt="Kayıtlı imza" /></button>
                  <button className="icon-btn" onClick={() => remove(s)} title="Sil" aria-label="İmzayı sil"><Trash2 size={14} /></button>
                </div>
              ))}
            </div>
          </div>
        )}

        <div className="field">
          <span className="field-hint">Fare veya kalemle çizin</span>
          <canvas ref={canvas} className="signature-canvas" style={{ width: 560, height: 200 }}
            onPointerDown={down} onPointerMove={move} onPointerUp={() => (drawing.current = false)} />
        </div>

        <div className="row">
          {['#1a237e', '#000000', '#0b57d0'].map((c) => (
            <button key={c} className={`swatch ${color === c ? 'active' : ''}`} style={{ background: c }}
              onClick={() => setColor(c)} aria-label={`Renk ${c}`} />
          ))}
          <button className="btn btn-sm btn-ghost" onClick={clear}>Temizle</button>
          <button className="btn btn-sm" onClick={() => fileInput.current?.click()}><Upload size={14} /> Görselden yükle</button>
          <input ref={fileInput} type="file" accept="image/*" hidden
            onChange={async (e) => { const f = e.target.files?.[0]; e.target.value = ''; if (f) use(await imageFileToDataUrl(f, true), true) }} />
          <span className="grow" />
          <button className="btn btn-primary" disabled={empty} onClick={() => use(trim(canvas.current!), true)}>Kaydet ve yerleştir</button>
        </div>
      </div>
    </div>
  )
}
