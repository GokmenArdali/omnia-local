import { useCallback, useEffect, useState } from 'react'
import { Navigate, NavLink, Route, Routes, useLocation, useNavigate } from 'react-router-dom'
import {
  ArrowLeftRight, Captions, Download, FileText, Languages, ListChecks, ScanText, Settings as SettingsIcon, Wrench,
  type LucideIcon,
} from 'lucide-react'
import { api, type AuthStatus, type ToolStatus } from './api'
import { OmniaProvider, isActive, useOmnia } from './store'
import { JobsDock } from './components/JobsDock'
import { ThemeSwitch } from './components/ThemeSwitch'
import { JobsPage } from './pages/JobsPage'
import { ToolsPage } from './pages/ToolsPage'
import { SettingsPage } from './pages/SettingsPage'
import { LoginPage } from './pages/LoginPage'
import { DownloadPage } from './pages/DownloadPage'
import { ConvertPage } from './pages/ConvertPage'
import { PdfPage } from './pages/PdfPage'
import { OcrPage } from './pages/OcrPage'
import { TranscribePage } from './pages/TranscribePage'
import { TranslatePage } from './pages/TranslatePage'

const modules: { path: string; label: string; icon: LucideIcon; page: () => React.JSX.Element }[] = [
  { path: '/download', label: 'İndir', icon: Download, page: DownloadPage },
  { path: '/convert', label: 'Dönüştür', icon: ArrowLeftRight, page: ConvertPage },
  { path: '/pdf', label: 'PDF', icon: FileText, page: PdfPage },
  { path: '/transcribe', label: 'Videodan yazıya', icon: Captions, page: TranscribePage },
  { path: '/ocr', label: 'OCR', icon: ScanText, page: OcrPage },
  { path: '/translate', label: 'Çeviri', icon: Languages, page: TranslatePage },
]

export default function App() {
  const [auth, setAuth] = useState<AuthStatus | null>(null)
  const [failed, setFailed] = useState(false)

  const check = useCallback(() => {
    api<AuthStatus>('/api/auth/status').then(setAuth, () => setFailed(true))
  }, [])

  useEffect(() => {
    check()
    window.addEventListener('omnia:unauthorized', check)
    return () => window.removeEventListener('omnia:unauthorized', check)
  }, [check])

  if (failed) return <div className="login"><p className="muted">Omnia'ya ulaşılamıyor. Uygulama kapalı olabilir.</p></div>
  if (!auth) return null
  if (auth.required && !auth.authenticated) return <LoginPage onLogin={check} />

  return (
    <OmniaProvider mode={auth.mode}>
      <Shell />
    </OmniaProvider>
  )
}

function Shell() {
  const { jobs } = useOmnia()
  const [tools, setTools] = useState<ToolStatus[]>([])
  const navigate = useNavigate()
  const location = useLocation()
  const activeJobs = jobs.filter(isActive).length
  const missingRequired = tools.filter((t) => t.required && !t.installed).length

  // İlk açılışta zorunlu araç eksikse Araçlar sayfasını göster.
  useEffect(() => {
    api<ToolStatus[]>('/api/tools').then((list) => {
      setTools(list)
      if (location.pathname === '/' && list.some((t) => t.required && !t.installed)) navigate('/tools', { replace: true })
    }, () => {})
  }, []) // sadece ilk açılışta

  return (
    <div className="app">
      <nav className="sidebar" aria-label="Ana menü">
        <div className="brand">
          <img src="/favicon.svg" alt="" width={28} height={28} />
          <span>Omnia</span>
        </div>

        <div className="nav-group">
          {modules.map(({ path, label, icon: Icon }) => (
            <NavLink key={path} to={path} className="nav-item">
              <Icon size={18} /> <span>{label}</span>
            </NavLink>
          ))}
        </div>

        <div className="nav-group">
          <div className="nav-label">Uygulama</div>
          <NavLink to="/jobs" className="nav-item">
            <ListChecks size={18} /> <span>İşler</span>
            {activeJobs > 0 && <span className="nav-badge">{activeJobs}</span>}
          </NavLink>
          <NavLink to="/tools" className="nav-item">
            <Wrench size={18} /> <span>Araçlar</span>
            {missingRequired > 0 && <span className="nav-badge nav-badge-warn" title="Eksik zorunlu araç">{missingRequired}</span>}
          </NavLink>
          <NavLink to="/settings" className="nav-item">
            <SettingsIcon size={18} /> <span>Ayarlar</span>
          </NavLink>
        </div>

        <div className="sidebar-footer">
          <ThemeSwitch compact />
        </div>
      </nav>

      <main className="main">
        <Routes>
          <Route path="/" element={<Navigate to="/download" replace />} />
          {modules.map((m) => (
            <Route key={m.path} path={m.path} element={<m.page />} />
          ))}
          <Route path="/jobs" element={<JobsPage />} />
          <Route path="/tools" element={<ToolsPage onChange={setTools} />} />
          <Route path="/settings" element={<SettingsPage />} />
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
      </main>

      {location.pathname !== '/jobs' && <JobsDock />}
    </div>
  )
}
