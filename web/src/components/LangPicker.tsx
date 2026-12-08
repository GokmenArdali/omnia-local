import { useEffect, useState } from 'react'
import { api } from '../api'

export interface OcrLang { code: string; name: string; installed: boolean }

/** OCR dil seçimi (çoklu). Yeşil nokta: dil paketi yüklü. */
export function LangPicker({ value, onChange }: { value: string[]; onChange: (v: string[]) => void }) {
  const [langs, setLangs] = useState<OcrLang[]>([])

  useEffect(() => {
    api<OcrLang[]>('/api/ocr/langs').then(setLangs, () => {})
  }, [])

  const toggle = (code: string) => onChange(value.includes(code) ? value.filter((c) => c !== code) : [...value, code])

  return (
    <div className="lang-grid">
      {langs.map((l) => (
        <button key={l.code} type="button" className={`lang-chip ${value.includes(l.code) ? 'active' : ''}`} aria-pressed={value.includes(l.code)}
          onClick={() => toggle(l.code)} aria-label={l.installed ? l.name : `${l.name} (ilk kullanımda indirilecek)`}
          title={l.installed ? 'Dil paketi yüklü' : 'İlk kullanımda indirilecek'}>
          <span className={`dot ${l.installed ? 'dot-ok' : 'dot-off'}`} /> {l.name}
        </button>
      ))}
    </div>
  )
}
