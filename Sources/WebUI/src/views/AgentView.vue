<template>
  <section class="agent-workspace" :aria-label="t('agentChat.title')" @keydown.esc="closePanels">
    <AgentHistoryLayout v-model:open="historyOpen">
      <template #history>
        <v-btn prepend-icon="mdi-square-edit-outline" class="agent-new" variant="text" :disabled="busy" @click="newChat">{{ t('agentChat.newChat') }}</v-btn>
        <header>
          <h2 class="agent-history-title">{{ t('agentChat.history') }}</h2>
          <v-btn icon="mdi-close" size="small" variant="text" class="agent-mobile" :aria-label="t('agentChat.close')" @click="historyOpen = false"/>
        </header>
        <div class="agent-history-list">
          <ContentLoadError v-if="historyError" :message="historyError" @retry="loadHistory()"/>
          <div v-for="item in conversations" :key="item.id" class="agent-history-row" :class="{'is-selected':item.id === id}">
            <router-link :to="chatRoute(item.id)" :aria-current="item.id === id ? 'page' : undefined" @click="historyOpen = false">
              {{ chatTitle(item) }}
            </router-link>
            <v-btn v-if="!item.accessRestricted" icon="mdi-pencil-outline" variant="text" size="x-small"
              :aria-label="t('agentChat.rename') + ' · ' + chatTitle(item)" :title="t('agentChat.rename')" :disabled="busy" @click="startRename(item)"/>
            <v-btn icon="mdi-delete-outline" variant="text" size="x-small" :aria-label="t('agentChat.remove') + ' · ' + (chatTitle(item))"
                   :title="t('agentChat.remove')" :disabled="busy" @click="deleteTarget = item"/>
          </div>
          <ContentLoading v-if="historyBusy"/>
          <v-btn v-else-if="nextHistory" variant="text" size="small" @click="loadHistory(true)">{{ t('agentChat.more') }}</v-btn>
        </div>
      </template>
      <div class="agent-main">
        <header class="agent-top">
          <v-btn icon="mdi-history" class="agent-mobile" size="small" variant="text" aria-controls="agent-history" :aria-expanded="historyOpen"
                 :aria-label="t('agentChat.history')" @click="historyOpen = true"/>
          <h1><v-icon v-if="conversation" icon="mdi-chat-outline" size="19"/>{{ conversation?.title }}</h1>
          <v-btn v-if="conversation" icon="mdi-pencil-outline" size="small" variant="text" :aria-label="t('agentChat.rename')" :title="t('agentChat.rename')" :disabled="busy" @click="startRename(conversation)"/>
          <v-btn v-if="conversation" type="button" icon="mdi-export-variant" size="small" variant="text"
                 :aria-label="t('agentChat.share')" :title="t('agentChat.share')" aria-haspopup="dialog" :aria-expanded="shareDialog" @click="shareDialog = true"/>
          <v-btn v-if="conversation?.parentId" :to="chatRoute(conversation.parentId)" icon="mdi-source-branch" size="small" variant="text" :aria-label="t('agentChat.openParent')" :title="t('agentChat.openParent')"/>
          <v-btn v-if="artifacts.length" icon="mdi-folder-outline" size="small" variant="text" :aria-label="t('agentChat.files')" :title="t('agentChat.files')" :aria-expanded="filesOpen" @click="openFile()"/>
        </header>
        <ContentLoading v-if="loading || resolving" class="agent-fill"/>
        <div v-else-if="(error && !conversation) || legacyError" class="agent-load-error">
          <ContentLoadError class="agent-load-alert" density="compact" variant="flat" color="surface" icon="mdi-alert-circle-outline"
                            :icon-size="20" :message="legacyError || error" @retry="retryLoad"/>
        </div>
        <template v-else>
          <div ref="log" class="agent-log" :class="{'is-empty':!turns.length && !firstSend}">
            <div v-if="turns.length || firstSend" class="agent-page">
              <v-btn v-if="nextBefore" variant="text" size="small" :loading="loadingOlder" @click="older">{{ t('agentChat.more') }}</v-btn>
              <AgentTurnView v-for="turn in turns" :key="turn.id" :conversation-id="id!" :turn="turn" :files="byTurn.get(turn.id) ?? []"
                :active="agentTurnActive(turn.state)" :busy="busy" :can-continue="!turn.sharedCopy && !active && turn.id === turns.at(-1)?.id && ['Stopped','Interrupted','Failed'].includes(turn.state)"
                @branch="branch(turn, $event)" @resume="command(turn, 'continue')" @approve="(activity, allowed) => approve(turn, activity, allowed)" @file="openFile"/>
              <AgentQuestion v-if="firstSend" :text="firstSend.text" :mentions="firstSend.mentions" aria-busy="true"/>
            </div>
            <div v-else class="agent-welcome"><v-icon icon="mdi-waveform" aria-hidden="true"/><h2>{{ t('agentChat.emptyTitle') }}</h2></div>
          </div>
          <div class="agent-compose">
            <div v-if="editing && !pendingInput" class="agent-edit"><span>{{ t('agentChat.editing') }}</span><v-btn size="small" variant="text" @click="cancelEdit">{{ t('agentChat.cancelEdit') }}</v-btn></div>
            <p v-if="actionError || (error && conversation)" role="alert" class="text-error">{{ actionError || error }}</p>
            <p v-if="reconnecting" role="status" class="muted">{{ t('agentChat.reconnecting') }}</p>
            <AgentUserInputCard v-if="pendingInput" :key="id + '/' + pendingInput.turn.id + '/' + pendingInput.activityId"
              :activity-id="pendingInput.activityId" :input="pendingInput.input" :busy="busy"
              @answer="answerUserInput" @stop="command(pendingInput.turn, 'stop')"/>
            <AgentComposer v-else :key="draft.editorKey" :model-value="firstSend ? '' : draft.text" :mentions="firstSend ? [] : draft.mentions"
              @update:model-value="draft.text = $event" @update:mentions="draft.mentions = $event" v-model:model="draft.model"
              v-model:provider-id="draft.providerId" v-model:reasoning-effort="draft.reasoningEffort"
              :providers="providers" :default-provider-id="active?.providerId || defaultProviderId"
              :default-reasoning-effort="active?.reasoningEffort || defaultReasoningEffort"
              :can-mention-recordings="auth.canViewRecordings || auth.canViewLiveArchives" :can-mention-operations="auth.canViewOperationsAnalytics"
              :can-mention-users="(auth.canViewLiveArchives && auth.canViewOperationsAnalytics) || (auth.canViewArchiveSnapshots && auth.hasPermission(PERMISSIONS.viewArchiveSnapshotAudience))"
              :mention-scope="owner + JSON.stringify(auth.user?.permissions)" :models="models" :default-model="active?.model || defaultModel"
              :label="t(active ? 'agentChat.steer' : 'agentChat.message')" :send-label="t(active ? 'agentChat.steer' : 'agentChat.send')"
              :can-compose="!id || !!conversation" :can-cancel="!!active" :action="busy || presetBusy ? 'send' : undefined"
              @submit="submit" @cancel="active && command(active, 'stop')">
              <template #preset>
                <AgentPresetControls v-if="owner" :key="owner" compact :conversation="conversation" :disabled="busy"
                                    @busy="presetBusy = $event" @account="newPresetId = $event" @conversation="updatePreset"/>
              </template>
            </AgentComposer>
          </div>
        </template>
      </div>
      <v-dialog v-model="filesOpen" :width="imageFile ? 'auto' : undefined" :max-width="imageFile ? 'calc(100% - 48px)' : 780"
                :scrollable="!imageFile" :aria-label="selectedFile?.name ?? t('agentChat.files')">
        <template v-if="filesOpen && id">
          <AgentImagePreview v-if="imageFile" :key="imageFile.id" :name="imageFile.name" :src="AgentAPI.artifactUrl(id, imageFile.id)"
                             :download-url="AgentAPI.artifactUrl(id, imageFile.id) + '?download=1'" show-back
                             @back="selectedFile = undefined" @close="filesOpen = false"/>
          <AgentFiles v-else v-model="selectedFile" class="agent-file-panel" :conversation-id="id" :files="artifacts" @close="filesOpen = false"/>
        </template>
      </v-dialog>
    </AgentHistoryLayout>
    <v-dialog v-model="shareDialog" :persistent="shareBusy" scrollable max-width="580" :aria-label="t('agentChat.share')">
      <AgentShareDialog v-if="shareDialog && id" :key="id" :conversation-id="id" :turns="turns" @busy="shareBusy = $event" @close="shareDialog = false"/>
    </v-dialog>
    <v-dialog v-model="renameOpen" :persistent="busy" max-width="440" :aria-label="t('agentChat.rename')">
      <ContentCard :title="t('agentChat.rename')">
        <form class="form-stack" @submit.prevent="renameChat">
          <v-text-field v-model="titleInput" :disabled="busy" autofocus :label="t('agentChat.chatName')" maxlength="120" hide-details/>
          <v-alert v-if="actionError" type="error">{{ actionError }}</v-alert>
          <div class="d-flex justify-end ga-2"><v-btn variant="text" :disabled="busy" @click="renameOpen = false">{{ t('agentChat.close') }}</v-btn>
            <v-btn type="submit" color="primary" :loading="busy" :disabled="busy || !titleInput.trim()">{{ t('agentChat.saveTitle') }}</v-btn></div>
        </form>
      </ContentCard>
    </v-dialog>
    <ConfirmDialog v-model="confirmOpen" :title="t('agentChat.remove')" :message="t('agentChat.confirmDelete', {title:chatTitle(deleteTarget)})"
                   :action-label="t('agentChat.remove')" :busy="busy" :error="deleteError" danger @confirm="removeChat"/>
  </section>
