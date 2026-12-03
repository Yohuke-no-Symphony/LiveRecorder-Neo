<template>
  <div class="target-collection-fields">
    <v-switch v-model="videoEnabled" :label="t('views.targets.videoCollection')" :disabled="disabled" hide-details/>
    <v-switch v-model="liveDataEnabled" :label="t('views.targets.liveDataCollection')" :disabled="disabled" hide-details/>
    <v-switch v-model="dataCollectionEnabled" :label="t('views.targets.platformCollection')" :disabled="disabled" hide-details/>
  </div>
</template>
<script setup lang="ts">
import { useI18n } from 'vue-i18n'
const videoEnabled = defineModel<boolean>('videoEnabled', { required: true })
const liveDataEnabled = defineModel<boolean>('liveDataEnabled', { required: true })
const dataCollectionEnabled = defineModel<boolean>('dataCollectionEnabled', { required: true })
defineProps<{ disabled?: boolean }>()
const { t } = useI18n()
</script>
<style scoped>
.target-collection-fields {
  display: flex;
  flex-wrap: wrap;
  gap: 8px 20px;
}
</style>
