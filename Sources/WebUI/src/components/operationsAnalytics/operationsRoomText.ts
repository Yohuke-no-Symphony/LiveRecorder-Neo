const ROOM_REFERENCE = /\[\[room:([1-9]\d*)\]\]|(?<![a-z\d_])room[\t\p{Zs}]+([1-9]\d*)(?![a-z\d_]|\.\d)|(?:直播间|房间|ルーム)[\t\p{Zs}]*([1-9]\d*)(?![\d_]|\.\d)/giu
const STABLE_PREFIX = '[[room:'

export type OperationsRoomText = (value: string, streaming?: boolean) => string

export function operationsRoomText(roomIds: readonly string[], roomName: (id: string) => string): OperationsRoomText
{
  return (value, streaming) =>
  {
    const text = streaming ? withoutIncompleteReference(value) : value
    return text.replace(ROOM_REFERENCE, (reference: string, token: string, english: string, other: string) =>
    {
      const number = token ?? english ?? other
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
  if (pending && (STABLE_PREFIX.startsWith(pending) || /^\[\[room:[1-9]\d*\]?$/u.test(pending)))
  {
    return value.slice(0, start)
  }
  return value.endsWith('[') ? value.slice(0, -1) : value
}
