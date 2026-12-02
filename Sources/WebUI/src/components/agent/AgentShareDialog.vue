<template>
  <ContentCard :title="t('agentChat.share')">
    <form class="form-stack" @submit.prevent="publish">
      <v-autocomplete v-model="recipient" v-model:search="term" :items="options" item-title="displayName" item-value="id"
        :label="t('agentChat.recipient')" no-filter :loading="searching" :disabled="busy" hide-details clearable>
        <template #item="{props: itemProps, item}"><v-list-item v-bind="itemProps" :subtitle="item.id"/></template>
      </v-autocomplete>
      <v-select v-model="through" :items="eligible" item-title="question" item-value="id" :label="t('agentChat.shareThrough')"
        :disabled="busy" hide-details/>
      <v-alert v-if="error" type="error" density="compact">{{ error }}</v-alert>
      <v-list v-if="grants.length" density="compact">
        <v-list-item v-for="grant in grants" :key="grant.recipientId" :title="grant.displayName">
          <template #append>
            <v-btn variant="text" size="small" :disabled="busy" @click="revoke(grant.recipientId)">{{ t('agentChat.revoke') }}</v-btn>
          </template>
        </v-list-item>
      </v-list>
      <span v-if="notice" role="status">{{ notice }}</span>
      <div class="d-flex justify-end ga-2">
        <v-btn variant="text" :disabled="busy" @click="emit('close')">{{ t('agentChat.close') }}</v-btn>
        <v-btn type="submit" color="primary" :loading="busy" :disabled="busy || !recipient || !through">{{ t('agentChat.shareSnapshot') }}</v-btn>
      </div>
    </form>
  </ContentCard>
</template>
<script setup lang="ts">
import {computed, onMounted, onScopeDispose, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {AgentAPI} from '@/apis/AgentAPI'
import {agentTurnActive, type AgentTurn} from '@/models/agentChat'
import ContentCard from '@/components/common/ContentCard.vue'

const props = defineProps<{conversationId: string; turns: AgentTurn[]}>()
const emit = defineEmits<{close: []; busy:[value:boolean]}>()
const {t} = useI18n()
const eligible = computed(() => props.turns.filter(turn => !agentTurnActive(turn.state)).reverse())
const through = ref(eligible.value[0]?.id)
const recipient = ref<string>()
const term = ref('')
const grants = ref<Awaited<ReturnType<typeof AgentAPI.managedShares>>>([])
const options = ref<Awaited<ReturnType<typeof AgentAPI.recipients>>>([])
const error = ref(''), notice = ref('')
const busy = ref(false), searching = ref(false)
onScopeDispose(() => emit('busy',false))
onMounted(async () => {
  try { grants.value = await AgentAPI.managedShares(props.conversationId) }
  catch (e) { error.value = (e as Error).message }
})
watch(term, (query, _, cleanup) => {
  const controller = new AbortController()
  searching.value = true
  const timer = setTimeout(async () => {
    try {
      const list = await AgentAPI.recipients(query ?? '',controller.signal)
      if (!controller.signal.aborted) { options.value = list }
    } catch (e) {
      if (!controller.signal.aborted) { error.value = (e as Error).message }
    } finally { if (!controller.signal.aborted) { searching.value = false } }
  }, query ? 120 : 0)
  cleanup(() => { controller.abort(); clearTimeout(timer) })
}, {immediate:true})
async function update(action: () => Promise<unknown>, feedback: string) {
  if (busy.value) { return }
  busy.value = true
  emit('busy',true)
  error.value = notice.value = ''
  try {
    await action()
    grants.value = await AgentAPI.managedShares(props.conversationId)
    notice.value = feedback
  } catch (e) { error.value = (e as Error).message }
  finally { busy.value = false; emit('busy',false) }
}
function publish() {
  if (recipient.value && through.value) {
    void update(() => AgentAPI.publishShare(props.conversationId,recipient.value!,through.value!),t('agentChat.shared'))
  }
}
function revoke(account: string) {
  void update(() => AgentAPI.revokeShare(props.conversationId,account),t('agentChat.revoked'))
}
</script>
