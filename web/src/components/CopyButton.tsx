import { useState } from 'react'
import { Check, Copy } from 'lucide-react'

export function CopyButton({ text, label = 'Kopyala' }: { text: string; label?: string }) {
  const [done, setDone] = useState(false)
  return (
    <button className="btn btn-sm" disabled={!text} onClick={async () => {
      await navigator.clipboard.writeText(text)
      setDone(true)
      setTimeout(() => setDone(false), 1500)
    }}>
      {done ? <Check size={14} /> : <Copy size={14} />} {done ? 'Kopyalandı' : label}
    </button>
  )
}