</template>

<script setup lang="ts">
import {computed, nextTick, onScopeDispose, reactive, ref, shallowRef, watch} from 'vue'
import {useRoute, useRouter} from 'vue-router'
import {useI18n} from 'vue-i18n'
import {AgentAPI} from '@/apis/AgentAPI'
import {ApiError} from '@/apis/APIBase'
import {useAgentConversation} from '@/composables/useAgentConversation'
import {agentTurnActive, createAgentRequestId, type AgentArtifact, type AgentBranchMode, type AgentConversation, type AgentTurn, type AgentMention} from '@/models/agentChat'
import {useAuthStore} from '@/stores/auth'
import {PERMISSIONS} from '@/models/auth'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import AgentShareDialog from '@/components/agent/AgentShareDialog.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import type {AgentModelProvider,AgentModelSelection,AgentUserInputSubmission} from '@/models/agentChat'
import AgentPresetControls from '@/components/agent/AgentPresetControls.vue'
import AgentComposer from '@/components/agent/AgentComposer.vue'
import AgentHistoryLayout from '@/components/agent/AgentHistoryLayout.vue'
import AgentQuestion from '@/components/agent/AgentQuestion.vue'
import AgentUserInputCard from '@/components/agent/AgentUserInputCard.vue'
import AgentTurnView from '@/components/agent/AgentTurn.vue'
import AgentFiles from '@/components/agent/AgentFiles.vue'
import AgentImagePreview from '@/components/agent/AgentImagePreview.vue'

