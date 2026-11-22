import type { ReactElement } from 'react'
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom'
import { AuthProvider } from '@/auth/AuthProvider'
import { useAuth } from '@/auth/auth-context'
import ClubsPage from '@/pages/ClubsPage'
import HomePage from '@/pages/HomePage'
import InvitePage from '@/pages/InvitePage'
import LoginPage from '@/pages/LoginPage'
import RequestsPage from '@/pages/RequestsPage'
import SecurityPage from '@/pages/SecurityPage'
import SetupMfaPage from '@/pages/SetupMfaPage'
import RefundsPage from '@/pages/RefundsPage'
import TournamentsPage from '@/pages/TournamentsPage'
import VerifyPage from '@/pages/VerifyPage'

type Need = 'pending' | 'active' | 'session'

/** Deixa passar só quem está no estado certo; os outros vão para o ecrã que lhes corresponde. */
function Gate({ need, admin = false, children }: { need: Need; admin?: boolean; children: ReactElement }) {
  const { status, session } = useAuth()
  if (status === 'loading') return <p className="p-6 text-sm text-muted-foreground">A carregar…</p>
  if (!session) return <Navigate to="/entrar" replace />
  const active = session.state === 'active'
  if (need === 'active' && !active) return <Navigate to="/verificar" replace />
  if (need === 'pending' && active) return <Navigate to="/" replace />
  if (admin && session.account.role !== 'admin') return <Navigate to="/" replace />
  return children
}

export function AppRoutes() {
  return (
    <Routes>
      <Route path="/entrar" element={<LoginPage />} />
      <Route path="/convite" element={<InvitePage />} />
      <Route path="/verificar" element={<Gate need="pending"><VerifyPage /></Gate>} />
      <Route path="/configurar-mfa" element={<Gate need="session"><SetupMfaPage /></Gate>} />
      <Route path="/seguranca" element={<Gate need="active"><SecurityPage /></Gate>} />
      <Route path="/clubes" element={<Gate need="active" admin><ClubsPage /></Gate>} />
      <Route path="/reembolsos" element={<Gate need="active" admin><RefundsPage /></Gate>} />
      <Route path="/torneios" element={<Gate need="active" admin><TournamentsPage /></Gate>} />
      <Route path="/pedidos" element={<Gate need="active" admin><RequestsPage /></Gate>} />
      <Route path="/" element={<Gate need="active"><HomePage /></Gate>} />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  )
}

export default function App() {
  return (
    <BrowserRouter>
      <AuthProvider>
        <AppRoutes />
      </AuthProvider>
    </BrowserRouter>
  )
}
