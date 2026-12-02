import type { OperationsAiUserAlias } from '@/models/operationsAi'

const REFERENCE = /\[\[user:[\da-f]{16}\]\]|\[\[room:([1-9]\d*)\]\]|(?<![a-z\d_])room[\t\p{Zs}]+([1-9]\d*)(?![a-z\d_]|\.\d)|(?:直播间|房间|ルーム)[\t\p{Zs}]*([1-9]\d*)(?![\d_]|\.\d)/giu

export type OperationsRoomText = (value: string, streaming?: boolean) => string

export function operationsRoomText(roomIds: readonly string[], roomName: (id: string) => string,
  userAliases?: readonly OperationsAiUserAlias[] | null): OperationsRoomText
{
  const users = new Map<string, string>()
  const names = new Map<string, number>()
  for (const user of userAliases ?? []) { names.set(user.name, (names.get(user.name) ?? 0) + 1) }
  for (const user of userAliases ?? [])
  {
    const label = user.name && (names.get(user.name) ?? 0) > 1 ? user.name + ' (UID ' + user.uid + ')' : user.name || user.uid
    users.set(user.alias.toLowerCase(), label)
  }
  return (value, streaming) =>
  {
    const text = streaming ? withoutIncompleteReference(value) : value
    return text.replace(REFERENCE, (reference: string, token: string, english: string, other: string) =>
    {
      const number = token ?? english ?? other
      if (!number) { return users.get(reference.toLowerCase()) ?? reference }
      const roomId = roomIds[Number(number) - 1] ?? (!token && roomIds.includes(number) ? number : undefined)
      return roomId === undefined ? reference : roomName(roomId)
    })
  }
}

export function operationsAiJsonText(value: string, formatText: OperationsRoomText): string
{
  try
  {
    return JSON.stringify(JSON.parse(value), function (this: Record<string, unknown>, key, item: unknown)
    {
      if (typeof item !== 'string') { return item }
      const property = key.toLowerCase()
      const archive = property === 'text' && /^(danmu|superchat|livemarker|translation)$/iu.test(String(this.kind ?? this.Kind))
      const preview = property === 'preview' && this.truncated === true
      return archive || preview ? item : formatText(item)
    }, 2)
  }
  catch
  {
    return formatText(value)
  }
}

function withoutIncompleteReference(value: string): string
{
  const start = value.lastIndexOf('[[')
  const pending = start === -1 ? '' : value.slice(start).toLowerCase()
  if (pending && ('[[room:'.startsWith(pending) || '[[user:'.startsWith(pending) ||
    /^\[\[(?:room:[1-9]\d*\]?|user:[\da-f]{0,16}\]?)$/u.test(pending)))
  {
    return value.slice(0, start)
  }
  return value.endsWith('[') ? value.slice(0, -1) : value
}
