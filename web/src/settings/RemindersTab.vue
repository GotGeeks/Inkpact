<script setup lang="ts">
import MailReminders from './MailReminders.vue'
import RemindersSection from './RemindersSection.vue'

/** Both ways to be reminded: on this device (run 2.6), and by mail for the account (run 2.10). */
</script>

<template>
  <div class="flex flex-col gap-space-lg">
    <RemindersSection />
    <MailReminders />
  </div>
</template>
