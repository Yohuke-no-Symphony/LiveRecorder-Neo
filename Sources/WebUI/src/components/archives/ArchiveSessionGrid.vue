<template>
  <div class="archive-session-toolbar card-content">
    <div class="archive-session-filters"><slot name="filters"/></div>
    <SessionLibraryToolbar v-if="sessions.length && auth.canPurgeLiveArchives && !selectable" class="archive-session-actions" archive selection-enabled
                           :selection-mode="selecting" :selected-count="selected.length" :selectable-count="eligible.length"
                           :selection-limit="LIMIT" :busy="busy" @start="selecting = true" @cancel="reset"
                           @select-loaded="selected = eligible.slice(0, LIMIT)" @trash="confirmOpen = true"/>
  </div>
  <slot name="status"/>
  <div v-if="sessions.length" class="card-content pt-0">
    <div class="media-grid">
      <SessionCard v-for="session in sessions" :key="session.id" :session="session" archive-link
                   :open-in-dialog="canAnalyze(session)" :pick-mode="selectable" :selected="selectable ? selectedId === session.id : selected.includes(session.id)"
                   :selection-mode="selecting" :can-select="canSelect(session.id)" :allow-actions="!selectable && !selecting"
                   :disabled="busy || (selectable && !readable(session))" @pick="emit('select', session.id)"
                   @toggle="toggle(session.id)" @actions="openMenu(session, $event)" @open="openAnalysis(session, $event)"/>
    </div>
    <v-menu v-model="menuOpen" :target="menuPosition">
      <v-list v-if="menu" density="compact">
        <v-list-item prepend-icon="mdi-archive-outline" :title="t('archives.open')" :to="{name: 'archive-live-session', params: {id: menu.id}}"/>
        <v-list-item v-if="auth.canPurgeLiveArchives && eligible.includes(menu.id)" prepend-icon="mdi-trash-can-outline"
                     base-color="error" :title="t('components.library.moveToTrash')" @click="confirmOne(menu.id)"/>
      </v-list>
    </v-menu>
    <ConfirmDialog v-if="auth.canPurgeLiveArchives" v-model="confirmOpen" :title="t('components.library.moveToTrash')"
                   :message="t('archives.trashConfirm', {count: selected.length})" danger :busy="busy" :error="error"
                   @confirm="trash"/>
    <v-dialog :model-value="!!analysis && auth.canViewAnalytics" max-width="1440" height="calc(100dvh - 48px)" scrollable
              :aria-label="t('shell.nav.analytics')" @update:model-value="!$event && (analysis = undefined)" @after-leave="restoreFocus">
      <v-card v-if="analysis && auth.canViewAnalytics">
        <CardHeader :title="analysis.title || t('shell.nav.analytics')">
          <template #actions>
            <v-btn icon="mdi-close" variant="text" size="small" :aria-label="t('views.common.close')" @click="analysis = undefined"/>
          </template>
        </CardHeader>
        <v-card-text><AnalyticsView :key="analysis.id" :preview-session-id="analysis.id"/></v-card-text>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import {computed, defineAsyncComponent, ref, shallowRef, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {LiveArchiveAPI} from '@/apis/LiveArchiveAPI'
import {useAction} from '@/composables/useAction'
import type {LiveArchiveSession} from '@/models/liveArchive'
import {useAuthStore} from '@/stores/auth'
import CardHeader from '@/components/common/CardHeader.vue'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
import SessionCard from '@/components/library/SessionCard.vue'
import SessionLibraryToolbar from '@/components/library/SessionLibraryToolbar.vue'

const AnalyticsView = defineAsyncComponent(() => import('@/views/AnalyticsView.vue'))
const props = defineProps<{sessions: LiveArchiveSession[]; selectable?: boolean; selectedId?: string}>()
const emit = defineEmits<{removed: [ids: string[]]; select: [id: string]}>()
const {t} = useI18n()
const auth = useAuthStore()
const LIMIT = 200
const {busy, error, run} = useAction()
const selected = ref<string[]>([])
const selecting = ref(false)
const confirmOpen = ref(false)
const menuOpen = ref(false)
const menu = shallowRef<LiveArchiveSession>()
const menuPosition = ref<[number, number]>([0, 0])
const analysis = shallowRef<LiveArchiveSession>()
let returnFocus: HTMLElement | undefined
const eligible = computed(() => props.sessions.filter(session => session.endedAtUtc &&
  (readable(session) || session.archiveState === 'Missing')).map(session => session.id))

function readable(session: LiveArchiveSession): boolean {
  return session.archiveState === 'Available' || session.archiveState === 'Legacy'
}

function canAnalyze(session: LiveArchiveSession): boolean {
  return !props.selectable && auth.canViewAnalytics && readable(session)
}

function openAnalysis(session: LiveArchiveSession, button: HTMLElement): void {
  if (!selecting.value && canAnalyze(session)) {
    returnFocus = button
    analysis.value = session
  }
}

function restoreFocus(): void {
  if (!analysis.value && returnFocus?.isConnected) { returnFocus.focus({preventScroll: true}) }
}

function openMenu(session: LiveArchiveSession, event: MouseEvent | KeyboardEvent): void {
  const rect = (event.currentTarget as HTMLElement).getBoundingClientRect()
  menuPosition.value = event instanceof MouseEvent && event.type === 'contextmenu' ? [event.clientX, event.clientY] : [rect.left, rect.bottom]
  menu.value = session
  menuOpen.value = true
}

function canSelect(id: string): boolean {
  return auth.canPurgeLiveArchives && eligible.value.includes(id) && (selected.value.includes(id) || selected.value.length < LIMIT)
}

function toggle(id: string): void {
  if (busy.value || !canSelect(id)) { return }
  selected.value = selected.value.includes(id) ? selected.value.filter(value => value !== id) : [...selected.value, id]
}

function reset(): void {
  selecting.value = confirmOpen.value = false
  selected.value = []
  error.value = ''
}

function confirmOne(id: string): void {
  if (!canSelect(id)) { return }
  selected.value = [id]
  confirmOpen.value = true
}

async function trash(): Promise<void> {
  if (busy.value || !auth.canPurgeLiveArchives || !selected.value.length) { return }
  const ids = [...selected.value]
  const results = await run(() => LiveArchiveAPI.trashSessions(ids))
  if (!results) { return }
  const successful = new Set(results.filter(item => item.success).map(item => item.sessionId))
  const failures = ids.filter(id => !successful.has(id))
  if (failures.length) {
    selected.value = failures
    selecting.value = true
    error.value = failures.map(id => t('components.library.trashFailure', {
      title: props.sessions.find(row => row.id === id)?.title || id,
      message: results.find(item => item.sessionId === id)?.error || t('components.common.operationFailed'),
    })).join('\n')
  } else { reset() }
  emit('removed', [...successful])
}

watch(confirmOpen, open => { if (!open) { error.value = ''; if (!selecting.value) { selected.value = [] } } })
watch(() => props.sessions.length, count => {
  if (!count) {
    reset()
    menuOpen.value = false
    analysis.value = undefined
  }
})
watch(() => auth.canPurgeLiveArchives, allowed => { if (!allowed) { reset() } })
watch(() => auth.canViewAnalytics, allowed => { if (!allowed) { analysis.value = undefined } })
</script>

<style scoped>
.archive-session-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 16px;
}

.archive-session-filters {
  flex: 1 1 auto;
  min-width: 0;
}

.archive-session-actions {
  min-width: 0;
  margin-inline-start: auto;
  justify-content: flex-end;
}
</style>
