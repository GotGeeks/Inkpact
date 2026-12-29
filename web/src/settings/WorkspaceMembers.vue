<script setup lang="ts">
import {
  DropdownMenuContent,
  DropdownMenuPortal,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui'
import { computed, nextTick, onMounted, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import AppIcon from '../components/AppIcon.vue'
import { useErrorMessage } from '../errors'
import { useAuthStore } from '../stores/auth'
import { useTreeStore } from '../stores/tree'
import type { Member, MemberRole } from './members'

/**
 * The members of the workspace that is open (run 2.1), for everyone in it: name, email, role and "you". Its owner changes
 * a member's role, removes members and can make one of them the owner instead (run 2.9c), the last two behind a confirmation
 * in the row; anyone else can leave it, behind a confirmation too.
 */
const props = defineProps<{ workspaceId: string; workspaceName: string; isOwner: boolean }>()

const { t, locale } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()
const tree = useTreeStore()
const router = useRouter()
const codeOf = (error: unknown) => (error instanceof ApiError ? error.code : 'unknown')
const base = () => `/api/workspaces/${encodeURIComponent(props.workspaceId)}/members`

const dateFormat = computed(() => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium' }))

// The keys written out, so the lint rule that finds unused translations can see them.
function roleName(role: MemberRole): string {
  switch (role) {
    case 'owner':
      return t('settings.members.owner')
    case 'editor':
      return t('settings.members.editor')
    default:
      return t('settings.members.viewer')
  }
}

const members = ref<Member[] | null>(null)
const loadError = ref(false)
const busy = ref(false)
/** What is being asked about: a member to remove, a member to hand the workspace over to, or leaving it. */
type Question = `remove-${string}` | `hand-over-${string}` | 'leave'
const confirming = ref<Question | null>(null)
const done = ref<string | null>(null)
const actionError = ref<string | null>(null)
const listHeading = useTemplateRef<HTMLElement>('listHeading')

async function load() {
  loadError.value = false
  try {
    members.value = await api<Member[]>('GET', base())
  } catch {
    loadError.value = true
  }
}

onMounted(load)

/** After the list changes under the person's hands, the focus goes to its heading rather than to the page. */
async function afterChange() {
  confirming.value = null
  await load()
  await nextTick()
  listHeading.value?.focus()
}

async function changeRole(member: Member, role: unknown) {
  if (role === member.role || (role !== 'editor' && role !== 'viewer')) return
  busy.value = true
  done.value = null
  actionError.value = null
  try {
    await api('PATCH', `${base()}/${encodeURIComponent(member.userId)}`, { role })
    done.value =
      role === 'editor'
        ? t('settings.members.nowEditor', { name: member.displayName })
        : t('settings.members.nowViewer', { name: member.displayName })
  } catch (error) {
    const code = codeOf(error)
    if (code === 'member_not_found') done.value = t('settings.members.alreadyGone')
    else actionError.value = message(code)
  } finally {
    busy.value = false
  }
  // Read again either way: a refused change puts the menu back on the role the member has.
  await load()
}

async function ask(which: Question) {
  done.value = null
  actionError.value = null
  confirming.value = which
  await nextTick()
  document.getElementById(`confirm-${which}`)?.focus()
}

async function cancel() {
  const which = confirming.value
  confirming.value = null
  await nextTick()
  document.getElementById(which === 'leave' ? 'leave-workspace' : `${which}`)?.focus()
}

async function remove(member: Member) {
  busy.value = true
  actionError.value = null
  try {
    await api('DELETE', `${base()}/${encodeURIComponent(member.userId)}`)
    done.value = t('settings.members.removed', { name: member.displayName })
  } catch (error) {
    const code = codeOf(error)
    if (code === 'member_not_found') done.value = t('settings.members.alreadyGone')
    else actionError.value = message(code)
  } finally {
    busy.value = false
  }
  await afterChange()
}

/** Makes a member the owner, and the person an editor: the list of workspaces is read again, as it has their role. */
async function handOver(member: Member) {
  busy.value = true
  actionError.value = null
  try {
    await api('POST', `/api/workspaces/${encodeURIComponent(props.workspaceId)}/owner`, {
      userId: member.userId,
    })
    done.value = t('settings.members.handedOver', { name: member.displayName })
    await tree.refreshWorkspaces().catch(() => undefined)
  } catch (error) {
    const code = codeOf(error)
    if (code === 'member_not_found') done.value = t('settings.members.alreadyGone')
    else actionError.value = message(code)
  } finally {
    busy.value = false
  }
  await afterChange()
}

async function leave() {
  const userId = auth.user?.id
  if (!userId) return
  busy.value = true
  actionError.value = null
  try {
    // Already gone (left in another tab, or removed meanwhile) is what the person wanted. The tree opens their own one, and
    // the start page shows it.
    await tree.giveUpWorkspace(props.workspaceId, () =>
      api('DELETE', `${base()}/${encodeURIComponent(userId)}`),
    )
  } catch (error) {
    actionError.value = message(codeOf(error))
    return
  } finally {
    busy.value = false
  }
  await router.push({ name: 'home' })
}

const row = 'flex flex-col gap-space-xs border-b border-border-subtle py-space-md last:border-b-0'
const menuItem =
  'flex min-h-11 cursor-pointer items-center gap-space-sm rounded px-space-md text-body-sm outline-none data-[highlighted]:bg-surface-container-high md:min-h-8'
</script>

<template>
  <div class="flex flex-col gap-space-sm" data-testid="workspace-members">
    <h3
      ref="listHeading"
      tabindex="-1"
      class="text-label-md focus-visible:outline-2 focus-visible:outline-primary"
    >
      {{ t('settings.members.title') }}
    </h3>

    <div v-if="loadError" role="alert" class="flex flex-col items-start gap-space-sm text-body-sm">
      <p>{{ t('settings.members.loadFailed') }}</p>
      <AppButton @click="load">{{ t('settings.retry') }}</AppButton>
    </div>
    <p v-else-if="!members" role="status" class="text-body-sm">{{ t('settings.loading') }}</p>
    <template v-else>
      <p v-if="done" role="status" class="text-body-sm" data-testid="members-done">{{ done }}</p>
      <p v-if="actionError" role="alert" class="text-body-sm text-error">{{ actionError }}</p>

      <ul class="flex flex-col">
        <li v-for="member in members" :key="member.userId" :class="row" data-testid="member">
          <p class="text-body-lg">
            {{ member.displayName }}
            <span
              v-if="member.you"
              class="ms-space-xs rounded-sm bg-surface-container-high px-space-xs text-label-xs text-on-surface-variant"
              >{{ t('settings.members.you') }}</span
            >
          </p>
          <p class="text-body-sm text-on-surface-variant">{{ member.email }}</p>
          <p class="text-body-sm text-on-surface-variant">
            {{
              t('settings.members.joined', {
                role: roleName(member.role),
                date: dateFormat.format(new Date(member.joinedAt)),
              })
            }}
          </p>
          <div
            v-if="isOwner && member.role !== 'owner'"
            class="flex flex-wrap items-center gap-space-sm"
          >
            <DropdownMenuRoot>
              <DropdownMenuTrigger as-child>
                <AppButton
                  :disabled="busy"
                  data-testid="member-role"
                  class="inline-flex items-center gap-space-xs"
                >
                  <!-- Named by what it shows too: "Role of Anna Editor". -->
                  <span class="sr-only">{{
                    t('settings.members.roleFor', { name: member.displayName })
                  }}</span>
                  {{ roleName(member.role) }}
                  <AppIcon name="chevron" class="shrink-0 rotate-90 text-on-surface-variant" />
                </AppButton>
              </DropdownMenuTrigger>
              <DropdownMenuPortal>
                <DropdownMenuContent
                  side="bottom"
                  align="start"
                  :side-offset="4"
                  class="z-50 min-w-48 rounded-md border border-border-subtle bg-surface-elevated p-space-xs text-on-surface shadow-lg"
                >
                  <DropdownMenuRadioGroup
                    :model-value="member.role"
                    @update:model-value="changeRole(member, $event)"
                  >
                    <DropdownMenuRadioItem
                      v-for="choice in ['editor', 'viewer'] as const"
                      :key="choice"
                      :value="choice"
                      :class="menuItem"
                    >
                      <span class="flex-1">{{ roleName(choice) }}</span>
                      <AppIcon
                        v-if="choice === member.role"
                        name="check"
                        class="shrink-0 text-primary"
                      />
                    </DropdownMenuRadioItem>
                  </DropdownMenuRadioGroup>
                </DropdownMenuContent>
              </DropdownMenuPortal>
            </DropdownMenuRoot>
            <AppButton
              v-if="confirming !== `hand-over-${member.userId}`"
              :id="`hand-over-${member.userId}`"
              :disabled="busy"
              :aria-label="t('settings.members.handOverFor', { name: member.displayName })"
              @click="ask(`hand-over-${member.userId}`)"
            >
              {{ t('settings.members.handOver') }}
            </AppButton>
            <AppButton
              v-if="confirming !== `remove-${member.userId}`"
              :id="`remove-${member.userId}`"
              :disabled="busy"
              :aria-label="t('settings.members.removeFor', { name: member.displayName })"
              @click="ask(`remove-${member.userId}`)"
            >
              {{ t('settings.members.remove') }}
            </AppButton>
          </div>
          <div
            v-if="
              confirming === `remove-${member.userId}` ||
              confirming === `hand-over-${member.userId}`
            "
            role="group"
            :aria-labelledby="`confirm-${confirming}`"
            class="flex flex-col gap-space-sm"
          >
            <p
              :id="`confirm-${confirming}`"
              tabindex="-1"
              class="text-body-sm focus-visible:outline-2 focus-visible:outline-primary"
            >
              {{
                confirming === `remove-${member.userId}`
                  ? t('settings.members.confirmRemove', { name: member.displayName })
                  : t('settings.members.confirmHandOver', {
                      name: member.displayName,
                      workspace: workspaceName,
                    })
              }}
            </p>
            <div class="flex flex-wrap gap-space-sm">
              <AppButton
                v-if="confirming === `remove-${member.userId}`"
                variant="primary"
                :disabled="busy"
                @click="remove(member)"
              >
                {{ t('settings.members.remove') }}
              </AppButton>
              <AppButton v-else variant="primary" :disabled="busy" @click="handOver(member)">
                {{ t('settings.members.handOver') }}
              </AppButton>
              <AppButton :disabled="busy" @click="cancel">{{ t('settings.cancel') }}</AppButton>
            </div>
          </div>
        </li>
      </ul>
    </template>

    <template v-if="!isOwner">
      <AppButton
        v-if="confirming !== 'leave'"
        id="leave-workspace"
        class="self-start"
        :disabled="busy"
        @click="ask('leave')"
      >
        {{ t('settings.members.leave') }}
      </AppButton>
      <div
        v-else
        role="group"
        aria-labelledby="confirm-leave"
        class="flex flex-col gap-space-sm rounded border border-border-subtle p-space-md"
      >
        <p
          id="confirm-leave"
          tabindex="-1"
          class="text-body-sm focus-visible:outline-2 focus-visible:outline-primary"
        >
          {{ t('settings.members.confirmLeave', { workspace: workspaceName }) }}
        </p>
        <div class="flex flex-wrap gap-space-sm">
          <AppButton variant="primary" :disabled="busy" @click="leave">
            {{ busy ? t('settings.members.leaving') : t('settings.members.leave') }}
          </AppButton>
          <AppButton :disabled="busy" @click="cancel">{{ t('settings.cancel') }}</AppButton>
        </div>
      </div>
    </template>
  </div>
</template>
