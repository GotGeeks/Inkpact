<script setup lang="ts">
import { nextTick, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useErrorMessage } from '../errors'
import { useDeleteAccount } from '../layout/signOut'

/**
 * Deleting one's own account (run 2.9c, decision 3): what goes and what stays, as the server works it out, and the
 * password. Someone without a password is sent to the administrator, whose own account cannot go: they do not get this.
 */
defineProps<{ hasPassword: boolean }>()

interface Preview {
  workspaces: number
  pages: number
  sharedPages: number
  handedOver: { id: string; name: string; newOwner: string }[]
}

const { t, n } = useI18n()
const message = useErrorMessage()
const router = useRouter()
const deleteAccount = useDeleteAccount()

const asking = ref(false)
const preview = ref<Preview | null>(null)
const previewFailed = ref(false)
const password = ref('')
const passwordError = ref<string | null>(null)
const error = ref<string | null>(null)
const busy = ref(false)
const question = useTemplateRef<HTMLElement>('question')

async function load() {
  previewFailed.value = false
  try {
    preview.value = await api<Preview>('GET', '/api/account/deletion')
  } catch {
    previewFailed.value = true
  }
}

async function ask() {
  password.value = ''
  passwordError.value = null
  error.value = null
  preview.value = null
  asking.value = true
  void load()
  await nextTick()
  question.value?.focus()
}

async function cancel() {
  asking.value = false
  await nextTick()
  document.getElementById('delete-account')?.focus()
}

async function remove() {
  if (busy.value) return
  busy.value = true
  passwordError.value = null
  error.value = null
  try {
    await deleteAccount(password.value)
    await router.replace({ name: 'login' })
  } catch (caught) {
    const text =
      caught instanceof ApiError
        ? message(caught.code, caught.retryAfterSeconds)
        : message('unknown')
    if (caught instanceof ApiError && caught.field === 'password') {
      passwordError.value = text
      await nextTick()
      document.getElementById('delete-account-password')?.focus()
    } else error.value = text
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="flex flex-col gap-space-sm" data-testid="delete-account">
    <h3 class="text-label-md">{{ t('settings.account.delete.title') }}</h3>
    <p v-if="!hasPassword" class="text-body-sm text-on-surface-variant">
      {{ t('settings.account.delete.noPassword') }}
    </p>
    <AppButton v-else-if="!asking" id="delete-account" class="self-start" @click="ask">
      {{ t('settings.account.delete.start') }}
    </AppButton>
    <form
      v-else
      class="flex flex-col gap-space-md rounded border border-error p-space-md"
      aria-labelledby="delete-account-question"
      novalidate
      @submit.prevent="remove"
    >
      <p
        id="delete-account-question"
        ref="question"
        tabindex="-1"
        class="text-body-lg focus-visible:outline-2 focus-visible:outline-primary"
      >
        {{ t('settings.account.delete.question') }}
      </p>
      <div v-if="previewFailed" role="alert" class="flex flex-col items-start gap-space-sm">
        <p class="text-body-sm">{{ t('settings.account.delete.previewFailed') }}</p>
        <AppButton @click="load">{{ t('settings.retry') }}</AppButton>
      </div>
      <p v-else-if="!preview" role="status" class="text-body-sm">{{ t('settings.loading') }}</p>
      <template v-else>
        <ul
          class="flex list-disc flex-col gap-space-xs ps-space-lg text-body-sm"
          data-testid="delete-account-preview"
        >
          <li>
            {{
              t(
                'settings.account.delete.goes',
                {
                  n: n(preview.workspaces),
                  pages: t('settings.account.delete.pages', { n: n(preview.pages) }, preview.pages),
                },
                preview.workspaces,
              )
            }}
          </li>
          <li v-if="preview.sharedPages > 0">
            {{
              t(
                'settings.account.delete.shared',
                { n: n(preview.sharedPages) },
                preview.sharedPages,
              )
            }}
          </li>
          <li v-for="workspace in preview.handedOver" :key="workspace.id" class="wrap-anywhere">
            {{
              t('settings.account.delete.handedOver', {
                workspace: workspace.name,
                name: workspace.newOwner,
              })
            }}
          </li>
          <li>{{ t('settings.account.delete.stays') }}</li>
        </ul>
        <TextField
          id="delete-account-password"
          v-model="password"
          type="password"
          autocomplete="current-password"
          :label="t('settings.account.delete.password')"
          :error="passwordError ?? undefined"
          required
        />
      </template>
      <p v-if="error" role="alert" class="text-body-sm text-error">{{ error }}</p>
      <div class="flex flex-wrap gap-space-sm">
        <SubmitButton v-if="preview && !previewFailed" :busy="busy">
          {{ busy ? t('settings.account.delete.deleting') : t('settings.account.delete.confirm') }}
        </SubmitButton>
        <AppButton :disabled="busy" @click="cancel">{{ t('settings.cancel') }}</AppButton>
      </div>
    </form>
  </div>
</template>
