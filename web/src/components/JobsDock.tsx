import { useEffect, useState } from 'react'
import { ChevronDown, ChevronUp } from 'lucide-react'
import { Link } from 'react-router-dom'
import { JobItem } from './JobItem'
import { isActive, useOmnia } from '../store'

const RECENT_MS = 8000

/** Sağ altta aktif işler. Biten işler birkaç saniye daha görünür kalır. */
export function JobsDock() {
  const { jobs } = useOmnia()
  const [open, setOpen] = useState(true)
  const [now, setNow] = useState(() => Date.now())

  const visible = jobs.filter(
    (j) => isActive(j) || (j.finishedAt && now - new Date(j.finishedAt).getTime() < RECENT_MS),
  )
  const activeCount = jobs.filter(isActive).length

  useEffect(() => {
    if (visible.length === 0) return
    const timer = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(timer)
  }, [visible.length])

  if (visible.length === 0) return null

  return (
    <aside className="dock" aria-label="Aktif işler">
      <button className="dock-head" onClick={() => setOpen(!open)} aria-expanded={open}>
        <span>{activeCount > 0 ? `${activeCount} iş sürüyor` : 'İşler tamamlandı'}</span>
        {open ? <ChevronDown size={16} /> : <ChevronUp size={16} />}
      </button>
      {open && (
        <div className="dock-body">
          {visible.slice(0, 5).map((job) => (
            <JobItem key={job.id} job={job} compact />
          ))}
          <Link className="dock-link" to="/jobs">Tüm işler</Link>
        </div>
      )}
    </aside>
  )
}
