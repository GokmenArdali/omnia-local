export type Mode = 'local' | 'server'

export type JobStatus = 'queued' | 'running' | 'completed' | 'failed' | 'canceled'

export interface JobInfo {
  id: string
  type: string
  title: string
  status: JobStatus
  progress: number | null
  message: string | null
  error: string | null
  errorDetail: string | null
  createdAt: string
  startedAt: string | null
  finishedAt: string | null
  files: { name: string; size: number }[]
}

export interface ToolStatus {
  id: string
  name: string
  purpose: string
  requirement: string
  required: boolean
  installed: boolean
  version: string | null
  path: string | null
  bundled: boolean
  installMode: 'auto' | 'manual' | 'later'
  homeUrl: string | null
  note: string | null
  installJobId: string | null
}

export interface Settings {
  mode: Mode
  version: string
  port: number
  activePort: number
  outputDir: string
  resolvedOutputDir: string
  maxConcurrentJobs: number
  processTimeoutMinutes: number
  cookiesBrowser: string
  cookiesFile: boolean
  whisperModel: string
  contextMenu: boolean
  translationProvider: 'deepl' | 'libretranslate'
  deepLApiKeySet: boolean
  libreTranslateUrl: string
  libreTranslateApiKeySet: boolean
}

export interface AuthStatus {
  mode: Mode
  required: boolean
  authenticated: boolean
}

export class ApiError extends Error {
  constructor(message: string, public detail?: string, public status?: number) {
    super(message)
  }
}

export async function api<T = void>(path: string, method = 'GET', body?: unknown): Promise<T> {
  let res: Response
  try {
    res = await fetch(path, {
      method,
      // X-Omnia: sunucu, değişiklik yapan istekleri bu başlık olmadan reddeder.
      headers: { 'X-Omnia': '1', ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}) },
      body: body !== undefined ? JSON.stringify(body) : undefined,
    })
  } catch {
    throw new ApiError('Omnia\'ya ulaşılamıyor. Uygulama kapalı olabilir.')
  }
  if (res.status === 401 && !path.startsWith('/api/auth')) window.dispatchEvent(new Event('omnia:unauthorized'))
  if (!res.ok) {
    let data: { error?: string; detail?: string } = {}
    try {
      data = await res.json()
    } catch {
      /* gövde yok */
    }
    throw new ApiError(data.error ?? 'İstek başarısız oldu.', data.detail, res.status)
  }
  const text = await res.text()
  return (text ? JSON.parse(text) : undefined) as T
}

const sizeFormat = new Intl.NumberFormat('tr-TR', { maximumFractionDigits: 1 })

export function formatSize(bytes: number) {
  if (bytes < 0) return ''
  const units = ['B', 'KB', 'MB', 'GB']
  let value = bytes
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024
    unit++
  }
  return `${sizeFormat.format(value)} ${units[unit]}`
}

export function formatDuration(seconds: number) {
  const s = Math.round(seconds)
  const h = Math.floor(s / 3600)
  const m = Math.floor((s % 3600) / 60)
  const pad = (n: number) => String(n).padStart(2, '0')
  return h > 0 ? `${h}:${pad(m)}:${pad(s % 60)}` : `${m}:${pad(s % 60)}`
}

/** Dosyaları /api/uploads'a yükler; ilerleme 0-100. */
export function uploadFiles<T>(files: File[], onProgress?: (pct: number) => void): Promise<T[]> {
  return new Promise((resolve, reject) => {
    const form = new FormData()
    files.forEach((f) => form.append('files', f, f.name))
    const xhr = new XMLHttpRequest()
    xhr.open('POST', '/api/uploads')
    xhr.setRequestHeader('X-Omnia', '1')
    xhr.upload.onprogress = (e) => e.lengthComputable && onProgress?.((e.loaded / e.total) * 100)
    xhr.onload = () => {
      if (xhr.status >= 200 && xhr.status < 300) resolve(JSON.parse(xhr.responseText))
      else {
        let data: { error?: string; detail?: string } = {}
        try { data = JSON.parse(xhr.responseText) } catch { /* boş */ }
        reject(new ApiError(data.error ?? 'Yükleme başarısız oldu.', data.detail, xhr.status))
      }
    }
    xhr.onerror = () => reject(new ApiError('Yükleme sırasında bağlantı koptu.'))
    xhr.send(form)
  })
}

export interface TargetInfo { format: string; label: string; same: boolean; available: boolean; reason: string | null; note: string | null }

export interface UploadInfo {
  id: string; name: string; size: number; format: string | null; formatLabel: string; category: string; targets: TargetInfo[]
}

const timeFormat = new Intl.DateTimeFormat('tr-TR', { hour: '2-digit', minute: '2-digit' })
const dateTimeFormat = new Intl.DateTimeFormat('tr-TR', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })

export function formatTime(iso: string) {
  const date = new Date(iso)
  const today = new Date().toDateString() === date.toDateString()
  return today ? timeFormat.format(date) : dateTimeFormat.format(date)
}

export function errorOf(e: unknown, fallback: string) {
  return e instanceof ApiError ? { message: e.message, detail: e.detail } : { message: fallback }
}

export type Problem = { message: string; detail?: string } | null

/** Tamamlanmış bir işin metin çıktısını okur (OCR, transkript). */
export async function fetchJobText(jobId: string, index = 0) {
  const res = await fetch(`/api/jobs/${jobId}/files/${index}`)
  if (!res.ok) throw new ApiError('Sonuç dosyası okunamadı.')
  return (await res.text()).replace(/^﻿/, '')
}