const {t} = useI18n()
const router = useRouter()
const route = useRoute()
const auth = useAuthStore()
const owner = computed(() => auth.canUseAgent ? auth.user?.id : undefined)
const id = computed(() => typeof route.params.conversationId === 'string' ? route.params.conversationId || undefined : undefined)
const deletingId = ref<string>()
const {conversations, conversation, turns, artifacts, active, error, historyError, loading, historyBusy, loadingOlder, nextBefore,
  nextHistory, reconnecting, remember, forget, load, loadHistory, openCreated, acceptTurn} = useAgentConversation(owner, id, deletingId)
const pendingInput = computed(() => {
  const turn = active.value
  if (turn?.state !== 'AwaitingUserInput' || turn.sharedCopy) { return }
  const activity = turn.activities.find(item => item.name === 'request_user_input' && item.state === 'AwaitingUserInput')
  if (activity?.userInput && !activity.userInput.answer) { return {turn, activityId:activity.id, input:activity.userInput} }
})
const chatRoute = (key?: string) => ({name:'agent-chat', params:{conversationId:key ?? ''}})
const shareDialog = ref(false)
const shareBusy = ref(false)
const renameTarget = ref<AgentConversation>()
const titleInput = ref('')
const renameOpen = computed({get: () => !!renameTarget.value, set: open => { if (!open) { renameTarget.value = undefined } }})
const actionError = ref('')
const actionBusy = ref(false)
const presetBusy = ref(false), newPresetId = ref<string | null>()
function updatePreset(value: AgentConversation): void {
  if (conversation.value?.id === value.id) { conversation.value = value; remember(value) }
}
const firstSend = shallowRef<{text: string; mentions: AgentMention[]; draft: Draft; origin: string; destination?: string}>()
const busy = computed(() => actionBusy.value || !!firstSend.value)
const deleteTarget = ref<AgentConversation>()
const deleteError = ref('')
const confirmOpen = computed({
  get: () => !!deleteTarget.value,
  set: (open: boolean) => {
    if (!open)
    {
      deleteTarget.value = undefined
      deleteError.value = ''
      deletingId.value = undefined
    }
  },
})
const historyOpen = ref(false)
const filesOpen = ref(false)
const selectedFile = ref<AgentArtifact>()
const imageFile = computed(() => selectedFile.value?.contentType === 'image/png' ? selectedFile.value : undefined)
const log = ref<HTMLElement>()
const editing = ref<AgentTurn>()
interface Draft extends AgentModelSelection { text: string; model?: string; mentions: AgentMention[]; key?: string; clientId?: string; editorKey: number; creationId?: string }
let editorSequence = 0
const drafts = reactive(new Map<string, Draft>())
const draft = computed(() =>
{
  const key = id.value ?? ''
  if (!drafts.has(key)) { drafts.set(key, {text:'', mentions:[], editorKey:++editorSequence}) }
  return drafts.get(key)!
})
let originalDraft: Draft | undefined
let accountRevision = 0
const byTurn = computed(() =>
{
  const files = new Map<string, AgentArtifact[]>()
  for (const file of artifacts.value) { const group = files.get(file.turnId) ?? []; group.push(file); files.set(file.turnId, group) }
  return files
})
const models = ref<string[]>([])
const providers = ref<AgentModelProvider[]>([])
const defaultProviderId = ref('')
const defaultReasoningEffort = ref('Default')
const defaultModel = ref('')
watch(owner, async (account, _, onCleanup) =>
{
  models.value = []
  providers.value = []
  defaultProviderId.value = ''
  defaultReasoningEffort.value = 'Default'
  defaultModel.value = ''
  if (!account) { return }
  const controller = new AbortController()
  onCleanup(() => controller.abort())
  try
  {
    const catalog = await AgentAPI.models(controller.signal)
    if (controller.signal.aborted) { return }
    providers.value = catalog.providers ?? []
    defaultProviderId.value = catalog.defaultProviderId ?? ''
    defaultReasoningEffort.value = catalog.defaultReasoningEffort ?? 'Default'
    defaultModel.value = catalog.defaultModel
    models.value = [...new Set([catalog.defaultModel, ...catalog.models].filter(Boolean))]
  }
  catch { /* The server can still use its configured default during a catalog outage. */ }
}, {immediate: true})
watch([conversation, turns, providers], ([chat, history, catalog]) =>
{
  if (!chat || chat.id !== id.value || draft.value.model || draft.value.providerId || draft.value.reasoningEffort) { return }
  const last = history.at(-1)
  if (!last?.providerId) { return }
  const provider = catalog.find(item => item.id === last.providerId)
  const model = provider?.models.find(item => item.id === last.model)
  if (!model || !provider) { return }
  draft.value.providerId = provider.id
  draft.value.model = model.id
  draft.value.reasoningEffort = model.reasoningEfforts.includes(last.reasoningEffort ?? '') ? last.reasoningEffort : undefined
})
const resolving = ref(false)
const legacyError = ref('')
const legacyRevision = ref(0)
let mounted = true
onScopeDispose(() => { mounted = false })

