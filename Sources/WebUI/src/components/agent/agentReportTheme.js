// Runs inside the opaque report frame. WebKit may use the OS preference inside srcdoc
// even when the embedding page explicitly chooses the other color scheme.
(() => {
  let scheme = document.currentScript.dataset.scheme
  const preferScheme = /\(\s*prefers-color-scheme\s*:\s*(dark|light)\s*\)/gi
  const usesScheme = text => /\(\s*prefers-color-scheme\s*:/i.test(text)
  const resolved = text => text.replace(preferScheme, (_, name) =>
    name.toLowerCase() === scheme ? '(min-width: 0px)' : '(max-width: -1px)')
  const nativeMatch = window.matchMedia.bind(window)
  const queries = new Map()
  const originalMedia = new WeakMap()

  window.addEventListener('click', event => {
    const path = event.target.closest?.('a[href]')?.getAttribute('href')
    const type = path?.startsWith('/sessions/') || path?.startsWith('/archives/live/') ? 'agent-report-playback' :
      path?.startsWith('/operations-analytics?') ? 'agent-report-operations' : undefined
    if (!type) return
    event.preventDefault()
    if (event.isTrusted) parent.postMessage({type, path}, '*')
  }, true)

  function updateMedia(media) {
    const original = originalMedia.get(media) ?? media.mediaText
    if (!usesScheme(original)) return
    originalMedia.set(media, original)
    const value = resolved(original)
    if (value !== media.mediaText) media.mediaText = value
  }

  function updateRules(rules) {
    for (const rule of rules) {
      if (rule instanceof CSSMediaRule) updateMedia(rule.media)
      if ('cssRules' in rule) updateRules(rule.cssRules)
    }
  }

  function updateStyleSheets() {
    for (const sheet of document.styleSheets) {
      updateMedia(sheet.media)
      try { updateRules(sheet.cssRules) } catch { /* Unavailable sheets have no report styles to update. */ }
    }
  }

  function updateColors() {
    document.documentElement.style.colorScheme = scheme
    updateStyleSheets()
    for (const query of queries.values()) query.refresh()
  }

  window.matchMedia = query => {
    if (!usesScheme(query)) return nativeMatch(query)
    if (queries.has(query)) return queries.get(query)
    const events = new EventTarget()
    let current = nativeMatch(resolved(query))
    let previous = current.matches
    function changed() {
      if (previous === current.matches) return
      previous = current.matches
      const event = new MediaQueryListEvent('change', {media:query, matches:previous})
      events.dispatchEvent(event)
      result.onchange?.call(result, event)
    }
    const result = Object.assign(events, {
      media:query, onchange:null,
      addListener(listener) { events.addEventListener('change', listener) },
      removeListener(listener) { events.removeEventListener('change', listener) },
      refresh() {
        current.removeEventListener('change', changed)
        current = nativeMatch(resolved(query))
        current.addEventListener('change', changed)
        changed()
      },
    })
    Object.defineProperty(result, 'matches', {get:() => current.matches})
    current.addEventListener('change', changed)
    queries.set(query, result)
    return result
  }

  window.addEventListener('message', event => {
    const message = event.data
    if (event.source !== parent || message?.type !== 'agent-report-theme') return
    if (message.scheme !== 'dark' && message.scheme !== 'light' || message.scheme === scheme) return
    scheme = message.scheme
    updateColors()
  })
  updateColors()
  document.addEventListener('DOMContentLoaded', updateStyleSheets, {once:true})
  new MutationObserver(changes => {
    if (changes.some(change => change.target.parentElement?.closest('style') || change.target.nodeName === 'STYLE' ||
      Array.from(change.addedNodes).some(node => node.nodeName === 'STYLE' || node.nodeType === 1 && node.querySelector('style')))) {
      updateStyleSheets()
    }
  }).observe(document.documentElement, {subtree:true, childList:true, characterData:true})
})()
