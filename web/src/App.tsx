import { useCallback, useEffect, useState, type ReactNode } from 'react'
import { Navigate, NavLink, Route, Routes, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { getCurrentSession, requestRegistration } from './api/client'
import type { AuthDiagnostic, CurrentSession, RecommendationMediaType } from './api/types'
import { CatalogView } from './features/catalog/CatalogView'
import { HistoryView } from './features/history/HistoryView'
import { OscarCatalogView } from './features/oscar/OscarCatalogView'
import { GoldenGlobeCatalogView } from './features/golden-globes/GoldenGlobeCatalogView'
import { ImdbTitlesCatalogView } from './features/imdb-titles/ImdbTitlesCatalogView'
import { FavoriteProvider } from './features/favorites/FavoriteContext'
import { FavoritesView } from './features/favorites/FavoritesView'
import { IgnoredMoviesProvider } from './features/ignored-movies/IgnoredMoviesContext'
import { IgnoredMoviesView } from './features/ignored-movies/IgnoredMoviesView'
import { SourceSettingsView } from './features/sources/SourceSettingsView'
import { GeminiProviderView, IngestionSettingsView, OmdbProviderView, PersonalRatingsView, SystemSettingsView } from './features/sources/ConfigurationSettingsViews'
import { PersonalRatingsImportView } from './features/personal-ratings/PersonalRatingsImportView'
import { AuthStatus } from './features/auth/AuthStatus'
import { UsersView } from './features/users/UsersView'
import { RecommendationSettingsView } from './features/recommendations/RecommendationSettingsView'
import { RecommendationsView, type RecommendationResultCount } from './features/recommendations/RecommendationsView'
import { MovieTablesDashboardView } from './features/dashboard/MovieTablesDashboardView'
import { EpgView } from './features/epg/EpgView'
import { GeminiPromptView } from './features/sources/GeminiPromptView'

type Section = 'catalog' | 'oscar' | 'golden-globes' | 'imdb-titles' | 'epg' | 'favorites' | 'account' | 'administration'
const anonymousBrowsingStorageKey = 'mediadock.anonymous-browsing'

const sections: { id: Section; path: string; label: string }[] = [
  { id: 'catalog', path: '/catalog', label: 'Torrents catalog' },
  { id: 'oscar', path: '/oscar', label: 'Oscar catalog' },
  { id: 'golden-globes', path: '/golden-globes', label: 'Golden Globes catalog' },
  { id: 'imdb-titles', path: '/imdb-titles', label: 'IMDb titles' },
  { id: 'epg', path: '/tv-guide', label: 'ТВ програма' },
  { id: 'favorites', path: '/favorites', label: 'Favorites' },
]

const catalogNavigation = [
  { path: '/catalog', label: 'Torrents catalog' },
  { path: '/oscar', label: 'Oscar catalog' },
  { path: '/golden-globes', label: 'Golden Globes catalog' },
  { path: '/imdb-titles', label: 'IMDb titles' },
  { path: '/tv-guide', label: 'ТВ програма' },
]

const administrationPages = [
  { path: '/configuration/system', label: 'System', description: 'Review deployment controls and the running version.' },
  { path: '/configuration/dashboard', label: 'Dashboard', description: 'Review the state and counts of system movie tables.' },
  { path: '/configuration/torrent', label: 'Torrent settings', description: 'Manage RSS profiles and matching rules.' },
  { path: '/configuration/ingestion', label: 'Ingestion', description: 'Import and enrich award datasets.' },
  { path: '/configuration/recommendations', label: 'Recommendation settings', description: 'Configure vote normalization and award points.' },
  { path: '/configuration/omdb', label: 'OMDb provider', description: 'Configure provider credentials and shared request limits.' },
  { path: '/configuration/gemini', label: 'Gemini provider', description: 'Configure Gemini credentials and project limits.' },
  { path: '/configuration/gemini-prompt', label: 'Gemini prompt', description: '' },
  { path: '/configuration/users', label: 'Users', description: 'Review registration requests and manage account status.' },
  { path: '/history', label: 'Parse log', description: 'Review parser decisions and completed scans.' },
]

const recommendationPages: { path: string; label: string; mediaType: RecommendationMediaType }[] = [
  { path: '/account/recommendations/movies', label: 'Movie recommendations', mediaType: 'movie' },
  { path: '/account/recommendations/series', label: 'Series recommendations', mediaType: 'series' },
]

type ColorTheme = 'current' | 'noir-gold' | 'carbon-cinema'

const colorThemes: ColorTheme[] = ['current', 'noir-gold', 'carbon-cinema']
const colorThemeLabels: Record<ColorTheme, string> = {
  current: 'Current',
  'noir-gold': 'Noir Gold',
  'carbon-cinema': 'Carbon Cinema',
}
const colorThemeStorageKey = 'mediadock.color-theme'

function getInitialColorTheme(): ColorTheme {
  try {
    const savedTheme = window.localStorage.getItem(colorThemeStorageKey)
    return colorThemes.find((theme) => theme === savedTheme) ?? 'current'
  } catch {
    return 'current'
  }
}

function ColorThemeSwitcher() {
  const [theme, setTheme] = useState<ColorTheme>(getInitialColorTheme)
  const nextTheme = colorThemes[(colorThemes.indexOf(theme) + 1) % colorThemes.length]

  useEffect(() => {
    document.documentElement.dataset.colorTheme = theme
    try {
      window.localStorage.setItem(colorThemeStorageKey, theme)
    } catch {
      return
    }
  }, [theme])

  return (
    <button
      aria-label={`Color theme: ${colorThemeLabels[theme]}. Switch to ${colorThemeLabels[nextTheme]}.`}
      className="theme-switcher"
      onClick={() => setTheme(nextTheme)}
      title={`Switch to ${colorThemeLabels[nextTheme]} theme`}
      type="button"
    >
      <span aria-hidden="true" className="theme-switcher-mark" />
      <span className="theme-switcher-label">Theme: {colorThemeLabels[theme]}</span>
    </button>
  )
}

const sectionContent: Record<Section, { eyebrow: string; title: string; description: string }> = {
  catalog: {
    eyebrow: 'LIBRARY',
    title: 'Torrents catalog',
    description: '',
  },
  oscar: {
    eyebrow: 'ACADEMY AWARDS',
    title: 'Oscar catalog',
    description: 'Browse nominated films, award outcomes, and available metadata.',
  },
  'golden-globes': {
    eyebrow: 'GOLDEN GLOBES',
    title: 'Golden Globes catalog',
    description: 'Browse Golden Globes nominees, winners, and award categories.',
  },
  'imdb-titles': {
    eyebrow: '',
    title: 'IMDb titles',
    description: '',
  },
  epg: { eyebrow: '', title: 'ТВ програма', description: '' },
  favorites: {
    eyebrow: '',
    title: 'Favorites',
    description: '',
  },
  account: {
    eyebrow: 'PERSONAL',
    title: 'Personal',
    description: 'Manage personal data for the signed-in account.',
  },
  administration: {
    eyebrow: 'ADMINISTRATION',
    title: 'Administration',
    description: 'Manage shared configuration, accounts, and operational history.',
  },
}

function RouteAccessRequired({ title, message }: { title: string; message: string }) {
  return (
    <section aria-labelledby="route-access-required-heading" className="management-section">
      <h2 id="route-access-required-heading">{title}</h2>
      <p className="section-caption">{message}</p>
    </section>
  )
}

function AdminArea({ isAdmin, children }: { isAdmin: boolean; children: ReactNode }) {
  return isAdmin
    ? children
    : <RouteAccessRequired message="This page requires an active administrator account." title="Administrator access required" />
}

function ActiveAccountArea({ isActiveAccount, children, title, message }: {
  isActiveAccount: boolean
  children: ReactNode
  title: string
  message: string
}) {
  return isActiveAccount
    ? children
    : <RouteAccessRequired message={message} title={title} />
}

function MainNavigationItem({ item, index, isPersonalRatingsPath }: {
  item: { path: string; label: string }
  index: number
  isPersonalRatingsPath: boolean
}) {
  return item.path === '/account/personal-ratings' ? (
    <div className="account-nav-group">
      <NavLink
        aria-label={item.label}
        className={({ isActive }) => `nav-item${isActive ? ' is-active' : ''}`}
        to={item.path}
      >
        <span className="nav-number">{String(index + 1).padStart(2, '0')}</span>
        <span>{item.label}</span>
      </NavLink>
      {isPersonalRatingsPath && <div className="configuration-nav">
        <NavLink
          className={({ isActive }) => `configuration-nav-item${isActive ? ' is-active' : ''}`}
          end
          to="/account/personal-ratings/import"
        >Import ratings</NavLink>
      </div>}
    </div>
  ) : (
    <NavLink
      aria-label={item.label}
      className={({ isActive }) => `nav-item${isActive ? ' is-active' : ''}`}
      end
      to={item.path}
    >
      <span className="nav-number">{String(index + 1).padStart(2, '0')}</span>
      <span>{item.label}</span>
    </NavLink>
  )
}

function PersonalRecommendationsRoute({
  accountKey,
  isActiveAccount,
  mediaType,
  onResultCountChange,
}: {
  accountKey: string | null
  isActiveAccount: boolean
  mediaType: RecommendationMediaType
  onResultCountChange: (count: RecommendationResultCount | null) => void
}) {
  return <ActiveAccountArea
    isActiveAccount={isActiveAccount}
    message="Sign in with an active linked account to view personal recommendations."
    title="Recommendations unavailable"
  >
    <RecommendationsView
      key={`${accountKey ?? 'no-active-account'}-${mediaType}`}
      mediaType={mediaType}
      onResultCountChange={onResultCountChange}
    />
  </ActiveAccountArea>
}

function RegistrationGate({
  session,
  onSessionChange,
}: {
  session: CurrentSession
  onSessionChange: (session: CurrentSession | null) => void
}) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const identity = session.identity
  const firstName = identity?.givenName?.trim()
  const profileComplete = Boolean(identity?.profileComplete && firstName && identity.familyName?.trim())

  async function submitRequest() {
    setBusy(true)
    setError(null)
    try {
      await requestRegistration()
      onSessionChange(await getCurrentSession())
    } catch (requestError) {
      setError(requestError instanceof Error ? requestError.message : 'The registration request failed.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <section aria-labelledby="registration-heading" className="registration-gate">
      <p className="registration-eyebrow">ACCOUNT ACCESS</p>
      <h1 id="registration-heading">Hello{firstName ? ` ${firstName}` : ''}</h1>
      {profileComplete ? (
        <>
          <p>Your Google account is not registered yet. Request an account to begin administrator review. You can access MediaDock after your registration is approved.</p>
          <button className="button" disabled={busy} onClick={() => void submitRequest()} type="button">
            {busy ? 'Submitting request...' : 'Request registration'}
          </button>
        </>
      ) : (
        <p className="registration-note">Your Google profile needs both given and family names before you can request registration.</p>
      )}
      {error && <p className="registration-error" role="alert">{error}</p>}
    </section>
  )
}

function WelcomePage({
  signInEnabled,
  anonymousAccessEnabled,
  onContinueWithoutSigningIn,
}: {
  signInEnabled: boolean
  anonymousAccessEnabled: boolean
  onContinueWithoutSigningIn: () => void
}) {
  return (
    <section aria-labelledby="welcome-heading" className="welcome-page">
      <p className="registration-eyebrow">YOUR MOVIE LIBRARY</p>
      <h1 id="welcome-heading">MediaDock</h1>
      <p>Explore award catalogs, discover movies and series, and keep your personal collection in one place.</p>
      {anonymousAccessEnabled && <button className="button" onClick={onContinueWithoutSigningIn} type="button">Continue without signing in</button>}
      {signInEnabled
        ? <a className={`button${anonymousAccessEnabled ? ' button-secondary' : ''}`} href="/api/auth/google/login">Sign in with Google</a>
        : !anonymousAccessEnabled && <p className="registration-note" role="status">Google sign-in is currently unavailable.</p>}
    </section>
  )
}

function AccountAccessGate({ session }: { session: CurrentSession }) {
  const isPending = session.user?.status === 'pending' || session.registrationRequest?.status === 'pending'
  const isRejected = session.user?.status === 'deactivated' || session.registrationRequest?.status === 'rejected'
  const title = isPending
    ? 'Registration pending approval'
    : isRejected
      ? 'Account access unavailable'
      : session.accountState === 'link_confirmation_required'
        ? 'Confirm your account'
        : session.accountState === 'account_conflict'
          ? 'Account link needs assistance'
          : 'Account approval required'
  const message = isPending
    ? 'Your registration is awaiting administrator approval. MediaDock will be available after your account is approved.'
    : isRejected
      ? 'This account has not been approved for MediaDock. Contact the administrator if you believe this is a mistake.'
      : session.accountState === 'link_confirmation_required'
        ? 'An existing MediaDock account matches your Google email. Confirm the account link using the button above to continue.'
        : session.accountState === 'account_conflict'
          ? 'This email is already linked to another Google identity. Contact the administrator for help.'
          : 'An active, approved account is required to use MediaDock.'

  return (
    <section aria-labelledby="account-access-heading" className="account-state-gate">
      <p className="registration-eyebrow">ACCOUNT ACCESS</p>
      <h1 id="account-access-heading">{title}</h1>
      <p>{message}</p>
      {session.identity?.email && <p className="account-state-email">Signed in as {session.identity.email}</p>}
    </section>
  )
}

function AuthDiagnosticDetails({ diagnostic }: { diagnostic: AuthDiagnostic }) {
  return (
    <dl className="auth-diagnostic-details">
      <div><dt>Operation:</dt><dd>{diagnostic.operation}</dd></div>
      <div><dt>Endpoint:</dt><dd><code>{diagnostic.endpoint}</code></dd></div>
      <div><dt>Result:</dt><dd>{diagnostic.status === 0 ? 'Network error' : diagnostic.status ? `HTTP ${diagnostic.status}` : 'Unknown'}</dd></div>
      <div><dt>Time:</dt><dd>{diagnostic.occurredAt}</dd></div>
      {diagnostic.traceId && <div><dt>Server trace ID:</dt><dd><code>{diagnostic.traceId}</code></dd></div>}
    </dl>
  )
}

function AuthRecoveryScreen({ diagnostic }: { diagnostic: AuthDiagnostic }) {
  return (
    <section aria-labelledby="auth-recovery-heading" className="auth-recovery">
      <p className="registration-eyebrow">SIGN-IN DIAGNOSTICS</p>
      <h1 id="auth-recovery-heading">Sign-in needs attention</h1>
      <p className="auth-recovery-message">{diagnostic.message}</p>
      <AuthDiagnosticDetails diagnostic={diagnostic} />
      <p className="auth-recovery-help">Use <strong>Reset sign-in</strong> or <strong>Retry</strong> in the upper-right corner. If this continues, share the details above with the MediaDock operator.</p>
    </section>
  )
}

function AppContent() {
  const [authChecked, setAuthChecked] = useState(false)
  const [session, setSession] = useState<CurrentSession | null>(null)
  const [anonymousBrowsingEnabled, setAnonymousBrowsingEnabled] = useState(
    () => window.sessionStorage.getItem(anonymousBrowsingStorageKey) === 'true',
  )
  const [authDiagnostic, setAuthDiagnostic] = useState<AuthDiagnostic | null>(null)
  const [recommendationResultCount, setRecommendationResultCount] = useState<RecommendationResultCount | null>(null)
  const onSessionChange = useCallback((currentSession: CurrentSession | null, diagnostic: AuthDiagnostic | null = null) => {
    setSession(currentSession)
    setAuthDiagnostic(diagnostic)
    setAuthChecked(true)
  }, [])
  const location = useLocation()
  const navigate = useNavigate()
  const [searchParams, setSearchParams] = useSearchParams()
  const isActiveAccount = session?.accountState === 'linked' && session.user?.status === 'active'
  const isAnonymousOpenMode = session?.authenticated === false
    && session.authorizationEnforced === false
    && anonymousBrowsingEnabled
  const accountKey = isActiveAccount && session?.identity
    ? `${session.identity.issuer}:${session.identity.subject}`
    : null
  const isAdmin = isActiveAccount && session?.user?.role === 'admin'
  const isPersonalRatingsPath = location.pathname === '/account/personal-ratings' || location.pathname === '/account/personal-ratings/import'
  const personalNavigation: { path: string; label: string }[] = isActiveAccount ? [
    ...recommendationPages,
    { path: '/favorites', label: 'Favorites' },
    { path: '/account/ignored-movies', label: 'Ignored' },
    { path: '/account/personal-ratings', label: 'Personal ratings' },
  ] : []
  const isAdministrationPath = location.pathname.startsWith('/configuration') || location.pathname === '/history'
  const section: Section = isAdministrationPath
    ? 'administration'
    : location.pathname.startsWith('/account')
      ? 'account'
      : sections.find((item) => item.path === location.pathname)?.id ?? 'catalog'
  const administrationPage = isAdmin ? administrationPages.find((page) => page.path === location.pathname) : undefined
  const recommendationPage = recommendationPages.find((page) => page.path === location.pathname)
  const requestedScanRunId = Number(searchParams.get('scanRunId'))
  const historyScanRunId = Number.isSafeInteger(requestedScanRunId) && requestedScanRunId > 0
    ? requestedScanRunId
    : null
  const content = sectionContent[section]
  const pageContent = location.pathname === '/account/personal-ratings'
    ? { eyebrow: 'PERSONAL', title: 'Personal ratings', description: '' }
    : location.pathname === '/account/personal-ratings/import'
      ? { eyebrow: 'PERSONAL', title: 'Import ratings', description: '' }
      : location.pathname === '/account/ignored-movies'
        ? { eyebrow: 'PERSONAL', title: 'Ignored titles', description: '' }
        : recommendationPage
          ? { eyebrow: '', title: recommendationPage.label, description: '' }
          : content
  const title = administrationPage?.label ?? pageContent.title
  const description = administrationPage?.description ?? pageContent.description
  const visibleRecommendationCount = recommendationPage && recommendationResultCount?.mediaType === recommendationPage.mediaType
    ? recommendationResultCount.totalCount
    : null
  const registrationSession = session?.authenticated && session.accountState === 'unmatched' ? session : null
  const recoveryDiagnostic = session === null ? authDiagnostic : null
  function continueWithoutSigningIn() {
    window.sessionStorage.setItem(anonymousBrowsingStorageKey, 'true')
    setAnonymousBrowsingEnabled(true)
    navigate('/catalog')
  }
  const breadcrumbContext = recoveryDiagnostic
    ? 'SIGN-IN DIAGNOSTICS'
    : !authChecked
      ? 'SIGN-IN CHECK'
      : isAnonymousOpenMode
        ? content.eyebrow
      : !isActiveAccount
        ? session?.authenticated ? 'ACCOUNT ACCESS' : 'WELCOME'
        : `${section === 'account' || section === 'favorites' ? content.title : content.eyebrow}${administrationPage ? ` / ${administrationPage.label.toUpperCase()}` : ''}`
  const showAuthStatus = !authChecked || Boolean(session?.authenticated) || isAnonymousOpenMode || recoveryDiagnostic !== null
  const isAccessGated = !authChecked || (!isActiveAccount && !isAnonymousOpenMode)

  return (
    <IgnoredMoviesProvider accountKey={accountKey} key={accountKey ?? 'no-active-owner'}>
    <FavoriteProvider accountKey={accountKey} key={accountKey ?? 'no-active-owner'}>
    <div className={`app-shell${isAccessGated ? ' is-gated' : ''}`}>
      {!isAccessGated && <aside aria-label="Site navigation" className="sidebar">
        <NavLink className="brand" to="/catalog">
          <span className="brand-mark" aria-hidden="true">MD</span>
          <span className="brand-name">MediaDock</span>
        </NavLink>

        <nav className="primary-nav" aria-label="Main navigation">
          <div className="sidebar-label nav-group-heading sidebar-label-first">CATALOGS</div>
          {catalogNavigation.map((item, index) => <MainNavigationItem
            index={index}
            isPersonalRatingsPath={isPersonalRatingsPath}
            item={item}
            key={item.path}
          />)}
          {personalNavigation.length > 0 && <>
            <div className="sidebar-label nav-group-heading">PERSONAL</div>
            {personalNavigation.map((item, index) => <MainNavigationItem
              index={index + catalogNavigation.length}
              isPersonalRatingsPath={isPersonalRatingsPath}
              item={item}
              key={item.path}
            />)}
          </>}
        </nav>

        {isAdmin && (
          <div className="configuration-nav-group">
            <div className="sidebar-label">ADMINISTRATION</div>
            <nav aria-label="Administration section navigation" className="admin-root-nav">
              <NavLink
                aria-current={section === 'administration' ? 'page' : undefined}
                className={`nav-item${section === 'administration' ? ' is-active' : ''}`}
                end
                to="/configuration/system"
              >
                <span className="nav-number">09</span>
                <span>Administration</span>
              </NavLink>
            </nav>
            {section === 'administration' && (
              <nav aria-label="Administration navigation" className="configuration-nav">
                {administrationPages.map((page) => (
                  <NavLink
                    className={({ isActive }) => `configuration-nav-item${isActive ? ' is-active' : ''}`}
                    end
                    key={page.path}
                    to={page.path}
                  >
                    {page.label}
                  </NavLink>
                ))}
              </nav>
            )}
          </div>
        )}

        <div className="sidebar-footer">
          <span className="status-mark" aria-hidden="true" />
          <span>Local instance</span>
          <span className="status-caption">API-backed</span>
        </div>
      </aside>}

      <main className="main-shell">
        <header className="topbar">
          <div className="topbar-content">
            {isActiveAccount ? (
              <nav aria-label="Breadcrumb" className="breadcrumb">
                <NavLink to="/catalog">MediaDock</NavLink>
                <span aria-hidden="true" className="breadcrumb-separator">/</span>
                <span aria-current="page" className="breadcrumb-current">{breadcrumbContext}</span>
              </nav>
            ) : (
              <div className="breadcrumb">
                <span className="breadcrumb-brand">MediaDock</span>
                <span aria-hidden="true" className="breadcrumb-separator">/</span>
                <span className="breadcrumb-current">{breadcrumbContext}</span>
              </div>
            )}
            <div className="topbar-actions">
              <ColorThemeSwitcher />
              {showAuthStatus && <AuthStatus onSessionChange={onSessionChange} />}
            </div>
          </div>
        </header>

        {authChecked && (isActiveAccount || isAnonymousOpenMode) && session?.authorizationEnforced !== true && (
          <aside className="open-mode-warning" role="note">
            Access control is disabled: shared, system, and administration APIs are not authorization-protected. Keep the API within its configured network boundary. Favorites, ignored movies, and personal ratings still require an active linked account and remain owner-scoped.
          </aside>
        )}

        {!authChecked ? (
          <div className="session-check" role="status">Checking sign-in status</div>
        ) : recoveryDiagnostic ? (
          <AuthRecoveryScreen diagnostic={recoveryDiagnostic} />
        ) : !session?.authenticated && !isAnonymousOpenMode ? (
          location.pathname === '/' || location.pathname === '/login'
            ? <WelcomePage
              anonymousAccessEnabled={session?.authorizationEnforced === false}
              onContinueWithoutSigningIn={continueWithoutSigningIn}
              signInEnabled={Boolean(session?.signInEnabled)}
            />
            : <Navigate replace to="/login" />
        ) : registrationSession ? (
          <RegistrationGate onSessionChange={onSessionChange} session={registrationSession} />
        ) : !isActiveAccount && !isAnonymousOpenMode ? (
          <AccountAccessGate session={session} />
        ) : <div className="page-content">
          {authDiagnostic && (
            <section aria-label="Sign-in diagnostic" className="auth-diagnostic-notice" role="alert">
              <strong>{authDiagnostic.message}</strong>
              <AuthDiagnosticDetails diagnostic={authDiagnostic} />
            </section>
          )}
          {location.pathname !== '/catalog' && location.pathname !== '/imdb-titles' && <div className="page-heading">
            <div className={recommendationPage ? 'page-heading-copy' : undefined}>
              {pageContent.eyebrow && <p className="eyebrow">{pageContent.eyebrow}</p>}
              <h1>{title}</h1>
              {description && <p className="page-description">{description}</p>}
              {visibleRecommendationCount !== null && <span className="result-count page-heading-count">{visibleRecommendationCount.toLocaleString()} recommendations</span>}
            </div>
          </div>}

          <Routes>
            <Route path="/" element={<Navigate replace to="/catalog" />} />
            <Route path="/login" element={<Navigate replace to="/catalog" />} />
            <Route path="/catalog" element={<CatalogView canDeleteTitles={isAdmin} canViewHistory={isAdmin} />} />
            <Route path="/oscar" element={<OscarCatalogView />} />
            <Route path="/golden-globes" element={<GoldenGlobeCatalogView />} />
            <Route path="/imdb-titles" element={<ImdbTitlesCatalogView canDeleteTitles={isAdmin} hasActiveAccount={Boolean(isActiveAccount)} />} />
            <Route path="/tv-guide" element={<EpgView key={accountKey ?? 'no-active-account'} hasActiveAccount={Boolean(isActiveAccount)} isAdmin={isAdmin || isAnonymousOpenMode} />} />
            <Route path="/favorites" element={isActiveAccount
              ? <FavoritesView />
              : <RouteAccessRequired message="Sign in with an active linked account to view favorites." title="Favorites unavailable" />} />
            <Route path="/account/ignored-movies" element={(
              <ActiveAccountArea
                isActiveAccount={isActiveAccount}
                message="Sign in with an active linked account to manage ignored titles."
                title="Ignore list unavailable"
              >
                <IgnoredMoviesView />
              </ActiveAccountArea>
            )} />
            <Route path="/configuration/personal-ratings" element={<Navigate replace to="/account/personal-ratings" />} />
            <Route path="/account" element={<Navigate replace to="/account/personal-ratings" />} />
            <Route path="/account/recommendations" element={<Navigate replace to="/account/recommendations/movies" />} />
            {recommendationPages.map((page) => <Route
              element={<PersonalRecommendationsRoute
                accountKey={accountKey}
                isActiveAccount={Boolean(isActiveAccount)}
                mediaType={page.mediaType}
                onResultCountChange={setRecommendationResultCount}
              />}
              key={page.path}
              path={page.path}
            />)}
            <Route path="/account/personal-ratings" element={(
              <ActiveAccountArea
                isActiveAccount={isActiveAccount}
                message="Sign in with an active linked account to manage personal IMDb ratings."
                title="Personal ratings unavailable"
              >
                <PersonalRatingsView key={accountKey ?? 'no-active-account'} />
              </ActiveAccountArea>
            )} />
            <Route path="/account/personal-ratings/import" element={(
              <ActiveAccountArea
                isActiveAccount={isActiveAccount}
                message="Sign in with an active linked account to import personal IMDb ratings."
                title="Personal ratings import unavailable"
              >
                <PersonalRatingsImportView key={accountKey ?? 'no-active-account'} />
              </ActiveAccountArea>
            )} />
            <Route path="/configuration" element={<AdminArea isAdmin={isAdmin}><Navigate replace to="/configuration/system" /></AdminArea>} />
            <Route path="/configuration/dashboard" element={<AdminArea isAdmin={isAdmin}><MovieTablesDashboardView /></AdminArea>} />
            <Route path="/configuration/torrent" element={(
              <AdminArea isAdmin={isAdmin}>
                <SourceSettingsView onOpenHistory={(scanRunId) => navigate(scanRunId ? `/history?scanRunId=${scanRunId}` : '/history')} />
              </AdminArea>
            )} />
            <Route path="/configuration/ingestion" element={<AdminArea isAdmin={isAdmin}><IngestionSettingsView /></AdminArea>} />
            <Route path="/configuration/recommendations" element={<AdminArea isAdmin={isAdmin}><RecommendationSettingsView /></AdminArea>} />
            <Route path="/configuration/omdb" element={<AdminArea isAdmin={isAdmin}><OmdbProviderView /></AdminArea>} />
            <Route path="/configuration/gemini" element={<AdminArea isAdmin={isAdmin}><GeminiProviderView /></AdminArea>} />
            <Route path="/configuration/gemini-prompt" element={<AdminArea isAdmin={isAdmin}><GeminiPromptView /></AdminArea>} />
            <Route path="/configuration/system" element={<AdminArea isAdmin={isAdmin}><SystemSettingsView /></AdminArea>} />
            <Route path="/configuration/users" element={<AdminArea isAdmin={isAdmin}><UsersView /></AdminArea>} />
            <Route path="/history" element={(
              <AdminArea isAdmin={isAdmin}>
                <HistoryView scanRunId={historyScanRunId} onClearScanRun={() => setSearchParams({})} />
              </AdminArea>
            )} />
            <Route path="*" element={<Navigate replace to="/catalog" />} />
          </Routes>
        </div>}
      </main>
    </div>
    </FavoriteProvider>
    </IgnoredMoviesProvider>
  )
}

function App() {
  return <AppContent />
}

export default App
