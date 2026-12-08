import { useEffect, useState } from 'react'

export type ThemePref = 'system' | 'light' | 'dark'

const KEY = 'omnia-theme'
const media = matchMedia('(prefers-color-scheme: dark)')

function apply(pref: ThemePref) {
  const dark = pref === 'dark' || (pref === 'system' && media.matches)
  document.documentElement.dataset.theme = dark ? 'dark' : 'light'
}

export function useTheme() {
  const [pref, setPref] = useState<ThemePref>(() => (localStorage.getItem(KEY) as ThemePref) || 'system')

  useEffect(() => {
    apply(pref)
    localStorage.setItem(KEY, pref)
    if (pref !== 'system') return
    const onChange = () => apply('system')
    media.addEventListener('change', onChange)
    return () => media.removeEventListener('change', onChange)
  }, [pref])

  // Aynı tercihi kullanan diğer bileşenler (kenar çubuğu, ayarlar) senkron kalsın.
  useEffect(() => {
    const onStorage = () => setPref((localStorage.getItem(KEY) as ThemePref) || 'system')
    window.addEventListener('omnia:theme', onStorage)
    return () => window.removeEventListener('omnia:theme', onStorage)
  }, [])

  const update = (next: ThemePref) => {
    localStorage.setItem(KEY, next)
    setPref(next)
    window.dispatchEvent(new Event('omnia:theme'))
  }

  return [pref, update] as const
}
