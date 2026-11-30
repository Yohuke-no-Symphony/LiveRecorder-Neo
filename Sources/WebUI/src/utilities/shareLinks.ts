export {copyText as copyShareLink} from './clipboard'

export function absoluteShareLink(path: string): string
{
  return new URL(path, window.location.origin).href
}
