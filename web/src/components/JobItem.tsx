import { useState } from 'react'
import { Download, ExternalLink, FolderOpen, X } from 'lucide-react'
import { api, ApiError, formatSize, formatTime, type JobInfo } from '../api'
import { isActive, useOmnia } from '../store'

const statusLabels: Record<JobInfo['status'], string> = {
  queued: 'Kuyrukta',
  running: 'Çalışıyor',
  completed: 'Tamamlandı',
  failed: 'Hata',
  canceled: 'İptal edildi',
}

const typeLabels: Record<string, string> = {
  test: 'Test',
  'tool-install': 'Araç kurulumu',
  download: 'İndirme',
  convert: 'Dönüştürme',
  pdf: 'PDF',
  ocr: 'OCR',
  transcribe: 'Transkript',
  translate: 'Çeviri',
}

export function StatusBadge({ job }: { job: JobInfo }) {
  const pct = job.status === 'running' && job.progress != null ? ` · %${Math.floor(job.progress)}` : ''
  return <span className={`badge badge-${job.status}`}>{statusLabels[job.status] + pct}</span>
}

export function ProgressBar({ value }: { value: number | null }) {
  return (
    <div className={`progress ${value == null ? 'indeterminate' : ''}`} role="progressbar"
      aria-valuenow={value ?? undefined} aria-valuemin={0} aria-valuemax={100}>
      <div style={value == null ? undefined : { width: `${value}%` }} />
    </div>
  )
}

export function JobItem({ job, compact = false }: { job: JobInfo; compact?: boolean }) {
  const { mode } = useOmnia()
  const [actionError, setActionError] = useState<string | null>(null)

  const run = async (path: string) => {
    setActionError(null)
    try {
      await api(path, 'POST')
    } catch (e) {
      setActionError(e instanceof ApiError ? e.message : 'İşlem yapılamadı.')
    }
  }

  return (
    <div className={`job ${compact ? 'job-compact' : ''}`}>
      <div className="job-head">
        <div className="job-title">
          <span className="job-name" title={job.title}>{job.title}</span>
          {!compact && (
            <span className="job-meta">
              {typeLabels[job.type] ?? job.type} · {formatTime(job.createdAt)}
            </span>
          )}
        </div>
        <StatusBadge job={job} />
        {isActive(job) && (
          <button className="icon-btn" title="İptal et" aria-label="İptal et"
            onClick={() => run(`/api/jobs/${job.id}/cancel`)}>
            <X size={16} />
          </button>
        )}
      </div>

      {job.status === 'running' && <ProgressBar value={job.progress} />}
      {isActive(job) && job.message && <div className="job-message">{job.message}</div>}

      {job.status === 'failed' && (
        <div className="job-error">
          <span>{job.error}</span>
          {job.errorDetail && (
            <details>
              <summary>Detay</summary>
              <pre>{job.errorDetail}</pre>
            </details>
          )}
        </div>
      )}

      {job.status === 'completed' && job.files.length > 0 && (
        <ul className="job-files">
          {job.files.map((file, i) => (
            <li key={i}>
              <span className="file-name" title={file.name}>{file.name}</span>
              <span className="file-size">{formatSize(file.size)}</span>
              {mode === 'local' ? (
                <>
                  <button className="btn btn-ghost btn-sm" onClick={() => run(`/api/jobs/${job.id}/files/${i}/open`)}>
                    <ExternalLink size={14} /> Dosyayı aç
                  </button>
                  <button className="btn btn-ghost btn-sm" onClick={() => run(`/api/jobs/${job.id}/files/${i}/reveal`)}>
                    <FolderOpen size={14} /> Klasörde göster
                  </button>
                </>
              ) : (
                <a className="btn btn-ghost btn-sm" href={`/api/jobs/${job.id}/files/${i}`} download>
                  <Download size={14} /> İndir
                </a>
              )}
            </li>
          ))}
        </ul>
      )}
      {actionError && <div className="job-error">{actionError}</div>}
    </div>
  )
}
