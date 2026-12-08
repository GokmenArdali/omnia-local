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

const timeFormat = new Intl.DateTimeFormat('tr-TR', { hour: '2-digit', minute: '2-digit' })
const dateTimeFormat = new Intl.DateTimeFormat('tr-TR', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })

export function formatTime(iso: string) {
  const date = new Date(iso)
  const today = new Date().toDateString() === date.toDateString()
  return today ? timeFormat.format(date) : dateTimeFormat.format(date)
}
