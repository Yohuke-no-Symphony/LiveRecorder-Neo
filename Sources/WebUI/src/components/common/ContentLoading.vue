<template>
  <div class="content-loading" :class="{ 'content-spinner': !$slots.default }"
       role="status" aria-busy="true" :aria-label="label || t('core.loading')">
    <slot>
      <v-progress-circular indeterminate color="primary" size="36" width="3" aria-hidden="true"/>
    </slot>
  </div>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'

defineProps<{ label?: string }>()
const {t} = useI18n()
</script>

<style scoped>
.content-spinner {
  display: grid;
  place-items: center;
  min-height: 144px;
}

</style>
