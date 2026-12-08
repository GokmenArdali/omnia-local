import type { LucideIcon } from 'lucide-react'

export function ComingSoon({ title, description, phase, icon: Icon, items }: {
  title: string
  description: string
  phase: number
  icon: LucideIcon
  items: string[]
}) {
  return (
    <div className="page">
      <header className="page-header">
        <div>
          <h1>{title}</h1>
          <p>{description}</p>
        </div>
      </header>
      <div className="card soon">
        <div className="soon-icon"><Icon size={28} /></div>
        <h2>Bu modül Faz {phase}'te gelecek</h2>
        <ul>
          {items.map((item) => <li key={item}>{item}</li>)}
        </ul>
      </div>
    </div>
  )
}
