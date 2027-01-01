<script setup lang="ts">
import { computed, nextTick, onMounted, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { api } from '../api'
import AppButton from '../components/AppButton.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useErrorMessage } from '../errors'
import { formatFileSize } from '../fileSize'
import type { Account } from './types'
import { codeOf } from './useAdminRead'

/**
 * How much the files of one person may take (run 2.9c, decision 5): as for everyone, a limit of their own, or none. The
 * server counts bytes; here it is typed in gigabytes, as the sizes in the app are shown.
 */
const props = defineProps<{ person: Account; quotaPerPerson: number }>()
const emit = defineEmits<{ saved: []; cancel: [] }>()

const GB = 1e9
const { t, locale } = useI18n()
const message = useErrorMessage()

type Choice = 'everyone' | 'own' | 'none'
const own = props.person.quotaBytes
const choice = ref<Choice>(own === null ? 'everyone' : own === 0 ? 'none' : 'own')
/** With the decimal sign of the language: what is typed may have either. */
const amount = ref(
  own
    ? new Intl.NumberFormat(locale.value, { maximumFractionDigits: 9, useGrouping: false }).format(
        own / GB,
      )
    : '',
)
const amountError = ref<string | null>(null)
const error = ref<string | null>(null)
const busy = ref(false)
const legend = useTemplateRef<HTMLElement>('legend')
const group = computed(() => `quota-choice-${props.person.id}`)
const amountId = computed(() => `quota-amount-${props.person.id}`)

onMounted(() => legend.value?.focus())

/**
 * The bytes for what was typed; null when it is no number above 0 that the server can keep. Either sign may start the
 * decimals, but the one that the language puts between thousands not before three digits: "1,000" is no 1 GB in English.
 */
function typedBytes(): number | null {
  const typed = amount.value.trim()
  const decimal = new Intl.NumberFormat(locale.value).format(0.5).charAt(1)
  if (new RegExp(`[${decimal === ',' ? '.' : ','}]\\d{3}$`).test(typed)) return null
  const text = typed.replace(',', '.')
  if (!/^(\d+\.?\d*|\.\d+)$/.test(text)) return null
  const bytes = Math.round(Number(text) * GB)
  return bytes > 0 && Number.isSafeInteger(bytes) ? bytes : null
}

async function save() {
  if (busy.value) return
  amountError.value = null
  error.value = null
  let bytes: number | null = choice.value === 'everyone' ? null : 0
  if (choice.value === 'own') {
    bytes = typedBytes()
    if (bytes === null) {
      amountError.value = t('admin.people.quota.invalid')
      await nextTick()
      document.getElementById(amountId.value)?.focus()
      return
    }
  }
  busy.value = true
  try {
    await api('PUT', `/api/admin/people/${encodeURIComponent(props.person.id)}/quota`, { bytes })
    emit('saved')
  } catch (caught) {
    error.value = message(codeOf(caught))
  } finally {
    busy.value = false
  }
}

const radio = 'flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9'
</script>

<template>
  <form
    class="flex flex-col gap-space-md rounded border border-border-subtle p-space-md"
    novalidate
    data-testid="person-quota"
    @submit.prevent="save"
  >
    <fieldset class="flex flex-col gap-space-xs">
      <legend
        ref="legend"
        tabindex="-1"
        class="mb-space-sm text-body-sm wrap-anywhere focus-visible:outline-2 focus-visible:outline-primary"
      >
        {{ t('admin.people.quota.question', { name: person.displayName }) }}
      </legend>
      <label :class="radio">
        <input
          v-model="choice"
          type="radio"
          :name="group"
          value="everyone"
          class="size-5 shrink-0 accent-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
        />
        {{
          quotaPerPerson > 0
            ? t('admin.people.quota.everyone', { size: formatFileSize(quotaPerPerson, locale) })
            : t('admin.people.quota.everyoneNone')
        }}
      </label>
      <label :class="radio">
        <input
          v-model="choice"
          type="radio"
          :name="group"
          value="own"
          class="size-5 shrink-0 accent-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
        />
        {{ t('admin.people.quota.own') }}
      </label>
      <label :class="radio">
        <input
          v-model="choice"
          type="radio"
          :name="group"
          value="none"
          class="size-5 shrink-0 accent-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
        />
        {{ t('admin.people.quota.none') }}
      </label>
    </fieldset>
    <TextField
      v-if="choice === 'own'"
      :id="amountId"
      v-model="amount"
      autocomplete="off"
      :label="t('admin.people.quota.amount')"
      :error="amountError ?? undefined"
      required
    />
    <p class="text-body-sm text-on-surface-variant">{{ t('admin.people.quota.note') }}</p>
    <p v-if="error" role="alert" class="text-body-sm text-error">{{ error }}</p>
    <div class="flex flex-wrap gap-space-sm">
      <SubmitButton :busy="busy">
        {{ busy ? t('settings.saving') : t('settings.save') }}
      </SubmitButton>
      <AppButton :disabled="busy" @click="emit('cancel')">{{ t('settings.cancel') }}</AppButton>
    </div>
  </form>
</template>
