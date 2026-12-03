<template>
  <span class="analytics-user-identity">
    <component :is="actionTag" :href="profileUrl" :type="actionTag === 'button' ? 'button' : undefined"
               :target="profileUrl ? '_blank' : undefined" :rel="profileUrl ? 'noopener noreferrer' : undefined"
               :title="name" class="analytics-user-action" v-bind="$attrs">
      <EventAvatar :name="name" :sources="avatarSources"/>
      <span class="analytics-user-text">
        <span class="analytics-user-name">{{ name }}</span>
        <span v-if="showUid" class="analytics-user-uid text-caption text-medium-emphasis">UID {{ userId }}</span>
      </span>
    </component>
    <AudienceUidCopy v-if="uid && !displayOnly && !hideUidCopy" :user-id="uid" v-slot="{ copied, copy, label }">
      <v-btn :icon="copied ? 'mdi-check' : 'mdi-content-copy'" :color="copied ? 'success' : undefined"
             variant="text" size="x-small" type="button" class="analytics-user-copy"
             :aria-label="`${label} ${uid}`" :title="label" @click.stop="copy"/>
    </AudienceUidCopy>
  </span>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import AudienceUidCopy from '@/components/common/AudienceUidCopy.vue'
import EventAvatar from '@/components/events/EventAvatar.vue'
import {audienceAvatarUrl, audienceProfileUrl, audienceUserId} from '@/utilities/eventAssets'

defineOptions({inheritAttrs: false})
const props = defineProps<{
  userId: string
  userName: string
  avatarUrl?: string | null
  showUid?: boolean
  hideUidCopy?: boolean
  asButton?: boolean
  displayOnly?: boolean
}>()
const {t} = useI18n()
const name = computed(() => props.userName.trim() || t('views.analytics.guest'))
const uid = computed(() => audienceUserId(props.userId))
const profileUrl = computed(() => props.displayOnly || props.asButton ? undefined : audienceProfileUrl(props.userId))
const actionTag = computed(() => !props.displayOnly && props.asButton ? 'button' : profileUrl.value ? 'a' : 'span')
const avatarSources = computed(() => {
  const avatar = audienceAvatarUrl(props.userId)
  return [props.avatarUrl, avatar].filter((url): url is string => Boolean(url))
})
</script>

<style scoped>
.analytics-user-identity,
.analytics-user-action {
  display: inline-flex;
  align-items: center;
  min-width: 0;
  max-width: 100%;
  vertical-align: middle;
}

.analytics-user-identity {
  gap: 4px;
}

.analytics-user-action {
  gap: 10px;
  color: inherit;
  text-decoration: none;
}

.analytics-user-copy {
  flex-shrink: 0;
}

.analytics-user-text {
  display: grid;
  min-width: 0;
  max-width: min(320px, 45vw);
}

.analytics-user-name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.analytics-user-uid {
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

button.analytics-user-action {
  appearance: none;
  border: 0;
  background: transparent;
  cursor: pointer;
  font: inherit;
  text-align: start;
}

.analytics-user-action:is(a, button):hover .analytics-user-name {
  color: rgb(var(--v-theme-primary));
  text-decoration: underline;
  text-underline-offset: 3px;
}

.analytics-user-action:is(a, button):focus-visible,
.analytics-user-copy:focus-visible {
  border-radius: 4px;
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: 4px;
}
</style>
