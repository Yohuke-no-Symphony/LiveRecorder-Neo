<template>
  <div class="event-identity">
    <EventAvatar :name="name" :sources="avatarSources"/>
    <div class="identity-details">
      <div class="identity-name-line">
        <v-icon v-if="appearance" :icon="appearance.icon" :color="appearance.color" size="13"
                :title="t(appearance.label)"/>
        <AudienceUidCopy class="identity-name" :name="name" :user-id="uid"/>
        <EventBadges :event="event"/>
      </div>
    </div>
    <button v-if="!readOnly" class="event-time mono" type="button"
            :aria-label="`${t('components.player.position')} ${formatDuration(event.offsetMs, true)}`"
            @click="$emit('seek', event.offsetMs)">{{ formatDuration(event.offsetMs) }}
    </button>
    <span v-else class="event-time mono">{{ formatDuration(event.offsetMs) }}</span>
  </div>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import type {RecordedEvent} from '@/models/media'
import {formatDuration} from '@/utilities/format'
import {audienceUserId, eventAvatarSources} from '@/utilities/eventAssets'
import {redPocketData, textValue} from '@/utilities/eventPresentation'
import AudienceUidCopy from '@/components/common/AudienceUidCopy.vue'
import EventAvatar from '@/components/events/EventAvatar.vue'
import EventBadges from '@/components/events/EventBadges.vue'

const props = defineProps<{ sessionId: string; event: RecordedEvent; readOnly?: boolean }>()
defineEmits<{ seek: [offsetMs: number] }>()
const {t} = useI18n()
const pocket = computed(() => props.event.kind === 'RedPocket' ? redPocketData(props.event) : undefined)
const mystery = computed(() => pocket.value?.isMystery === true)
const uid = computed(() => mystery.value ? undefined : audienceUserId(props.event.userId) ?? audienceUserId(pocket.value?.senderUid))
const name = computed(() => mystery.value ? t('components.events.mystery')
  : props.event.userName.trim() || textValue(pocket.value?.senderName).trim() || t('components.events.guest'))
const avatarSources = computed(() => mystery.value ? [] : eventAvatarSources(props.sessionId, props.event, uid.value))
const appearances: Record<string, { icon: string; color: string; label: string }> = {
  SuperChat: {icon: 'mdi-message-badge-outline', color: 'info', label: 'components.events.superChat'},
  Gift: {icon: 'mdi-gift-outline', color: 'primary', label: 'components.events.gift'},
  Guard: {icon: 'mdi-shield-crown-outline', color: 'warning', label: 'components.events.guard'},
  RedPocket: {icon: 'mdi-red-envelope', color: 'error', label: 'components.events.redPocket'},
}
const appearance = computed(() => appearances[props.event.kind])
</script>

<style scoped>
.event-identity {
  display: grid;
  grid-template-columns: 28px minmax(0, 1fr) auto;
  gap: 8px;
  align-items: center;
  min-width: 0;
}

.identity-details {
  min-width: 0;
}

.identity-name-line {
  display: flex;
  align-items: center;
  gap: 5px;
  min-width: 0;
}

.identity-name-line > :deep(.v-icon) {
  flex: 0 0 auto;
}

.identity-name-line :deep(.identity-name) {
  flex: 0 1 auto;
  min-width: 3em;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
  font-size: .75rem;
  font-weight: 550;
  color: rgba(var(--v-theme-on-surface), .72);
}

.event-time {
  padding: 2px 0 2px 4px;
  background: transparent;
  border: 0;
  border-radius: 3px;
  font-size: .62rem;
  line-height: 1.4;
  white-space: nowrap;
  color: rgba(var(--v-theme-on-surface), .4);
}

button.event-time {
  cursor: pointer;
}

button.event-time:hover {
  color: rgb(var(--v-theme-primary));
}

.event-time:focus-visible {
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: 3px;
}
</style>
