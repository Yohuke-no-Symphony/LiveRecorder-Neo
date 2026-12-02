// @vitest-environment jsdom
import {flushPromises, mount} from '@vue/test-utils'
import {afterEach, expect, it, vi} from 'vitest'
import {nextTick} from 'vue'
import AgentImagePreview from '../src/components/agent/AgentImagePreview.vue'
import {i18n} from '../src/plugins/i18n'

afterEach(() => vi.restoreAllMocks())

async function openImage() {
  const wrapper = mount(AgentImagePreview, {
    props: {name: 'chart.png', src: '/chart.png'},
    global: {plugins: [i18n], stubs: {VBtn: {template: '<button><slot/></button>'}, ContentLoading: true}},
  })
  const area = wrapper.get<HTMLElement>('.agent-image-viewport')
  const image = wrapper.get('img')
  Object.defineProperties(image.element, {
    naturalWidth: {value: 1200}, naturalHeight: {value: 600},
    offsetWidth: {value: 400}, offsetHeight: {value: 200},
  })
  Object.defineProperties(area.element, {
    clientWidth: {value: 400}, clientHeight: {value: 200},
    setPointerCapture: {value: vi.fn()}, hasPointerCapture: {value: () => true}, releasePointerCapture: {value: vi.fn()},
  })
  vi.spyOn(area.element, 'getBoundingClientRect').mockReturnValue(new DOMRect(0, 0, 400, 200))
  await image.trigger('load')
  await flushPromises()
  return {wrapper, area, image}
}

it.each(['ctrlKey', 'metaKey'])('只在 %s 按住时接管滚轮，并保持鼠标所指的图像位置', async modifier => {
  const {wrapper, area, image} = await openImage()
  try {
    const fitTransform = image.element.style.transform
    const options = {cancelable: true, deltaY: -Math.log(2) / .002, clientX: 300, clientY: 125}
    const plain = new WheelEvent('wheel', options)
    area.element.dispatchEvent(plain)
    expect(plain.defaultPrevented).toBe(false)
    const wheel = new WheelEvent('wheel', {...options, [modifier]: true})
    area.element.dispatchEvent(wheel)
    await nextTick()
    expect(wheel.defaultPrevented).toBe(true)
    expect(image.element.style.transform).toBe('translate(-100px, -25px) scale(2)')
    await wrapper.get('button[aria-label="适应窗口"]').trigger('click')
    expect(image.element.style.transform).toBe(fitTransform)
  } finally { wrapper.unmount() }
})

it('放大后拖拽限于图像边缘，松开后停止平移', async () => {
  const {wrapper, area, image} = await openImage()
  try {
    await wrapper.get('button[aria-label="放大"]').trigger('click')
    const drag = {pointerId: 2, button: 0}
    area.element.dispatchEvent(new PointerEvent('pointerdown', {...drag, clientX: 100, clientY: 90}))
    expect(area.element.setPointerCapture).toHaveBeenCalledWith(2)
    area.element.dispatchEvent(new PointerEvent('pointermove', {...drag, clientX: 900, clientY: -300}))
    await nextTick()
    expect(image.element.style.transform).toBe('translate(100px, -50px) scale(1.5)')
    area.element.dispatchEvent(new PointerEvent('pointerup', drag))
    area.element.dispatchEvent(new PointerEvent('pointermove', {...drag, clientX: 30, clientY: 20}))
    await nextTick()
    expect(image.element.style.transform).toBe('translate(100px, -50px) scale(1.5)')
  } finally { wrapper.unmount() }
})

it('在放大的图片上右键或 Control 单击可打开浏览器图片菜单', async () => {
  const {wrapper, area, image} = await openImage()
  try {
    await wrapper.get('button[aria-label="放大"]').trigger('click')
    for (const options of [{button: 2}, {button: 0, ctrlKey: true}]) {
      image.element.dispatchEvent(new PointerEvent('pointerdown', {bubbles: true, pointerId: 3, ...options}))
      const menu = new MouseEvent('contextmenu', {bubbles: true, cancelable: true, ...options})
      image.element.dispatchEvent(menu)
      expect(menu.defaultPrevented).toBe(false)
      expect(area.element.setPointerCapture).not.toHaveBeenCalled()
      expect(area.classes()).not.toContain('dragging')
    }
  } finally { wrapper.unmount() }
})