watch([owner, () => route.query.legacy, legacyRevision], async ([account, legacy], _, onCleanup) =>
{
  resolving.value = false
  legacyError.value = ''
  if (!account || typeof legacy !== 'string' || !legacy) { return }
  const controller = new AbortController()
  onCleanup(() => controller.abort())
  resolving.value = true
  try
  {
    const result = await AgentAPI.legacy(legacy, controller.signal)
    if (!controller.signal.aborted) { await router.replace({...chatRoute(result.conversationId), query:{turn:result.turnId}}) }
  }
  catch (reason) { if (!controller.signal.aborted) { legacyError.value = message(reason) } }
  finally { if (!controller.signal.aborted) { resolving.value = false } }
}, {immediate:true})

watch(owner, () =>
{
  accountRevision++
  newPresetId.value = undefined
  presetBusy.value = false
  shareDialog.value = shareBusy.value = false
  renameTarget.value = undefined
  confirmOpen.value = false
  drafts.clear()
  actionBusy.value = false
  actionError.value = ''
  firstSend.value = undefined
  originalDraft = undefined
}, {flush:'sync'})
watch(() => route.fullPath, path => {
  const request = firstSend.value
  if (request && path !== request.origin && path !== request.destination)
  {
    firstSend.value = undefined
    if (drafts.get('') === request.draft) { drafts.delete('') }
  }
}, {flush:'sync'})
watch(id, (_, previous) =>
{
  shareDialog.value = shareBusy.value = false
  renameTarget.value = undefined
  if (editing.value && originalDraft) { drafts.set(previous ?? '', originalDraft) }
  originalDraft = undefined
  editing.value = undefined
  actionError.value = ''
  selectedFile.value = undefined
  historyOpen.value = filesOpen.value = false
})
watch(turns, async () =>
{
  const area = log.value
  if (loadingOlder.value || area && area.scrollHeight - area.clientHeight - area.scrollTop > 72) { return }
  await nextTick()
  if (log.value) { log.value.scrollTop = log.value.scrollHeight }
})
let focused = ''
watch([id, () => route.query.turn, turns, loading, loadingOlder], async ([key, target]) =>
{
  if (!key || typeof target !== 'string') { focused = ''; return }
  if (focused === key + '/' + target || loading.value || loadingOlder.value || error.value) { return }
  if (turns.value.some(turn => turn.id === target))
  {
    await nextTick()
    const element = document.getElementById('turn-' + target)
    if (element) { element.scrollIntoView?.({block:'center'}); element.focus({preventScroll:true}); focused = key + '/' + target }
  }
  else if (nextBefore.value) { await load(true) }
}, {flush:'post'})

