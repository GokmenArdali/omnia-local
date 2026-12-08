import { Archive } from 'lucide-react'
import { JobItem } from './JobItem'
import { useOmnia } from '../store'

/** Bir sayfada başlatılan işler. Birden çok iş bittiğinde hepsini zip olarak indirme sunar. */
export function PageJobs({ ids, title = 'Bu sayfadaki işler' }: { ids: string[]; title?: string }) {
  const { jobs } = useOmnia()
  const mine = jobs.filter((j) => ids.includes(j.id))
  if (mine.length === 0) return null
  const done = mine.filter((j) => j.status === 'completed' && j.files.length > 0)

  return (
    <section className="section">
      <h2>
        {title} <span className="count">{mine.length}</span>
        {done.length > 1 && (
          <a className="btn btn-sm" style={{ marginLeft: 'auto' }} href={`/api/jobs/zip?ids=${done.map((j) => j.id).join(',')}`} download>
            <Archive size={14} /> Tümünü zip indir
          </a>
        )}
      </h2>
      <div className="card list">{mine.map((j) => <JobItem key={j.id} job={j} />)}</div>
    </section>
  )
}
