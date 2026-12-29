<script setup lang="ts">
import {
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuPortal,
  DropdownMenuRoot,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from 'reka-ui'
import { computed, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import { useAdminStatusStore } from '../stores/adminStatus'
import { useAuthStore } from '../stores/auth'
import { useNotificationsStore } from '../stores/notifications'
import { useVersionStore } from '../stores/version'
import { useSignOut } from './signOut'

/** `barItem`: the classes of an entry in the bar of the phone's menu, where the button is one: an icon over the name. */
defineProps<{ barItem?: string }>()
const emit = defineEmits<{ navigate: [] }>()

const { t } = useI18n()
const auth = useAuthStore()
const notifications = useNotificationsStore()
const signOut = useSignOut()
const versions = useVersionStore()
const adminStatus = useAdminStatusStore()
const router = useRouter()

// Only the administrator is told of a newer release (run B.8) and of what needs them on the server (run 2.9): they are the one
// who can do something about it. Nobody else asks.
onMounted(() => {
  if (!auth.user?.isAdmin) return
  void versions.load()
  void adminStatus.load()
})
const update = computed(() => (auth.user?.isAdmin ? (versions.info?.update ?? null) : null))

async function openSettings() {
  // On a phone the menu sits in the drawer, which has to make way for the page.
  emit('navigate')
  await router.push({ name: 'settings' })
}

async function openAdmin() {
  emit('navigate')
  await router.push({ name: 'admin' })
}

async function leave(everywhere: boolean) {
  const { signedOut, error } = await signOut(everywhere)
  if (error) notifications.post({ type: 'error', code: error })
  if (!signedOut) return
  await router.replace({ name: 'login' })
}

const item =
  'flex min-h-11 cursor-pointer items-center rounded px-space-md text-body-sm outline-none data-[highlighted]:bg-surface-container-high md:min-h-8'
</script>

<template>
  <DropdownMenuRoot>
    <DropdownMenuTrigger as-child>
      <button
        type="button"
        :aria-label="t('user.menu', { name: auth.user?.displayName })"
        :class="
          barItem ??
          'flex min-h-11 w-full items-center gap-space-sm rounded px-space-md text-start text-body-sm text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary md:min-h-9'
        "
      >
        <AppIcon name="user" :class="barItem ? 'size-5' : ''" />
        <span
          class="truncate"
          :class="barItem ? 'max-w-full' : 'min-w-0 flex-1'"
          data-testid="user-name"
          >{{ auth.user?.displayName }}</span
        >
        <AppIcon v-if="!barItem" name="dots" />
      </button>
    </DropdownMenuTrigger>
    <DropdownMenuPortal>
      <DropdownMenuContent
        side="top"
        :align="barItem ? 'end' : 'start'"
        :side-offset="4"
        :collision-padding="barItem ? 8 : 0"
        class="z-50 max-h-[calc(100dvh-5rem)] max-w-(--reka-dropdown-menu-content-available-width) min-w-56 overflow-y-auto rounded-md border border-border-subtle bg-surface-elevated p-space-xs text-on-surface shadow-lg"
      >
        <DropdownMenuLabel class="px-space-md py-space-xs text-label-xs text-on-surface-variant">
          {{ t('user.signedInAs', { email: auth.user?.email }) }}
        </DropdownMenuLabel>
        <DropdownMenuSeparator class="my-space-xs h-px bg-border-subtle" />
        <!-- For everyone, with or without a workspace: the account section needs none (run B.9). -->
        <template v-if="auth.user">
          <DropdownMenuItem
            :aria-describedby="update ? 'update-hint' : undefined"
            data-testid="settings-item"
            :class="item"
            @select="openSettings"
            >{{ t('user.settings') }}</DropdownMenuItem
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
            <DropdownMenuItem
              :aria-describedby="adminStatus.needsAttention ? 'admin-hint' : undefined"
              data-testid="admin-item"
              :class="item"
              @select="openAdmin"
              >{{ t('admin.title') }}</DropdownMenuItem
            >
            <DropdownMenuLabel
              v-if="adminStatus.needsAttention"
              id="admin-hint"
              class="flex items-center gap-space-xs px-space-md pb-space-xs text-label-xs text-primary"
              ><span aria-hidden="true" class="size-2 shrink-0 rounded-full bg-primary"></span
              >{{ t('admin.menuHint') }}</DropdownMenuLabel
            >
          </template>
          <DropdownMenuSeparator class="my-space-xs h-px bg-border-subtle" />
        </template>
        <DropdownMenuItem :class="item" @select="leave(false)">{{
          t('user.logout')
        }}</DropdownMenuItem>
        <DropdownMenuItem :class="item" @select="leave(true)">{{
          t('user.logoutEverywhere')
        }}</DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>
</template>
