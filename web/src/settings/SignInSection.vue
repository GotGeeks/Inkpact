<script setup lang="ts">
import { computed, nextTick, onMounted, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useOidc } from '../composables/useOidc'
import { useErrorMessage } from '../errors'
import { useAuthStore } from '../stores/auth'

/**
 * The person's login at the identity provider (run 2.8): linked to this account or not, with their password asked before either
 * changes. Only there when the server has a provider. `hasPassword` tells the account section whether there is a password to
 * change.
 */
const emit = defineEmits<{ hasPassword: [value: boolean] }>()

interface SignInMethods {
  hasPassword: boolean
  linked: boolean
}

const { t } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()
const oidc = useOidc()

const methods = ref<SignInMethods | null>(null)
const loadFailed = ref(false)
/** What the person came back with from the provider, or what the last change did. */
const done = ref<string | null>(null)
const error = ref<string | null>(null)
const asking = ref(false)
const password = ref('')
const passwordError = ref<string | null>(null)
const busy = ref(false)
const outcome = useTemplateRef<HTMLElement>('outcome')

const name = computed(() => oidc.name.value)
const title = computed(() =>
  auth.oidc?.name
    ? t('settings.signIn.title', { name: auth.oidc.name })
    : t('settings.signIn.titleUnnamed'),
)
const onlyWayIn = computed(() => !methods.value?.hasPassword || !auth.passwordLogin)

async function load() {
  loadFailed.value = false
  try {
    methods.value = await api<SignInMethods>('GET', '/api/account/sign-in')
    emit('hasPassword', methods.value.hasPassword)
  } catch {
    loadFailed.value = true
    emit('hasPassword', true)
  }
}

onMounted(async () => {
  const code = oidc.takeCode()
  if (code === 'linked') done.value = t('settings.signIn.linkedNow', { name: name.value })
  else if (code) error.value = oidc.messageFor(code)
  await load()
  // The page is long, and the person comes back to it from another site: what happened there is where they are now.
  if (code) await focusOutcome()
})

async function focusOutcome() {
  await nextTick()
  outcome.value?.focus()
}

async function ask() {
  done.value = null
  error.value = null
  asking.value = true
  await nextTick()
  document.getElementById('link-password')?.focus()
}

async function cancel() {
  asking.value = false
  password.value = ''
  passwordError.value = null
  await nextTick()
  document.getElementById('change-link')?.focus()
}

async function submit() {
  if (busy.value || oidc.leaving.value) return
  passwordError.value = null
  error.value = null
  const body = { currentPassword: password.value }
  busy.value = true
  try {
    if (methods.value?.linked) {
      await api('POST', '/api/account/oidc/unlink', body)
      done.value = t('settings.signIn.unlinkedNow')
      asking.value = false
      password.value = ''
      await load()
      await focusOutcome()
    } else {
      await oidc.start('/api/account/oidc/link', body)
      password.value = ''
    }
  } catch (caught) {
    const failure = caught instanceof ApiError ? caught : null
    const text = message(failure?.code ?? 'unknown', failure?.retryAfterSeconds)
    if (failure?.field === 'currentPassword') {
      passwordError.value = text
      await nextTick()
      document.getElementById('link-password')?.focus()
    } else {
      error.value = text
    }
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="flex flex-col gap-space-sm" data-testid="sign-in-methods">
    <h3 id="sign-in-methods" class="text-label-md">{{ title }}</h3>

    <div ref="outcome" tabindex="-1" class="focus-visible:outline-2 focus-visible:outline-primary">
      <p v-if="done" role="status" class="text-body-sm" data-testid="link-done">{{ done }}</p>
      <p v-if="error" role="alert" class="text-body-sm text-error" data-testid="link-error">
        {{ error }}
      </p>
    </div>

    <div v-if="loadFailed" role="alert" class="flex flex-col items-start gap-space-sm text-body-sm">
      <p>{{ t('settings.signIn.failed') }}</p>
      <AppButton @click="load">{{ t('settings.retry') }}</AppButton>
    </div>
    <p v-else-if="!methods" role="status" class="text-body-sm">{{ t('settings.loading') }}</p>
    <template v-else>
      <p class="text-body-sm text-on-surface-variant">
        <template v-if="methods.linked">
          {{ t('settings.signIn.linked', { name }) }}
          <template v-if="onlyWayIn">{{ t('settings.signIn.onlyWayIn') }}</template>
        </template>
        <template v-else-if="methods.hasPassword">
          {{
            auth.passwordLogin
              ? t('settings.signIn.explain', { name })
              : t('settings.signIn.explainOnlyWayIn', { name })
          }}
        </template>
        <template v-else>{{ t('settings.signIn.noPassword', { name }) }}</template>
      </p>

      <template v-if="methods.linked ? !onlyWayIn : methods.hasPassword">
        <AppButton v-if="!asking" id="change-link" class="self-start" @click="ask">
          {{ methods.linked ? t('settings.signIn.unlink') : t('settings.signIn.link', { name }) }}
        </AppButton>
        <form
          v-else
          class="flex flex-col gap-space-md rounded border border-border-subtle p-space-md"
          aria-labelledby="sign-in-methods"
          novalidate
          @submit.prevent="submit"
        >
          <TextField
            id="link-password"
            v-model="password"
            type="password"
            autocomplete="current-password"
            :label="t('settings.signIn.password')"
            :hint="
              methods.linked
                ? t('settings.signIn.unlinkHint')
                : t('settings.signIn.linkHint', { name })
            "
            :error="passwordError ?? undefined"
            required
          />
          <div class="flex flex-wrap gap-space-sm">
            <SubmitButton :busy="busy || oidc.leaving.value">
              {{
                methods.linked ? t('settings.signIn.unlink') : t('settings.signIn.link', { name })
              }}
            </SubmitButton>
            <AppButton :disabled="busy || oidc.leaving.value" @click="cancel">
              {{ t('settings.cancel') }}
            </AppButton>
          </div>
        </form>
      </template>
    </template>
  </div>
</template>
