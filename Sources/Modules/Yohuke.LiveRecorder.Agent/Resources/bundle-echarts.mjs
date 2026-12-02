import { readFileSync, writeFileSync } from 'node:fs'
import { gzipSync } from 'node:zlib'

const web = new URL('../../../WebUI/', import.meta.url)
const pkg = new URL('node_modules/echarts/', web)
const read = (name) => readFileSync(new URL(name, pkg), 'utf8')
const { version } = JSON.parse(read('package.json'))
const lock = readFileSync(new URL('pnpm-lock.yaml', web), 'utf8')
const pinned = /^      echarts:\s*\n        specifier: [^\n]+\n        version: (\S+)/m.exec(lock)?.[1]
if (version !== pinned) throw new Error('Install the frozen WebUI lockfile before bundling ECharts.')

const license = ['NOTICE', 'LICENSE', 'licenses/LICENSE-d3'].map(read).join('\n\n')
const js = read('dist/echarts.min.js')
if (license.includes('*/') || /<\/script/i.test(license + js)) throw new Error('Review the new distribution before embedding it inline.')
const html = `<script>\n/*! Apache ECharts ${version}\n${license}\n*/\n${js}\n</script>`
writeFileSync(new URL(`echarts-${version}.html.gz`, import.meta.url), gzipSync(html, { level: 9 }))
