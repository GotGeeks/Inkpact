<script setup lang="ts">
import {
  DropdownMenuLabel,
  DropdownMenuRoot,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from 'reka-ui'
import { computed, onMounted, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import AppMenu from '../components/AppMenu.vue'
import AppMenuItem from '../components/AppMenuItem.vue'
import { menuLabel, menuSeparator } from '../components/menu'
import { useAdminStatusStore } from '../stores/adminStatus'
import { useAuthStore } from '../stores/auth'
import { useNotificationsStore } from '../stores/notifications'
import { useTreeStore } from '../stores/tree'
import { useVersionStore } from '../stores/version'
import { useSignOut } from './signOut'
import WorkspacePicker from './WorkspacePicker.vue'

/**
 * `barItem`: the classes of an entry in the bar of a phone, where the button is one: an icon over the name. Its menu has the
 * workspaces too, which are at the top of the sidebar on a wide screen.
 */
defineProps<{ barItem?: string }>()

const { t } = useI18n()
const auth = useAuthStore()
const notifications = useNotificationsStore()
const signOut = useSignOut()
const versions = useVersionStore()
const adminStatus = useAdminStatusStore()
const router = useRouter()
const tree = useTreeStore()

/** In the sidebar the button is as wide as that, and the arrow of the menu points at the name in it. */
const name = useTemplateRef<HTMLElement>('name')
const button = useTemplateRef<HTMLButtonElement>('button')
const choosing = ref(false)

// Only the administrator is told of a newer release (run B.8) and of what needs them on the server (run 2.9): they are the one
// who can do something about it. Nobody else asks.
onMounted(() => {
  if (!auth.user?.isAdmin) return
  void versions.load()
  void adminStatus.load()
})
const update = computed(() => (auth.user?.isAdmin ? (versions.info?.update ?? null) : null))

const openSettings = () => router.push({ name: 'settings' })
const openAdmin = () => router.push({ name: 'admin' })

async function leave(everywhere: boolean) {
  const { signedOut, error } = await signOut(everywhere)
  if (error) notifications.post({ type: 'error', code: error })
  if (!signedOut) return
  await router.replace({ name: 'login' })
}
</script>

<template>
  <DropdownMenuRoot>
    <DropdownMenuTrigger as-child>
      <button
        ref="button"
        type="button"
        :aria-label="t('user.menu', { name: auth.user?.displayName })"
        :class="
          barItem ??
          'flex min-h-11 w-full items-center gap-space-sm rounded px-space-md text-start text-body-sm text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary md:min-h-9'
        "
      >
        <AppIcon name="user" :class="barItem ? 'size-5' : ''" />
        <span
          ref="name"
          class="truncate"
          :class="barItem ? 'max-w-full' : 'min-w-0'"
          data-testid="user-name"
          >{{ auth.user?.displayName }}</span
        >
      </button>
    </DropdownMenuTrigger>
    <AppMenu
      side="top"
      :align="barItem ? 'end' : 'start'"
      :reference="barItem ? undefined : (name ?? undefined)"
      :side-offset="barItem ? 2 : 9"
      class="min-w-56"
    >
      <DropdownMenuLabel :class="menuLabel">
        {{ t('user.signedInAs', { email: auth.user?.email }) }}
      </DropdownMenuLabel>
      <DropdownMenuSeparator :class="menuSeparator" />
      <template v-if="barItem">
        <!-- Its name is what it shows: "Workspace Household". -->
        <AppMenuItem icon="folder" data-testid="workspace-switcher" @select="choosing = true">
          <span class="block">{{ t('workspaces.label') }}</span>
          <span
            v-if="tree.workspace"
            class="block truncate text-label-xs text-on-surface-variant"
            data-testid="workspace-name"
            >{{ tree.workspace.name }}</span
          >
        </AppMenuItem>
        <DropdownMenuSeparator :class="menuSeparator" />
      </template>
      <!-- For everyone, with or without a workspace: the account section needs none (run B.9). -->
      <template v-if="auth.user">
        <AppMenuItem
          :aria-describedby="update ? 'update-hint' : undefined"
          data-testid="settings-item"
          icon="sliders"
          @select="openSettings"
          >{{ t('user.settings') }}</AppMenuItem
        >
        <!-- For the administrator, while a newer release is out: the settings screen says more. -->
        <DropdownMenuLabel
          v-if="update"
          id="update-hint"
          class="flex items-center gap-space-xs px-space-md pb-space-xs text-label-xs text-primary"
          ><span aria-hidden="true" class="size-2 shrink-0 rounded-full bg-primary"></span
          >{{ t('user.updateAvailable', { version: update.version }) }}</DropdownMenuLabel
        >
        <template v-if="auth.user.isAdmin">
          <AppMenuItem
            :aria-describedby="adminStatus.needsAttention ? 'admin-hint' : undefined"
            data-testid="admin-item"
            icon="shield"
            @select="openAdmin"
            >{{ t('admin.title') }}</AppMenuItem
          >
          <DropdownMenuLabel
            v-if="adminStatus.needsAttention"
            id="admin-hint"
            class="flex items-center gap-space-xs px-space-md pb-space-xs text-label-xs text-primary"
            ><span aria-hidden="true" class="size-2 shrink-0 rounded-full bg-primary"></span
            >{{ t('admin.menuHint') }}</DropdownMenuLabel
          >
        </template>
        <DropdownMenuSeparator :class="menuSeparator" />
      </template>
      <AppMenuItem icon="signOut" @select="leave(false)">{{ t('user.logout') }}</AppMenuItem>
      <AppMenuItem icon="devices" @select="leave(true)">{{
        t('user.logoutEverywhere')
      }}</AppMenuItem>
    </AppMenu>
  </DropdownMenuRoot>

  <WorkspacePicker v-if="barItem" v-model:open="choosing" @closed="button?.focus()" />
</template>
