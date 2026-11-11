// Loads Apache ECharts (Apache-2.0) for the page builder's charts, the first time one is shown:
// its core, with the charts and components they draw with registered (a custom chart can use any
// of these). Gears UI's TChart does the same for its simpler charts; pages use this one so the
// Studio doesn't wait on a Gears UI release for each chart type.
let loading: Promise<typeof import('echarts/core')> | null = null

export function loadECharts() {
  loading ??= (async () => {
    const [core, charts, components, renderers, features] = await Promise.all([
      import('echarts/core'), import('echarts/charts'), import('echarts/components'), import('echarts/renderers'), import('echarts/features')
    ])
    core.use([
      charts.BarChart, charts.LineChart, charts.PieChart, charts.ScatterChart, charts.FunnelChart, charts.HeatmapChart,
      charts.TreemapChart, charts.SunburstChart, charts.SankeyChart, charts.RadarChart, charts.GaugeChart, charts.BoxplotChart,
      charts.CandlestickChart, charts.EffectScatterChart, charts.ThemeRiverChart,
      components.GridComponent, components.TooltipComponent, components.LegendComponent, components.VisualMapComponent,
      components.DatasetComponent, components.TransformComponent, components.TitleComponent, components.MarkLineComponent,
      components.MarkPointComponent, components.MarkAreaComponent, components.DataZoomComponent, components.PolarComponent,
      components.RadarComponent, components.SingleAxisComponent, components.GraphicComponent,
      renderers.SVGRenderer, renderers.CanvasRenderer, features.LabelLayout, features.UniversalTransition
    ])
    return core
  })()
  return loading
}