function chatTitle(item?: AgentConversation): string
{
  return item?.accessRestricted ? t('agentChat.restricted') : item?.title || t('agentChat.untitled')
}

function startRename(item: AgentConversation): void {
  if (busy.value) { return }
  titleInput.value = item.title
  actionError.value = ''
  renameTarget.value = item
}
function renameChat(): void {
  const target = renameTarget.value
  if (!target || !titleInput.value.trim()) { return }
  void act(async valid => {
    const updated = await AgentAPI.rename(target.id,titleInput.value.trim())
    if (valid()) {
      remember(updated)
      if (id.value === updated.id) { conversation.value = updated }
      if (renameTarget.value?.id === target.id) { renameTarget.value = undefined }
    }
  })
}
function newChat(): void
{
  historyOpen.value = false
  cancelEdit()
  void router.push(chatRoute())
}
function message(reason: unknown): string { return reason instanceof Error ? reason.message : String(reason) }
function retryLoad(): void { if (route.query.legacy) { legacyRevision.value++ } else { void load() } }
function openFile(file?: AgentArtifact): void { selectedFile.value = file; filesOpen.value = true }
function closePanels(): void { historyOpen.value = filesOpen.value = false }
function cancelEdit(): void
{
  if (editing.value && originalDraft) { drafts.set(id.value ?? '', originalDraft) }
  originalDraft = undefined
  editing.value = undefined
}
function identifier(value: Draft, key: string): string
{
  if (value.key !== key || !value.clientId)
  {
    value.key = key
    value.clientId = createAgentRequestId()
  }
  return value.clientId
}
async function older(): Promise<void>
{
  const area = log.value
  if (!area) { return }
  const previous = area.scrollHeight
  const position = area.scrollTop
  await load(true)
  await nextTick()
  if (area.isConnected) { area.scrollTop = position + area.scrollHeight - previous }
}
async function act(operation: (valid: () => boolean) => Promise<void>, feedback = actionError): Promise<void>
{
  if (busy.value || !owner.value) { return }
  const revision = accountRevision
  actionBusy.value = true
  feedback.value = ''
  const valid = () => mounted && revision === accountRevision
  try { await operation(valid) }
  catch (reason) { if (valid()) { feedback.value = message(reason) } }
  finally { if (valid()) { actionBusy.value = false } }
}
async function sendFirst(value: Draft, clientId: string, mentions: AgentMention[], choice: [AgentModelSelection] | []): Promise<void>
{
  const revision = accountRevision
  const sameAccount = () => mounted && revision === accountRevision
  const text = value.text
  const model = value.model || undefined
  const request: NonNullable<typeof firstSend.value> = {origin:route.fullPath, draft:value, text, mentions}
  firstSend.value = request
  actionError.value = ''
  let key = id.value
  try
  {
    if (!key)
    {
      const title = text.trim().slice(0, 80)
      const created = newPresetId.value === undefined ? await AgentAPI.create(title,value.creationId) : await AgentAPI.create(title,value.creationId,newPresetId.value)
      if (!sameAccount()) { return }
      key = created.id
      drafts.set(key, value)
      if (firstSend.value === request)
      {
        const next = chatRoute(key)
        request.destination = router.resolve(next).fullPath
        await openCreated(created, () => router.replace(next))
        if (!sameAccount()) { return }
      }
      else { remember(created) }
      if (drafts.get('') === value && id.value === key) { drafts.delete('') }
    }
    const turn = await AgentAPI.send(key, clientId, text, mentions, model, ...choice)
    if (!sameAccount()) { return }
    if (id.value === key) { acceptTurn(key, turn) }
    if (value.text === text && value.clientId === clientId)
    {
      value.text = ''
      value.mentions = []
      value.clientId = value.creationId = undefined
    }
  }
  catch (reason)
  {
    if (!sameAccount()) { return }
    if (firstSend.value === request) { actionError.value = message(reason) }
    else if (!key && !drafts.has('')) { drafts.set('', value) }
  }
  finally { if (firstSend.value === request) { firstSend.value = undefined } }
}
async function submit(): Promise<void>
{
  if (!owner.value || busy.value || pendingInput.value || presetBusy.value || !draft.value.text.trim()) { return }
  const source = id.value
  const value = draft.value
  const text = value.text
  const references = value.mentions.map(mention => ({...mention}))
  const model = value.model || undefined
  const choice: [AgentModelSelection] | [] = value.providerId || value.reasoningEffort
    ? [{providerId:value.providerId, reasoningEffort:value.reasoningEffort}] : []
  const editingTurn = editing.value
  const running = active.value
  if (!source) { value.creationId ??= createAgentRequestId() }
  const clientId = identifier(value, JSON.stringify([value.creationId ?? source, editingTurn?.id, running?.id, text, references, model, ...choice]))
  if (value.creationId && !running && !editingTurn)
  {
    await sendFirst(value, clientId, references, choice)
    return
  }
  if (!source) { return }
  await act(async valid =>
  {
    const key = source
    if (editingTurn)
    {
      const fork = await AgentAPI.branch(key, editingTurn.id, 'edit', clientId, text, references, model, ...choice)
      if (valid() && id.value === key) { remember(fork); cancelEdit(); await router.push(chatRoute(fork.id)) }
      return
    }
    if (running) { await AgentAPI.control(key, running.id, 'steer', text, references) }
    else { await AgentAPI.send(key, clientId, text, references, model, ...choice) }
    if (!valid()) { return }
    if (value.text === text) { value.text = ''; value.mentions = []; value.clientId = undefined }
    if (id.value === key) { await load() }
  })
}
function branch(turn: AgentTurn, mode: AgentBranchMode): void
{
  if (!id.value) { return }
  if (mode === 'edit')
  {
    cancelEdit()
    originalDraft = {...draft.value, mentions:[...draft.value.mentions]}
    editing.value = turn
    drafts.set(id.value, {editorKey:++editorSequence, text:turn.question, model:turn.model ?? undefined, providerId:turn.providerId, reasoningEffort:turn.reasoningEffort, mentions:turn.mentions?.map(item => ({...item})) ?? []})
    void nextTick(() => document.querySelector<HTMLElement>('.agent-compose [contenteditable=true]')?.focus())
    return
  }
  const key = id.value
  const requestId = identifier(draft.value, JSON.stringify([key, turn.id, mode]))
  void act(async valid =>
  {
    const fork = await AgentAPI.branch(key, turn.id, mode, requestId)
    if (valid() && key === id.value) { remember(fork); await router.push(chatRoute(fork.id)) }
  })
}
function command(turn: AgentTurn, action: 'stop' | 'continue'): void
{
  const key = id.value
  if (key) { void act(async valid => { await AgentAPI.control(key, turn.id, action); if (valid() && id.value === key) { await load() } }) }
}
function approve(turn: AgentTurn, activity: string, allowed: boolean): void
{
  const key = id.value
  if (key) { void act(async valid => { await AgentAPI.approve(key, turn.id, activity, allowed); if (valid() && id.value === key) { await load() } }) }
}
function answerUserInput(activityId: string, answer: AgentUserInputSubmission): void
{
  const key = id.value
  const pending = pendingInput.value
  if (!key || !pending || pending.activityId !== activityId) { return }
  void act(async valid => {
    try
    {
      const turn = await AgentAPI.answerUserInput(key, pending.turn.id, activityId, answer)
      if (valid() && id.value === key) { acceptTurn(key, turn) }
    }
    catch (reason)
    {
      if (!valid() || id.value !== key) { return }
      if (reason instanceof ApiError && reason.status === 409)
      {
        await load()
        if (!valid() || id.value !== key || pendingInput.value?.activityId !== activityId) { return }
      }
      throw reason
    }
  })
}
function removeChat(): void
{
  const item = deleteTarget.value
  if (!item) { return }
  void act(async valid =>
  {
    deletingId.value = item.id
    await AgentAPI.delete(item.id)
    if (!valid()) { return }
    if (id.value === item.id) { await router.replace(chatRoute()) }
    if (!valid()) { return }
    drafts.delete(item.id)
    forget(item.id)
    confirmOpen.value = false
  }, deleteError)
}
</script>

