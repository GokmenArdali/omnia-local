import { useEffect, useRef, useState } from 'react'
import { Crop, Monitor, X } from 'lucide-react'
import { errorOf, uploadFiles, type Problem, type UploadInfo } from '../api'
import { DropZone } from './DropZone'

interface Props {
  onUploaded: (files: UploadInfo[]) => void
  onError: (problem: Problem) => void
  accept?: string
  hint?: string
}

/** Görsel girişi: sürükle-bırak, Ctrl+V ile yapıştırma ve ekran yakalama (kırparak). */
export function ImageInput({ onUploaded, onError, accept = 'image/*,application/pdf,.pdf,.tif,.tiff', hint }: Props) {
  const [capture, setCapture] = useState<string | null>(null)

  const send = async (files: File[]) => {
    onError(null)
    try {
      onUploaded(await uploadFiles<UploadInfo>(files))
    } catch (e) {
      onError(errorOf(e, 'Yükleme başarısız.'))
    }
  }

  // Panodan yapıştırılan görseller (ekran görüntüsü vb.)
  useEffect(() => {
    const onPaste = (e: ClipboardEvent) => {
      if ((e.target as HTMLElement | null)?.closest?.('input, textarea')) return
      const files = Array.from(e.clipboardData?.files ?? []).filter((f) => f.type.startsWith('image/'))
      if (files.length === 0) return
      e.preventDefault()
      send(files.map((f, i) => new File([f], f.name && f.name !== 'image.png' ? f.name : `yapistirilan-${Date.now()}${i ? `-${i}` : ''}.png`, { type: f.type })))
    }
    window.addEventListener('paste', onPaste)
    return () => window.removeEventListener('paste', onPaste)
  })

  const grab = async () => {
    onError(null)
    let stream: MediaStream | null = null
    try {
      stream = await navigator.mediaDevices.getDisplayMedia({ video: true, audio: false })
      const video = document.createElement('video')
      video.srcObject = stream
      video.muted = true
      await video.play()
      // İlk karenin gelmesini bekle (paylaşım seçim penceresi kapanırken boş kare gelebilir).
      await new Promise((r) => setTimeout(r, 350))
      const canvas = document.createElement('canvas')
      canvas.width = video.videoWidth
      canvas.height = video.videoHeight
      canvas.getContext('2d')!.drawImage(video, 0, 0)
      setCapture(canvas.toDataURL('image/png'))
    } catch (e) {
      if (!(e instanceof DOMException && e.name === 'NotAllowedError')) onError(errorOf(e, 'Ekran yakalanamadı.'))
    } finally {
      stream?.getTracks().forEach((t) => t.stop())
    }
  }

  return (
    <div>
      <DropZone onUploaded={onUploaded} onError={onError} accept={accept}
        hint={hint ?? 'veya seçmek için tıklayın · Ctrl+V ile panodan yapıştırın'} />
      {'getDisplayMedia' in (navigator.mediaDevices ?? {}) && (
        <div className="row" style={{ marginTop: 10 }}>
          <button className="btn btn-sm" onClick={grab}><Monitor size={14} /> Ekrandan yakala</button>
          <span className="field-hint">Bir pencere veya ekran seçin, sonra metnin olduğu alanı işaretleyin.</span>
        </div>
      )}
      {capture && (
        <CaptureCrop src={capture} onCancel={() => setCapture(null)}
          onDone={(blob) => { setCapture(null); send([new File([blob], `ekran-${Date.now()}.png`, { type: 'image/png' })]) }} />
      )}
    </div>
  )
}

function CaptureCrop({ src, onDone, onCancel }: { src: string; onDone: (b: Blob) => void; onCancel: () => void }) {
  const img = useRef<HTMLImageElement>(null)
  const [sel, setSel] = useState<{ x: number; y: number; w: number; h: number } | null>(null)
  const start = useRef<[number, number] | null>(null)

  const point = (e: React.PointerEvent): [number, number] => {
    const r = img.current!.getBoundingClientRect()
    return [Math.min(Math.max(e.clientX - r.left, 0), r.width), Math.min(Math.max(e.clientY - r.top, 0), r.height)]
  }

  const finish = (whole: boolean) => {
    const el = img.current!
    const scale = el.naturalWidth / el.clientWidth
    const area = !whole && sel && sel.w > 4 && sel.h > 4
      ? { x: sel.x * scale, y: sel.y * scale, w: sel.w * scale, h: sel.h * scale }
      : { x: 0, y: 0, w: el.naturalWidth, h: el.naturalHeight }
    const canvas = document.createElement('canvas')
    canvas.width = Math.round(area.w)
    canvas.height = Math.round(area.h)
    canvas.getContext('2d')!.drawImage(el, area.x, area.y, area.w, area.h, 0, 0, canvas.width, canvas.height)
    canvas.toBlob((b) => b && onDone(b), 'image/png')
  }

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onCancel()
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onCancel])

  return (
    <div className="capture" role="dialog" aria-label="Ekran yakalama">
      <div className="capture-bar">
        <strong>Metnin olduğu alanı sürükleyerek seçin</strong>
        <span className="grow" />
        <button className="btn btn-sm" onClick={() => finish(true)}>Tamamını kullan</button>
        <button className="btn btn-sm btn-primary" disabled={!sel || sel.w < 5} onClick={() => finish(false)}><Crop size={14} /> Seçimi kullan</button>
        <button className="icon-btn" onClick={onCancel} aria-label="Vazgeç"><X size={16} /></button>
      </div>
      <div className="capture-stage">
        <div
          onPointerDown={(e) => { e.currentTarget.setPointerCapture(e.pointerId); start.current = point(e); setSel(null) }}
          onPointerMove={(e) => {
            if (!start.current) return
            const [x, y] = point(e)
            const [sx, sy] = start.current
            setSel({ x: Math.min(sx, x), y: Math.min(sy, y), w: Math.abs(x - sx), h: Math.abs(y - sy) })
          }}
          onPointerUp={() => { start.current = null }}
        >
          <img ref={img} src={src} alt="Ekran görüntüsü" draggable={false} />
          {sel && <div className="capture-sel" style={{ left: sel.x, top: sel.y, width: sel.w, height: sel.h }} />}
        </div>
      </div>
    </div>
  )
}
