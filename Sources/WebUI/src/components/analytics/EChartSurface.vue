<template>
  <div ref="surface" class="echart-surface" :style="{ height: `${height}px` }" role="img" :aria-label="label"/>
</template>

<script setup lang="ts">
import {onMounted, onScopeDispose, ref, watch} from 'vue'
import {init, use, type EChartsCoreOption, type EChartsType} from 'echarts/core'
import {LineChart, BarChart, ScatterChart} from 'echarts/charts'
import {
  GridComponent,
  TooltipComponent,
  AxisPointerComponent,
  DataZoomComponent,
  MarkAreaComponent,
  MarkLineComponent
} from 'echarts/components'
import {CanvasRenderer} from 'echarts/renderers'
import {bindSankeyFocus, type SankeyFocusResolver} from './sankeyFocus'

use([LineChart, BarChart, ScatterChart, GridComponent, TooltipComponent, AxisPointerComponent, DataZoomComponent, MarkAreaComponent, MarkLineComponent, CanvasRenderer])
const props = withDefaults(defineProps<{
  option: EChartsCoreOption
  label: string
  height?: number
  sankeyFocus?: SankeyFocusResolver
  pointerTooltip?: boolean
}>(), {height: 540})
const emit = defineEmits<{
  zoom: [fromMs: number, toMs: number]
  point: [offsetMs: number]
  'width-change': [width: number]
  'category-zoom': [firstIndex: number]
}>()
const surface = ref<HTMLDivElement>()
let chart: EChartsType | undefined
let resizeObserver: ResizeObserver | undefined
let themeObserver: MutationObserver | undefined
let resetSankeyFocus: (() => void) | undefined
let pointerPixel: [number, number] | undefined

function render(): void {
  if (!chart || !surface.value) {
    return
  }
  const foreground = getComputedStyle(surface.value).getPropertyValue('--v-theme-on-surface').trim()
  const textColor = foreground ? `rgb(${foreground})` : '#8292a2'
  resetSankeyFocus?.()
  chart.setOption({...props.option, textStyle: {color: textColor}, backgroundColor: 'transparent'}, {notMerge: true})
  if (pointerPixel) { refreshPointerTooltip() }
}

function gridTimeAtPixel(pixel: [number, number]): number | undefined {
  if (!chart || !Array.isArray(props.option.xAxis)) {
    return undefined
  }
  for (let index = 0; index < props.option.xAxis.length; index++) {
    if (chart.containPixel({gridIndex: index}, pixel)) {
      const offset = Number(chart.convertFromPixel({xAxisIndex: index}, pixel[0]))
      return Number.isFinite(offset) ? offset : undefined
    }
  }
  return undefined
}

function refreshPointerTooltip(): void {
  if (!chart) { return }
  const pixel = pointerPixel
  const offsetMs = pixel ? gridTimeAtPixel(pixel) : undefined
  if (!pixel || offsetMs === undefined) {
    chart.dispatchAction({type: 'updateAxisPointer', currTrigger: 'leave'})
    return
  }
  const [x, y] = pixel
  // Axis tooltips cache the nearest samples. This panel uses the continuous pointer time.
  chart.dispatchAction({type: 'updateAxisPointer', currTrigger: 'mousemove', x, y})
  chart.dispatchAction({type: 'showTip', x, y, tooltip: {formatterParams: {offsetMs}}})
}

onMounted(() => {
  chart = init(surface.value!, undefined, {renderer: 'canvas'})
  if (props.sankeyFocus) { resetSankeyFocus = bindSankeyFocus(chart, () => props.sankeyFocus) }
  chart.on('datazoom', () => {
    const zoom = (chart!.getOption().dataZoom as {
      start?: number;
      end?: number;
      startValue?: number;
      endValue?: number
    }[] | undefined)?.[0]
    const axes = props.option.xAxis as { type?: string; max?: number } | { type?: string; max?: number }[] | undefined
    const axis = Array.isArray(axes) ? axes[0] : axes
    if (axis?.type === 'category' && typeof zoom?.startValue === 'number') {
      emit('category-zoom', zoom.startValue)
    }
    const maximum = Array.isArray(axes) ? axes[0]?.max : undefined
    if (zoom && typeof maximum === 'number') {
      emit('zoom', zoom.startValue ?? (zoom.start ?? 0) / 100 * maximum, zoom.endValue ?? (zoom.end ?? 100) / 100 * maximum)
    }
  })
  chart.on('click', event => {
    const value = event.value
    if (event.seriesType === 'scatter' && Array.isArray(value)) {
      const offset = Number(value[2])
      if (Number.isFinite(offset)) {
        emit('point', offset)
      }
    }
  })
  chart.getZr().on('click', event => {
    const offset = gridTimeAtPixel([event.offsetX, event.offsetY])
    if (offset !== undefined) { emit('point', offset) }
  })
  resizeObserver = new ResizeObserver(() => {
    if (chart) {
      chart.resize()
      if (pointerPixel) { refreshPointerTooltip() }
      emit('width-change', chart.getWidth())
    }
  })
  resizeObserver.observe(surface.value!)
  themeObserver = new MutationObserver(render)
  themeObserver.observe(surface.value!.closest('.v-application') ?? document.documentElement, {
    attributes: true,
    attributeFilter: ['class', 'style']
  })
  render()
  if (props.pointerTooltip) {
    const zr = chart.getZr()
    const move = (event: {offsetX: number; offsetY: number}) => {
      pointerPixel = [event.offsetX, event.offsetY]
      refreshPointerTooltip()
    }
    zr.on('mousemove', move)
    zr.on('mousewheel', move)
    zr.on('click', move)
    zr.on('globalout', () => {
      pointerPixel = undefined
      refreshPointerTooltip()
    })
  }
})
watch(() => props.option, render)
onScopeDispose(() => {
  resizeObserver?.disconnect()
  themeObserver?.disconnect()
  chart?.dispose()
})
</script>

<style scoped>.echart-surface {
  width: 100%;
  min-width: 0;
}</style>
