import { createContext, useContext, useEffect, useMemo, useState, type ReactNode } from 'react'
import type { JobInfo, Mode } from './api'

interface OmniaState {
  mode: Mode
  jobs: JobInfo[]
  connected: boolean
}

const Ctx = createContext<OmniaState>({ mode: 'local', jobs: [], connected: false })

export const useOmnia = () => useContext(Ctx)

export const isActive = (job: JobInfo) => job.status === 'queued' || job.status === 'running'

/** İş listesini SSE ile canlı tutar (/api/jobs/stream). EventSource koparsa kendisi yeniden bağlanır. */
export function OmniaProvider({ mode, children }: { mode: Mode; children: ReactNode }) {
  const [jobs, setJobs] = useState<Map<string, JobInfo>>(new Map())
  const [connected, setConnected] = useState(false)

  useEffect(() => {
    const source = new EventSource('/api/jobs/stream')
    source.onopen = () => setConnected(true)
    source.onerror = () => setConnected(false)
    source.addEventListener('snapshot', (e) => {
      const list: JobInfo[] = JSON.parse((e as MessageEvent).data)
      setJobs(new Map(list.map((j) => [j.id, j])))
      setConnected(true)
    })
    source.addEventListener('job', (e) => {
      const job: JobInfo = JSON.parse((e as MessageEvent).data)
      setJobs((prev) => new Map(prev).set(job.id, job))
    })
    return () => source.close()
  }, [])

  const value = useMemo(
    () => ({
      mode,
      connected,
      jobs: [...jobs.values()].sort((a, b) => b.createdAt.localeCompare(a.createdAt)),
    }),
    [mode, jobs, connected],
  )
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>
}
