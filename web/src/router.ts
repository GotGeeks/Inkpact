import {
  createRouter,
  createWebHistory,
  type RouteLocationNormalized,
  type RouteLocationRaw,
  type Router,
  type RouterHistory,
} from 'vue-router'
import { ApiError } from './api'
import { useAuthStore } from './stores/auth'

/**
 * Where to go after signing in: only a path inside this app. Anything else, such as "//evil.example",
 * "/\evil.example" or "https://evil.example", is ignored, so the login page cannot be used to send
 * someone to another site.
 */
export function safeRedirect(value: unknown): string | null {
  if (typeof value !== 'string') return null
  if (!/^\/(?![/\\])/.test(value)) return null
  if (/[\u0000-\u001f\\]/.test(value)) return null
  if (/^\/(login|setup)(\/|\?|#|$)/.test(value)) return null
  return value
}

/** The login page, coming back to `fullPath` after signing in (the start page needs no such note). */
export function loginRoute(fullPath?: string): RouteLocationRaw {
  return { name: 'login', query: fullPath && fullPath !== '/' ? { redirect: fullPath } : {} }
}

/**
 * Starts loading the views of an address. The router itself only does that once the guard below is done, and as the app
 * starts that one waits for the server's answer first. A failure is left to the router, which asks for the same views again.
 */
function preloadViews(to: RouteLocationNormalized) {
  for (const { components } of to.matched) {
    const view = components?.default
    // Every view of this router is lazy: a function that imports it, until it is there.
    if (typeof view === 'function') void (view as () => Promise<unknown>)().catch(() => undefined)
  }
}

/**
 * The page view, and after it the editor, which the view shows once the server has answered for the page. The editor is
 * the largest part of the app, so it is fetched while those answers are on their way, but not before the view itself.
 */
function pageView() {
  const view = import('./pages/PageView.vue')
  view.then(() => import('./editor/PageEditor.vue')).catch(() => undefined)
  return view
}

export function createAppRouter(history: RouterHistory = createWebHistory()): Router {
  const router = createRouter({
    history,
    routes: [
      {
        path: '/',
        // The sidebar and the page area: everything that needs a signed-in person lives inside it.
        component: () => import('./layout/AppShell.vue'),
        children: [
          { path: '', name: 'home', component: () => import('./pages/StartPage.vue') },
          { path: 'p/:pageId', name: 'page', component: pageView },
          { path: 'trash', name: 'trash', component: () => import('./pages/TrashView.vue') },
          { path: 'tags', name: 'tags', component: () => import('./tags/TagsView.vue') },
          { path: 'tags/:tagId', name: 'tag', component: () => import('./tags/TagView.vue') },
          { path: 'todos', name: 'todos', component: () => import('./todos/TodosView.vue') },
          {
            // The way back from the identity provider is `/settings?oidc=<code>` (run 2.8): the redirect keeps the query, and the
            // account section reads it.
            path: 'settings',
            component: () => import('./settings/SettingsPage.vue'),
            children: [
              { path: '', name: 'settings', redirect: { name: 'settingsAccount' } },
              {
                path: 'account',
                name: 'settingsAccount',
                component: () => import('./settings/AccountSection.vue'),
              },
              {
                path: 'display',
                name: 'settingsDisplay',
                component: () => import('./settings/DisplaySection.vue'),
              },
              {
                path: 'reminders',
                name: 'settingsReminders',
                component: () => import('./settings/RemindersTab.vue'),
              },
              {
                path: 'workspace',
                name: 'settingsWorkspace',
                component: () => import('./settings/WorkspaceSection.vue'),
              },
              {
                path: 'history',
                name: 'settingsHistory',
                component: () => import('./settings/HistorySection.vue'),
              },
              {
                path: 'about',
                name: 'settingsAbout',
                component: () => import('./settings/AboutSection.vue'),
              },
            ],
          },
          {
            // The administrator's page (run 2.9): anyone may open the address, the server only answers the administrator.
            path: 'admin',
            component: () => import('./admin/AdminPage.vue'),
            children: [
              { path: '', name: 'admin', redirect: { name: 'adminPeople' } },
              {
                path: 'people',
                name: 'adminPeople',
                component: () => import('./admin/PeopleSection.vue'),
              },
              {
                path: 'storage',
                name: 'adminStorage',
                component: () => import('./admin/StorageSection.vue'),
              },
              {
                path: 'backups',
                name: 'adminBackups',
                component: () => import('./admin/BackupsSection.vue'),
              },
              {
                path: 'log',
                name: 'adminLog',
                component: () => import('./admin/SecurityLog.vue'),
              },
            ],
          },
          {
            // The import's id is in the address, so that a reload shows the same import again.
            path: 'import/joplin/:importId?',
            name: 'import',
            component: () => import('./pages/ImportPage.vue'),
          },
        ],
      },
      { path: '/login', name: 'login', component: () => import('./pages/LoginPage.vue') },
      {
        path: '/forgot-password',
        name: 'forgotPassword',
        component: () => import('./pages/ForgotPasswordPage.vue'),
      },
      {
        // The links in the mails (run 2.10): the token is in the fragment, as in a share link.
        path: '/reset-password',
        name: 'resetPassword',
        component: () => import('./pages/ResetPasswordPage.vue'),
      },
      {
        path: '/confirm-email',
        name: 'confirmEmail',
        component: () => import('./pages/ConfirmEmailPage.vue'),
      },
      { path: '/setup', name: 'setup', component: () => import('./pages/SetupPage.vue') },
      {
        // An invite link (run 2.1): `/invite#<token>`. Open to everyone, signed in or not, as the page says what to do in each case.
        path: '/invite',
        name: 'invite',
        component: () => import('./pages/InvitePage.vue'),
      },
      {
        // A link from before run 2.10a. They work for seven days, so this can go in 2.11.
        path: '/invite/:token',
        redirect: (to) => ({ name: 'invite', hash: `#${String(to.params.token)}` }),
      },
      {
        // A share link (run 2.4): `/s#<token>`, the token in the fragment, which the browser never sends. Open to everyone:
        // whoever has the link needs no account.
        path: '/s',
        name: 'link',
        component: () => import('./sharing/LinkOpenPage.vue'),
      },
      {
        // What the link shows once it is open, by the link's cookie: a reload or a return within its session needs no token.
        path: '/s/:linkId/:pageId?',
        name: 'linkPage',
        component: () => import('./sharing/GuestView.vue'),
      },
      {
        path: '/offline',
        name: 'offline',
        component: () => import('./offline/OfflineUnavailable.vue'),
      },
      { path: '/:pathMatch(.*)*', redirect: { name: 'home' } },
    ],
  })

  router.beforeEach(async (to): Promise<boolean | RouteLocationRaw> => {
    const auth = useAuthStore()
    if (!auth.loaded) {
      preloadViews(to)
      try {
        await auth.load()
      } catch (error) {
        // A server that is there but broken (its database is down, say) leaves the saved pages just as readable. A refusal
        // (4xx) never opens them.
        const unavailable =
          error instanceof ApiError && (error.code === 'network_error' || error.status >= 500)
        if (!unavailable) throw error
        auth.enterOffline()
      }
    }

    // A share link is the same for everyone, signed in or not, and online only: its pages say what to do in each case.
    if (to.name === 'link' || to.name === 'linkPage') return true

    // So are the links in a mail. Sending someone on from here would put the token in the address of the next page, where the server
    // sees it.
    if (to.name === 'resetPassword' || to.name === 'confirmEmail') return true

    // The cached identity only selects a local partition. Offline routes never grant access to server operations.
    if (auth.offline) {
      // The invite's page asks the server again itself. Sent on from here, its key would be in the address of the next page.
      if (to.name === 'invite') return true
      return to.name === 'page' || to.name === 'offline'
        ? true
        : { name: 'offline', query: { redirect: to.fullPath } }
    }

    if (to.name === 'offline') return safeRedirect(to.query.redirect) ?? { name: 'home' }

    if (auth.setupRequired) {
      return to.name === 'setup' ? true : { name: 'setup' }
    }

    if (!auth.user) {
      if (to.name === 'login' || to.name === 'invite' || to.name === 'forgotPassword') return true
      // The setup page is closed once an account exists.
      return loginRoute(to.name === 'setup' ? undefined : to.fullPath)
    }

    if (to.name === 'login' || to.name === 'setup') {
      return safeRedirect(to.query.redirect) ?? { name: 'home' }
    }

    return true
  })

  return router
}
