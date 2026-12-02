<template>
  <ContentLoading class="media-grid session-grid-loading" :label="t('views.common.recording')">
    <v-card v-for="session in 4" :key="session" class="session-placeholder" aria-hidden="true">
      <div class="session-cover">
        <SkeletonBlock class="cover-placeholder" height="100%" rounded="0"/>
        <SkeletonBlock v-if="auth.canManageRecordings || auth.canViewAnalytics" class="action-placeholder"
                       width="40px" height="40px" rounded="50%"/>
        <span class="duration-placeholder"><SkeletonBlock width="44px" height="18px"/></span>
      </div>
      <div class="session-info">
        <div class="session-title"><SkeletonBlock width="78%"/></div>
        <div class="text-caption"><SkeletonBlock width="50%"/></div>
        <div v-if="showStreamer" class="text-caption"><SkeletonBlock width="62%"/></div>
      </div>
    </v-card>
  </ContentLoading>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import ContentLoading from '@/components/common/ContentLoading.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import {useAuthStore} from '@/stores/auth'

defineProps<{showStreamer?: boolean}>()
const {t} = useI18n()
const auth = useAuthStore()
</script>

<style scoped src="./sessionCardLayout.css"></style>
<style scoped>
.cover-placeholder {
  position: absolute;
  inset: 0;
}

.action-placeholder {
  position: absolute;
  top: 8px;
  right: 8px;
}

.duration-placeholder {
  position: absolute;
  right: 10px;
  bottom: 10px;
  line-height: 0;
}
</style>