<style scoped>
:global(html:has(.agent-workspace)) { overflow-y: hidden; }
.agent-workspace {
  --agent-border: 1px solid rgba(var(--v-theme-on-surface), .09);
  --agent-emphasis: color-mix(in srgb, rgb(var(--v-theme-primary)) 74%, rgb(var(--v-theme-on-surface)));
  --agent-question-bg: color-mix(in srgb, rgb(var(--v-theme-primary)) 16%, rgb(var(--v-theme-surface)));
  --agent-question-fg: color-mix(in srgb, rgb(var(--v-theme-primary)) 36%, rgb(var(--v-theme-on-surface)));
  accent-color: rgb(var(--v-theme-primary));
  flex: 1; min-width: 0; min-height: 0; container-type: inline-size; }
.agent-workspace :deep(::selection) { color:rgb(var(--v-theme-surface)); background:var(--agent-emphasis); }
.agent-workspace :deep(:focus-visible) { outline-color:rgb(var(--v-theme-primary)); }
.agent-history header,.agent-top,.agent-edit { display: flex; align-items: center; gap: 6px; }
.agent-history header { justify-content: space-between; }
.agent-history-title { margin: 14px 10px 8px; color: rgba(var(--v-theme-on-surface), .65); font-size: .8rem; font-weight: 600; }
.agent-new { flex: none; justify-content: start; }
.agent-history-list { display: grid; align-content: start; min-height: 0; overflow-y: auto; }
.agent-history-row { display: flex; align-items: center; min-width: 0; border-radius: 9px; }
.agent-history-row:hover { background: rgba(var(--v-theme-on-surface), .08); }
.agent-history-row.is-selected { background:rgba(var(--v-theme-primary),.12); }
.agent-history-row a { flex: 1; min-width: 0; padding: 9px 10px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; text-decoration: none; color: inherit; font-size: .86rem; }
.agent-history-row button { opacity: .65; }
.agent-history-row:is(:hover,:focus-within) button { opacity: .85; }
@media (hover: hover) {
  .agent-history-row:not(:hover, :focus-within) button { display: none; }
}
.agent-main { display: flex; min-width: 0; min-height: 0; flex: 1; flex-direction: column; }
.agent-top { padding: 5px clamp(12px,2vw,26px); min-height: 42px; }
.agent-top h1 { display: flex; gap: 8px; align-items: center; flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: .9rem; font-weight: 580; }
.agent-log { flex: 1; overflow-y: auto; overscroll-behavior: contain; min-height: 0; scroll-padding-block: 18px; }
.agent-page,.agent-compose { margin-inline: auto; width: min(100%, 51rem); min-width: 0; padding-inline: clamp(14px, 2.5vw, 30px); }
.agent-page { display: grid; gap: 34px; padding-block: 18px 26px; }
.agent-compose { flex: none; display: grid; gap: 6px; padding-block: 4px max(12px,env(safe-area-inset-bottom)); }
.agent-fill { flex: 1; }
.agent-load-error { display: flex; flex: 1; min-height: 0; overflow: auto; padding: var(--ui-card-padding); }
.agent-load-alert { flex: none; max-width: min(100%, 36rem); margin: auto; border: var(--agent-border); overflow-wrap: anywhere; }
.agent-load-alert :deep(.v-alert__content) { max-block-size: min(14rem, 45dvh); overflow-y: auto; }
.agent-load-alert :deep(.v-alert__prepend) { align-self: center; color: rgb(var(--v-theme-error)); }
.agent-load-alert :deep(.v-alert__append) { align-self: center; }
.agent-log.is-empty { display: grid; place-items: center; text-align: center; }
.agent-welcome { display: grid; justify-items: center; gap: 14px; padding: 18px; }
.agent-welcome .v-icon { font-size: 2.4rem; color: rgba(var(--v-theme-on-surface),.38); }
.agent-welcome h2 { font-size: clamp(1.23rem, 2vw, 1.7rem); font-weight: 520; letter-spacing: -.015em; }
.agent-file-panel { height: min(72dvh, 600px); overflow: hidden; border-radius: 14px; }
.agent-mobile { display: none; }
.agent-edit { justify-content: space-between; font-size: .875rem; }
@container (max-width: 680px) {
  .agent-mobile { display: inline-flex; }
  .agent-top { min-height: 38px; padding: 2px 8px; }
}
@container (max-width: 360px) {
  .agent-load-alert { grid-template-areas: "prepend content" ". append"; grid-template-columns: auto minmax(0, 1fr); row-gap: 4px; }
  .agent-load-alert :deep(.v-alert__prepend) { align-self: start; }
  .agent-load-alert :deep(.v-alert__append) { justify-self: end; }
}
</style>
