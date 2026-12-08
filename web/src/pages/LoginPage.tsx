import { useState, type FormEvent } from 'react'
import { api, ApiError } from '../api'

export function LoginPage({ onLogin }: { onLogin: () => void }) {
  const [password, setPassword] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      await api('/api/auth/login', 'POST', { password })
      onLogin()
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Giriş yapılamadı.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="login">
      <form className="card login-card" onSubmit={submit}>
        <img src="/favicon.svg" alt="" width={44} height={44} />
        <h1>Omnia</h1>
        <p className="muted">Devam etmek için sunucu şifresini girin.</p>
        <input type="password" autoFocus value={password} placeholder="Şifre"
          onChange={(e) => setPassword(e.target.value)} aria-label="Şifre" />
        {error && <div className="notice notice-error">{error}</div>}
        <button className="btn btn-primary" disabled={busy || !password}>Giriş yap</button>
      </form>
    </div>
  )
}
