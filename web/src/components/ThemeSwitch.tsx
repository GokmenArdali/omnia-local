import { Monitor, Moon, Sun } from 'lucide-react'
import { useTheme, type ThemePref } from '../theme'

const options: { value: ThemePref; label: string; icon: typeof Sun }[] = [
  { value: 'system', label: 'Sistem', icon: Monitor },
  { value: 'light', label: 'Açık', icon: Sun },
  { value: 'dark', label: 'Koyu', icon: Moon },
]

export function ThemeSwitch({ compact = false }: { compact?: boolean }) {
  const [pref, setPref] = useTheme()
  return (
    <div className="segmented" role="radiogroup" aria-label="Tema">
      {options.map(({ value, label, icon: Icon }) => (
        <button key={value} type="button" role="radio" aria-checked={pref === value}
          className={pref === value ? 'active' : ''} onClick={() => setPref(value)} title={label}>
          <Icon size={15} />
          {!compact && <span>{label}</span>}
        </button>
      ))}
    </div>
  )
}
