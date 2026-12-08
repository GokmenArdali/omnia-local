import { useRef, useState } from 'react'
import { UploadCloud } from 'lucide-react'
import { ApiError, uploadFiles, type Problem, type UploadInfo } from '../api'
import { ProgressBar } from './JobItem'

interface Props {
  onUploaded: (files: UploadInfo[]) => void
  onError: (problem: Problem) => void
  accept?: string
  multiple?: boolean
  hint?: string
}

/** Sürükle-bırak veya tıkla-seç; dosyaları sunucuya yükler. */
export function DropZone({ onUploaded, onError, accept, multiple = true, hint }: Props) {
  const input = useRef<HTMLInputElement>(null)
  const [over, setOver] = useState(false)
  const [progress, setProgress] = useState<number | null>(null)

  const send = async (list: FileList | File[]) => {
    const files = Array.from(list)
    if (files.length === 0) return
    onError(null)
    setProgress(0)
    try {
      onUploaded(await uploadFiles<UploadInfo>(multiple ? files : files.slice(0, 1), setProgress))
    } catch (e) {
      onError(e instanceof ApiError ? { message: e.message, detail: e.detail } : { message: 'Yükleme başarısız.' })
    } finally {
      setProgress(null)
    }
  }

  return (
    <div>
      <div
        className={`dropzone ${over ? 'over' : ''}`}
        role="button"
        tabIndex={0}
        onClick={() => input.current?.click()}
        onKeyDown={(e) => (e.key === 'Enter' || e.key === ' ') && input.current?.click()}
        onDragOver={(e) => { e.preventDefault(); setOver(true) }}
        onDragLeave={() => setOver(false)}
        onDrop={(e) => { e.preventDefault(); setOver(false); send(e.dataTransfer.files) }}
      >
        <UploadCloud size={28} />
        <strong>{multiple ? 'Dosyaları buraya bırakın' : 'Dosyayı buraya bırakın'}</strong>
        <span className="muted">{hint ?? 'veya seçmek için tıklayın'}</span>
        <input ref={input} type="file" hidden accept={accept} multiple={multiple}
          onChange={(e) => { if (e.target.files) send(e.target.files); e.target.value = '' }} />
      </div>
      {progress !== null && (
        <div className="upload-progress">
          <span>Yükleniyor %{Math.floor(progress)}</span>
          <ProgressBar value={progress >= 100 ? null : progress} />
        </div>
      )}
    </div>
  )
}
