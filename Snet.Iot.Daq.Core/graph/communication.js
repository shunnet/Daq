// WPF WebView2 和 Web 共用同一套离线图谱。宿主负责主题、数据采样和窗口控制。
const styles = `
:host {
    display:block;height:100%;overflow:hidden;color-scheme:dark;
    --bg:#071323;--panel:#102136;--tile:#132b43;--grid:#233c54;--text:#eff7ff;--dim:#a0b7cd;
    --cyan:#48caff;--green:#33e5ad;--yellow:#ffd062;--red:#ff8585;
    --plot-b:#689fff;--plot-d:#c89aff;
    color:var(--text);background:var(--bg);font:16px "Segoe UI","Microsoft YaHei UI",sans-serif;
    font-variant-numeric:tabular-nums;
}
:host([data-theme="light"]) {
    color-scheme:light;--bg:#ebf2f9;--panel:#fff;--tile:#f1f7fd;--grid:#d6e3ef;--text:#112c47;--dim:#526f89;
    --cyan:#0075b8;--green:#007b60;--yellow:#a66700;--red:#c63d49;
    --plot-b:#2662e7;--plot-d:#8558c5;
}
*{box-sizing:border-box;scrollbar-width:thin;scrollbar-color:var(--grid) transparent}
[hidden]{display:none!important}
#screen{position:relative;display:flex;flex-direction:column;height:100%;overflow:auto}
button{background:none;border:0;padding:0;cursor:pointer;color:inherit;font:inherit;border-radius:7px}
button:hover{background:color-mix(in srgb,var(--cyan) 12%,transparent);color:var(--cyan)}
button:focus-visible,.node:focus-visible{outline:2px solid var(--cyan);outline-offset:-2px}
.icon{width:23px;height:23px;flex:none}
header,nav,h2,button,.alert,.empty{display:flex;align-items:center;gap:10px}
header{padding:0 24px;flex:none;height:68px;gap:15px;border-bottom:1px solid var(--grid)}
header>.logo{width:32px;height:32px;object-fit:contain;flex:none}
strong{font-size:25px}
code,header time{font:16px Consolas,monospace;letter-spacing:1px;color:var(--dim)}
code,nav{border-left:1px solid var(--grid);padding-left:20px}
.live-label{margin-left:auto;color:var(--green)}
.live-label:before,td i{content:"";display:inline-block;margin-right:9px;width:8px;height:8px;border-radius:50%;background:currentColor}
nav{gap:4px;padding-left:12px}
nav button{width:40px;height:40px;justify-content:center}
#close:hover{background:var(--red);color:var(--bg)}
main{flex:1;min-height:0;display:grid;grid-template-columns:minmax(0,2.17fr) minmax(0,1fr);
    grid-template-rows:94px minmax(0,1fr) 23.4%;padding:20px 24px 22px;gap:18px}
.panel{min-width:0;min-height:0;border:1px solid var(--grid);background:var(--panel);border-radius:15px;
    display:flex;flex-direction:column;overflow:hidden}
h2{margin:0;padding:0 22px;font-size:19px;min-height:52px;font-weight:600}
small{font-weight:400;color:var(--dim);font-size:14px}
h2 button{flex:none;padding:5px 10px;font-size:15px;color:var(--cyan);font-weight:500}
h2 button:last-child,h2 b{margin-left:auto}
.clip,td,th,td button{display:block;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.metrics,#status{grid-column:1/-1}
/* 六项指标共享卡片布局。窄卡优先保留完整标题和读数，右侧装饰图形按剩余空间缩放。 */
.metrics{display:grid;grid-template-columns:repeat(6,minmax(0,1fr));gap:12px}
.tile{container-type:inline-size;min-width:0;display:grid;align-content:center;
    grid-template-columns:auto minmax(0,1fr);column-gap:6px;row-gap:5px;padding:0 18px;
    border:1px solid var(--grid);border-radius:14px;color:var(--dim);
    background:radial-gradient(ellipse at right bottom,color-mix(in srgb,var(--tone) 9%,transparent),transparent 78%),var(--panel)}
.tile span{display:flex;align-items:center;gap:7px;font-size:15px;line-height:20px;white-space:nowrap;grid-column:1/-1}
.tile .icon{flex:none;width:18px;height:18px;color:var(--tone)}
.tile b{white-space:nowrap;color:var(--text);font:600 29px/1.1 "Segoe UI",sans-serif;font-variant-numeric:tabular-nums}
.tile small{font-size:15px;font-weight:500;margin-left:5px}
.tile-art{width:64px;max-width:100%;height:32px;place-self:end;color:var(--tone)}
.tile.gauge{grid-template-columns:minmax(0,1fr) auto}
.tile.gauge span{grid-column:1}
.gauge b{color:var(--tone)}
.gauge small{color:inherit;margin-left:2px}
.metric-ring{grid-column:2;grid-row:1/3;align-self:center;display:grid;place-items:center;
    width:46px;height:46px;border-radius:50%;background:conic-gradient(var(--tone) var(--fill,0%),var(--grid) 0)}
.metric-ring:before,.metric-ring .icon{grid-area:1/1}
.metric-ring:before{content:"";width:82%;height:82%;background:var(--panel);border-radius:50%}
@container (max-width:190px){
    .tile span{font-size:14px;gap:5px}
    .tile-art{width:46px}
    .metric-ring{width:38px;height:38px}
    .tile b{font-size:24px}
}
@container (max-width:155px){
    .tile-art{display:none}
    .tile span{font-size:13px}
    .metric-ring{width:30px;height:30px}
    .metric-ring .icon{width:15px;height:15px}
}
#topology{position:relative}
#map{flex:1;min-height:0;overflow:auto;background:radial-gradient(ellipse at 50% 57%,color-mix(in srgb,var(--cyan) 9%,transparent),transparent 72%),
 radial-gradient(circle at center,color-mix(in srgb,var(--dim) 30%,transparent) 1px,transparent 1.2px) center/26px 26px}
#map>svg{display:block;width:100%;min-height:100%;fill:var(--text)}
#map.links{position:relative}
#map.links canvas{position:absolute;pointer-events:none}
/* 将可见机架的扫描层与静态模型分开合成，避免流光和灯带触发整机重绘。 */
#map.links .hardware>.fx,#map.links .rate-bars,#map.links .wave-trace{will-change:transform;transform:translateZ(0)}
.node{cursor:pointer;outline:none}
.node:hover .hit,.node:focus-visible .hit{fill:var(--cyan);fill-opacity:.09;stroke:var(--cyan)}
.edge{color:var(--dim)}
.edge.live{color:var(--cyan)}
.edge.warning{color:var(--yellow)}
/* 路径统一归一化为 100，半程一组脉冲。动画只在可传输且未要求减弱动态效果时运行。 */
@media(prefers-reduced-motion:no-preference){
    .edge.live .pulse{animation:transmit var(--duration) linear var(--delay) infinite}
}
@keyframes transmit{to{stroke-dashoffset:-100}}
.edge.fail{color:var(--red)}
.edge:not(.live) .pulse{display:none}
/* 状态色仅作用于设备灯带，文字和链路仍使用独立的状态映射。 */
.source{--signal:#29f6df}
.destination{--signal:#50cfff}
[data-state="1"]{--signal:#7890a8}
[data-state="2"]{--signal:#ffbe47}
[data-state="3"]{--signal:#ff6378}
.hardware{color:var(--signal);pointer-events:none}
/* 设备节点优先保留完整状态，长名称由浏览器省略，悬浮可查看全名。 */
.node-heading{display:flex;align-items:center;gap:8px;height:28px;pointer-events:none}
.node-heading .name{font-size:20px;font-weight:600}
.node-status{display:flex;align-items:center;gap:4px;flex:none;padding:2px 7px;border-radius:6px;font:600 13px/19px "Segoe UI","Microsoft YaHei UI",sans-serif;
    color:var(--state);background:color-mix(in srgb,currentColor 11%,transparent)}
/* 大图名称和状态居中排列，优先保留完整状态。中央读数为流光预留通道。 */
.machine-info,.transfer-info{display:flex;flex-direction:column;align-items:center;justify-content:space-between;height:100%;
    pointer-events:none;font-size:17px;color:var(--dim)}
.machine-info .node-heading{height:36px;max-width:100%;gap:12px;color:var(--text)}
.machine-info .name{font-size:26px}
.machine-info .node-status{gap:6px;font-size:16px;padding:5px 10px;border-radius:9px}
.machine-role,.transfer-info>div:not(.coverage){display:flex;align-items:center;gap:8px}
.machine-role .icon,.transfer-info .icon{width:21px;height:21px;color:var(--cyan)}
.source .machine-role .icon{color:var(--green)}
.transfer-info .speed{color:var(--cyan);font-size:40px;font-weight:600;line-height:48px}
/* 上方聚合转发数据，中间留出流光通道，下方只表示有效点位占比。 */
.transfer-info .throughput{font-size:17px;white-space:nowrap}
.throughput .unit{align-self:flex-end;margin-bottom:6px}
.spark{width:192px;height:36px;color:var(--cyan);margin-bottom:46px}
.spark .shine{display:none}
.coverage{display:grid;align-items:center}
.transfer-info .coverage{grid-template-columns:52px auto;gap:16px 20px;line-height:25px}
.transfer-info .segments{grid-column:1/-1;justify-self:center;width:calc(100% + 44px)}
.coverage svg{width:52px;height:52px;color:var(--coverage)}
.coverage .valid{color:var(--coverage);font-weight:600}
.transfer-info .valid{display:block;font-size:21px}
.segments{height:7px;background:var(--grid);mask:linear-gradient(90deg,#000 75%,transparent 75%) 0 0/6.25% 100% repeat-x;border-radius:2px}
.segments::before{content:"";display:block;height:100%;width:var(--portion);background:var(--coverage)}
/* 数值与单位分层，波形只表达采集活动，实际频率由宿主提供。 */
.collection-reading{fill:var(--dim);font-size:14px}
.collection-reading tspan:first-child{fill:var(--text);font-size:19px;font-weight:600}
.energized .collection-reading .frequency-number{fill:var(--cyan)}
.collection-reading .wave-trace{display:none}
/* 小机架的柱形仅指示转发活动，实际速率以旁边的读数为准。 */
.rate-bars{fill:var(--dim)}
.rate-bars rect{transform:scaleY(.2)}
.energized .rate-bars,.energized .rate-number{fill:var(--cyan)}
.rate-number{font-size:22px;font-weight:600}
.fx{display:none}
@media(prefers-reduced-motion:no-preference){
    /* 仅有实际流量时才启动小机架的投影和速率柱，避免空闲时误示传输。 */
    .energized .rate-bars rect{animation:level 1s ease-in-out infinite alternate}
    .energized .shine{display:inline;stroke-dasharray:16 84;animation:travel 2s linear infinite}
    .energized .segments::before{background-size:200% 100%;
        background-image:linear-gradient(90deg,transparent,#0005,transparent);animation:segmentSweep 2.5s linear infinite}
    .energized .fx{display:inline}
    .energized .wave-trace{display:inline;stroke:var(--text);stroke-dasharray:18 82;animation:travel 1.2s linear infinite}
    .energized .scan{animation:sweep 2.8s ease-in-out infinite}
    .energized .orbit{animation:rotate 4s linear infinite}
    .energized .hologram{animation:hoverCube 3.2s ease-in-out infinite}
    .energized .packet{animation:send 2.4s ease-in-out infinite}
    .energized .rail{animation:travel 3.6s linear infinite}
}
@keyframes segmentSweep{to{background-position:-200% 0}}
@keyframes level{from{transform:scaleY(.22)}to{transform:scaleY(1)}}
@keyframes sweep{
    0%,100%{transform:translateY(0);opacity:0}
    12%,81%{opacity:1}
    90%{transform:translateY(68px);opacity:0}
}
@keyframes hoverCube{50%{transform:translateY(-6px)}}
@keyframes rotate{to{transform:rotate(360deg)}}
@keyframes send{
    0%,15%{transform:translateX(0);opacity:0}
    25%,64%{opacity:1}
    83%,100%{transform:translateX(79px);opacity:0}
}
@keyframes travel{to{stroke-dashoffset:-100}}
@media(prefers-reduced-motion:reduce){.pulse{display:none}}
aside{display:grid;grid-template-rows:repeat(2,minmax(0,1fr));min-width:0;gap:18px}
/* 两张趋势卡共用时间轴和指针。联动读数靠右显示，绘图区占用剩余空间。 */
.trend{--tone:var(--cyan);padding:10px 16px;color:var(--dim);font-size:13px;container-type:inline-size}
.trend:first-child{--tone:var(--green)}
.trend h2{padding:0;min-height:30px;color:var(--text);font-size:18px;gap:7px}
.trend h2 b{color:var(--tone);font-size:21px;white-space:nowrap}
.trend footer{display:flex;align-items:center;justify-content:space-between;gap:4px}
.trend-readout{margin:2px 0 4px;text-align:right;white-space:nowrap;min-width:0;overflow:hidden;text-overflow:ellipsis}
.trend-readout time{color:var(--cyan);margin-right:6px}
.trend-readout b,.trend footer b{color:var(--text);font-weight:600}
.trend footer{border-top:1px solid var(--grid);padding-top:6px;margin-top:4px;white-space:nowrap}
.trend footer>span,.trend footer button{display:flex;align-items:center;gap:4px}
.trend footer .icon,.trend-readout .icon{width:1.15em;height:1.15em;color:var(--cyan);vertical-align:middle}
.trend-readout .icon{margin-right:4px}
.trend footer button .icon{color:var(--yellow)}
.trend footer button b{color:var(--yellow)}
.chart{flex:1;container-type:size;position:relative;min-height:0;cursor:crosshair;touch-action:pan-y}
.chart:focus-visible{outline:2px solid var(--cyan);border-radius:4px}
.chart svg{display:block;width:100%;height:100%;fill:currentColor;font-size:13px}
@container (height < 110px){.chart svg{font-size:12px}}
.chart .empty{position:absolute;inset:0}
.chart .marker{fill:var(--tone);stroke:var(--panel);stroke-width:1.5}
.chart .focus-point{fill:var(--text)}
.chart .halo{fill:var(--tone);opacity:.18}
@media(prefers-reduced-motion:no-preference){.chart .halo{animation:trendBeat 1.8s ease-in-out infinite}}
@keyframes trendBeat{50%{opacity:.07;r:10px}}
@container (max-width:400px){
    .trend h2{font-size:16px}
    .trend-readout,.trend footer{font-size:12px}
}
@container (max-width:345px){
    .trend footer time{display:none}
    .trend footer>span,.trend footer button{gap:2px}
    .trend-readout,.trend footer{font-size:11px}
}

.trend:not(.inspecting) .trend-readout:before{content:"";display:inline-block;width:6px;height:6px;border-radius:50%;background:var(--tone);margin-right:6px}
.trend h2 b small{font-size:13px;color:inherit;margin-left:3px}
.scroll{min-height:0;overflow:auto}
.empty{height:100%;justify-content:center;color:var(--dim)}
#notice{background:color-mix(in srgb,var(--tone) 9%,transparent);color:var(--tone);padding:10px 16px;border-radius:9px}
#notice{margin:8px 21px 12px;height:48px;flex:none;text-align:left}
#notice:hover{box-shadow:inset 0 0 0 1px var(--tone)}
time{white-space:nowrap}
#notice time,.alert time{margin-left:auto;color:var(--dim);font-size:14px}
/* 概览与拓扑共用主面板。分隔线区分统计区和明细区，不叠加卡片背景。 */
#summary{position:absolute;inset:0;display:grid;grid-template-rows:50px minmax(242px,1.6fr) minmax(146px,1fr);background:var(--panel);overflow:auto;container:summary / inline-size}
#summary.expanded{grid-template-rows:50px minmax(0,1fr)}
#summary>h2{min-height:0;border-bottom:1px solid var(--grid)}
#summaryStats{display:grid;grid-template-columns:27% 40% 33%;min-height:0}
#summaryStats section{display:flex;flex-direction:column;padding:10px 16px;min-width:0;min-height:0}
#summaryStats section+section{border-left:1px solid var(--grid)}
#summary section h2{font-size:15px;padding:0;min-height:24px;gap:6px}
#summary section .icon,#overview .icon,#dismiss .icon{width:17px;height:17px;color:var(--cyan)}
#summary section h2 small{margin-left:auto;font-size:12px;white-space:nowrap}
#summary .scroll{flex:1;overflow-x:hidden}
#summary.expanded #summaryStats,#summary.expanded #tracePair,#summary:not(.expanded) #timeline{display:none}
#collapseTrace{margin-left:auto}

#overview,#dismiss{margin-left:auto;color:var(--cyan);gap:6px;font-size:15px}
#overview{background:var(--tile)}
#overview:hover{background:var(--grid)}
#topology>h2 #back{margin-left:auto}
/* 对称列保证仪表居中，长标题只在左列省略。窄屏把仪表移到第二行。 */
#topology>h2:has(#deviceCoverage:not([hidden])){display:grid;grid-template-columns:minmax(0,1fr) auto minmax(0,1fr)}
#topology>h2:has(#deviceCoverage:not([hidden]))>.icon{grid-area:1/1}
#topology>h2:has(#deviceCoverage:not([hidden])) #caption{grid-area:1/1;margin-left:32px}
#deviceCoverage{grid-area:1/2;grid-template-columns:34px auto;column-gap:10px;row-gap:4px;white-space:nowrap}
#deviceCoverage svg{grid-row:1/3;width:34px;height:34px}
#deviceCoverage .valid{margin-left:12px;font-size:16px}
#deviceCoverage .segments{grid-column:2;width:100%;height:5px}
/* 三环对应优质点位、正常设备和可用转发通道，空分母保留底轨。 */
#health{flex:1;display:flex;flex-direction:column;min-height:0}
.health-rings{position:relative;min-height:0;flex:1;display:grid;place-items:center;margin:4px}
.health-rings svg{position:absolute;width:100%;height:100%;transform:rotate(-90deg);fill:none;stroke-width:8}
.health-rings circle{stroke:var(--grid)}
.health-rings .arc{stroke:var(--tone);transition:stroke-dasharray .45s}
.health-rings div{text-align:center;font-size:12px;color:var(--dim)}
.health-rings b{display:block;font-size:17px;color:var(--text)}
.measure,.band,.rank{display:grid;gap:6px;align-items:center;min-height:20px;font-size:12px}
.measure{grid-template-columns:auto 1fr auto;height:10%;min-height:22px}
.measure:before,.trace-legend span:before,.band label:before,.rank b:before{content:"";display:inline-block;width:7px;height:7px;border-radius:50%;background:var(--tone)}
.band label:before,.rank b:before,.trace-legend span:before{margin-right:5px}
#distribution{display:grid;align-content:space-around;flex:1;overflow:auto}
.band{grid-template-columns:89px 1fr auto 47px;min-height:16px}
.band b{min-width:40px}
.band i{display:block;height:5px;background:var(--grid);border-radius:6px;overflow:hidden}
.band i:before{content:"";display:block;width:var(--value);height:100%;border-radius:inherit;background:var(--tone)}
.band span,.rank span,.trace-axis,.trace-legend,.trace-name small{color:var(--dim)}
.band b,.band span,.rank span,.trace-row>span:last-child{text-align:right}
#summary #rankTitle{border-top:1px solid var(--grid);padding-top:5px;margin-top:4px}
#shares{display:flex;gap:2px;height:6px;border-radius:3px;overflow:hidden;background:var(--grid);margin:5px 0}
.rank{grid-template-columns:minmax(0,1fr) 88px 60px}
.rank span:first-child{text-align:left}
.rank b{text-align:left;font-weight:500}
#ranking .rank{height:21px}
#issues{margin:7px 0;padding:6px 9px;display:flex;align-items:center;gap:7px;border-radius:7px;background:color-mix(in srgb,var(--tone) 10%,transparent);color:var(--tone);font-size:13px}
#issues small{margin-left:auto;color:var(--dim);font-size:12px}
#summary #issues .icon,#summary .alert .icon{color:var(--tone)}
.alert{position:relative;width:100%;gap:6px;text-align:left;min-height:35px;font-size:13px}
.alert:not(:last-child):after{content:"";position:absolute;left:8px;top:calc(50% + 10px);height:calc(100% - 20px);border-left:1px solid var(--grid)}
.alert b{color:var(--tone);font-weight:500}
.alert time{font-size:12px}
.row-space{position:relative;overflow-anchor:none;overflow:clip}
.row-layer{position:absolute;inset:0 0 auto}
/* 两个独立视口使用相同的时间窗。窄屏纵向排列，避免压缩设备名和时间格。 */
#tracePair .trace-panel+section{border-left:1px solid var(--grid)}
#tracePair .expand-trace{margin-left:auto;color:var(--cyan)}
#summary #tracePair .trace-count{background:color-mix(in srgb,var(--tone) 12%,transparent);color:var(--tone)}
#tracePair .trace-row{grid-template-columns:22% minmax(0,1fr) 82px;gap:6px}
#tracePair .trace-track{gap:1px}
#tracePair .trace-name small{min-width:16px}
#tracePair .trace-name{gap:4px}
#tracePair{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));min-height:0}
.trace-panel{display:flex;flex-direction:column;min-height:0;padding:0 16px;border-top:1px solid var(--grid);font-size:12px}
.trace-tools,#filters,#ranges,.trace-name,.trace-track,.trace-legend,.trace-ticks{display:flex;align-items:center}
.trace-tools{gap:9px;padding:5px 0;flex-wrap:wrap}
#summary .trace-count{background:var(--tile);padding:1px 5px;border-radius:5px;color:var(--cyan)}
.trace-panel small{font-size:12px}
#ranges{margin-left:auto}
#ranges,#filters{border:1px solid var(--grid);border-radius:8px;padding:2px}
.trace-panel button{font-size:12px;gap:4px;padding:3px 7px;white-space:nowrap}
#timeline button[aria-pressed=true],.expand-trace{background:color-mix(in srgb,var(--cyan) 14%,transparent);color:var(--cyan)}
#traceSearch{background:var(--bg);border:1px solid var(--grid);color:var(--text);border-radius:6px;font:inherit;padding:5px;width:130px}
.trace-legend{gap:15px;flex-wrap:wrap;padding:6px 0 9px;color:var(--dim);border-bottom:1px solid var(--grid)}
#bucketSize{margin-left:auto}
.trace-body{position:relative;flex:1;min-height:0;container-type:size;display:grid;grid-template-columns:minmax(0,1fr);align-items:center}
.trace-rows{--row:21px;min-width:0}
.expanded .trace-rows{--row:27px}
@supports(height:round(down,100cqh,21px)){
    .trace-body .trace-rows{height:round(down,100cqh,var(--row))}
}
.trace-empty{position:absolute;inset:0;display:grid;place-content:center;color:var(--dim)}
.trace-rows{height:100%;overflow:auto;scrollbar-gutter:stable}
.trace-row{display:grid;grid-template-columns:19% minmax(0,1fr) 116px;gap:12px;align-items:center;height:21px}
.expanded .trace-row{height:27px;grid-template-columns:19% minmax(0,1fr) 12% 116px;font-size:13px}
.trace-name{gap:6px;min-width:0}
.trace-name small{min-width:23px}
#summary .trace-name .icon{width:15px;height:15px}
.trace-row[data-index]:hover,.expanded .trace-row[data-index]:nth-child(even){background:var(--tile)}
.trace-state{color:var(--tone);text-align:center}
.trace-value{color:var(--tone);white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.trace-track{gap:min(2px,.28cqw);height:100%}
.trace-track i{flex:1;min-width:0;height:49%;border-radius:2px}
.trace-track i:hover{outline:1px solid var(--text)}
.trace-ticks{justify-content:space-between}
.trace-panel .trace-axis{font-size:11px;white-space:nowrap;overflow:hidden;scrollbar-gutter:stable}
@container summary (max-width:900px){
    #summaryStats section{padding-inline:8px}
    .trace-tools{gap:4px}
    .trace-panel button{padding-inline:4px}
    #summary #rankTitle,#summary section h2{font-size:14px}
    #tracePair .trace-panel{padding-inline:8px}
    #tracePair .trace-tools>small{display:none}
    #tracePair .trace-name small{display:none}
    #timeline .trace-tools{gap:3px}
    .band{grid-template-columns:84px 1fr auto 45px;gap:3px}
    .trace-track{gap:1px}
}
@container summary (max-width:740px){
    #summaryStats{grid-template-columns:1fr;grid-template-rows:repeat(3,240px);overflow:auto}
    #summaryStats section+section{border-top:1px solid var(--grid);border-left:none}
    #summary section h2{font-size:13px}
    .trace-panel{padding-inline:8px}
    .trace-tools{gap:4px}
    .trace-legend{gap:6px}
    #tracePair{grid-template-columns:1fr;grid-template-rows:repeat(2,minmax(120px,1fr));overflow:auto}
    #tracePair .trace-panel+section{border-left:0}
    #tracePair .trace-tools>small{display:inline}
    #timeline .trace-tools{justify-content:flex-end}
    #timeline #traceSearch{width:100px}
    .trace-track{gap:1px}
    .trace-name small,#summary .trace-name .icon,.trace-ticks span:not(:first-child):not(:last-child){display:none}
    #tracePair .trace-ticks span:not(:first-child):not(:last-child){display:inline}
    .trace-row,.expanded .trace-row{font-size:11px;gap:4px;grid-template-columns:24% 1fr 90px}
    .expanded .trace-row{grid-template-columns:21% 1fr 17% 90px}
    #summary .trace-panel .trace-axis{font-size:10px;white-space:normal}
    #summary .trace-panel button{font-size:11px}
    #summary #timeline h2{margin-right:auto}
    #summary .health-rings b{font-size:16px}
}
/* 底部两表高度一致，表头固定，独立滚动。左侧多两项采集指标，分配更宽的空间。 */
#status{display:grid;grid-template-columns:1.19fr 1fr;gap:18px;min-height:0;min-width:0}
#status h2{min-height:46px;padding:0 16px;font-size:17px}
h2>.icon{color:var(--cyan);width:20px;height:20px}
#targetTable h2>.icon{color:var(--plot-b)}
#status small{background:var(--tile);font-weight:600;border-radius:6px;padding:2px 8px}
#status .scroll{position:relative;flex:1}
#status .empty{height:calc(100% - 32px);min-height:40px}
table{color:var(--text);width:100%;border-collapse:collapse;table-layout:fixed;text-align:left;font-size:15px}
#collectorTable table{min-width:785px}
#targetTable table{min-width:650px}
td,th{display:table-cell;padding:0 5px;height:36px;border-bottom:1px solid var(--grid)}
th{position:sticky;top:0;background:var(--tile);z-index:1;color:var(--dim);font-weight:400;font-size:13px;height:32px}
th .icon{width:15px;height:15px;margin-right:4px;vertical-align:-3px}
td:first-child,th:first-child{padding-left:17px}
td:first-child,td button{color:var(--cyan);font-weight:600}
td:last-child{color:var(--dim)}
td button{max-width:100%;padding:3px 0}
tr[data-device]{cursor:pointer}
tr[data-device]:hover,.selected{background:color-mix(in srgb,var(--cyan) 9%,transparent)}
.selected{box-shadow:inset 3px 0 var(--cyan)}
.related{background:color-mix(in srgb,var(--plot-b) 8%,transparent)}
.related td:first-child{color:var(--plot-b)}
.compact #status{grid-template-columns:minmax(0,1fr);grid-template-rows:repeat(2,210px);gap:12px}
.english h2 small{font-size:13px}
.compact.english:not(.narrow) header code{display:none}
.compact header{position:sticky;top:0;z-index:3;background:var(--bg)}
.compact main{flex:none;grid-template-columns:minmax(0,1fr);grid-template-rows:auto 460px auto auto;gap:12px;padding:12px}
.compact .metrics{grid-template-columns:repeat(3,minmax(0,1fr));grid-auto-rows:84px;gap:10px}
.compact aside{grid-template-columns:1fr 1fr;grid-template-rows:230px;gap:12px}
.compact .tile{padding:0 14px}
.compact .tile b{font-size:23px}
.narrow main{grid-template-rows:auto 350px auto auto}
.narrow main:has(#summary:not([hidden]):not(.expanded)){grid-template-rows:auto 540px auto auto}
.narrow #summary:not(.expanded){grid-template-rows:50px minmax(240px,1fr) 244px}
.narrow header{gap:8px;padding:0 12px;height:55px}
.narrow strong{font-size:17px}.narrow.english header time{display:none}.narrow nav{margin-left:auto}
.narrow code,.narrow .live-label,.narrow header>.logo{display:none}
.narrow header time{margin-left:auto;max-width:92px;white-space:normal;font-size:13px;letter-spacing:0}
.narrow .metrics{grid-template-columns:repeat(2,1fr)}
.narrow aside{grid-template-columns:1fr;grid-template-rows:repeat(2,215px)}
.narrow h2{padding:0 12px;gap:6px;font-size:16px}
.narrow h2 b{font-size:16px}
.narrow #map>svg{min-width:0}
.narrow #topology>h2{flex-wrap:wrap;min-height:52px;padding-block:6px}
.narrow #topology>h2:has(#deviceCoverage:not([hidden])){grid-template-columns:minmax(0,1fr) auto}
.narrow #deviceCoverage{grid-area:2/1/3/-1;justify-self:center}
.narrow #topology>h2 button{padding:4px;font-size:14px}
.narrow #notice{margin:6px 10px 10px;padding:6px;font-size:14px}
.narrow .tile{padding:0 10px}
`;
// 图标以 32×32 为基准。面板与图谱使用同一套轮廓，不依赖宿主的图标库或网络字体。
const icons = {
    search: 'M23 14a10 10 0 1 0-20 0 10 10 0 1 0 20 0M21 21l8 8',
    expand: 'M4 11V4h7M21 4h7v7M4 21v7h7M21 28h7v-7',
    device: 'M5 4h22v17H5zM16 21v6M10 27h12',
    power: 'M16 3v12M9 7a12 12 0 1 0 14 0',
    clock: 'M16 3a13 13 0 1 0 .01 0M16 9v8l5 3',
    history: 'M4 14a12 12 0 1 1 2 9M4 6v8h8M16 10v7l5 3',
    topology: 'M11 3h10v8H11zM16 11v6M7 22v-5h18v5M2 22h10v7H2zM20 22h10v7H20z',
    overview: 'M4 4h9v13H4zM19 4h9v7h-9zM4 23h9v5H4zM19 17h9v11h-9z',
    trend: 'M4 4v24h24M8 20l7-8 5 4 8-10M21 6h7v7',
    mean: 'M3 16h26M7 22v5M16 21v6M25 21v6M7 11V8M16 11V4',
    high: 'M5 5h22M16 28V10M8 18l8-8 8 8',
    low: 'M5 27h22M16 4v18M8 14l8 8 8-8',
    peak: 'M2 26l8-13 4 6 7-14 9 21H2M17 13l4 2 4-2',
    bell: 'M5 23H27L24 19V13A8 8 0 0 0 8 13V19ZM13 27Q16 31 19 27M16 3V5',
    chip: 'M7 7H25V25H7ZM12 12H20V20H12ZM12 3V7M20 3V7M12 25V29M20 25V29M3 12H7M3 20H7M25 12H29M25 20H29',
    send: 'M4 6H17Q23 6 23 12V14M18 9L23 14L28 9M28 26H15Q9 26 9 20V18M4 23L9 18L14 23',
    link: 'M12 20L20 12M9 16L6 19A5 5 0 0 0 13 26L18 21M22 16L26 12A5 5 0 0 0 19 5L14 10',
    layers: 'M2 10l14-7 14 7-14 7zM8 13l-6 3 14 7 14-7-6-3M8 20l-6 3 14 7 14-7-6-3',
    wave: 'M1 17h7l4-12 6 22 4-14 2 4h7',
    check: 'M16 2a14 14 0 1 0 .01 0M9 16l5 5 10-11',
    arrow: 'M29 16H3l9-9M3 16l9 9',
    max: 'M6 6h20v20H6z',
    restore: 'M5 11h16v16H5zM11 11V5h16v16h-6',
    close: 'M6 6l20 20M26 6 6 26'
};
const icon = (name) => `<svg class="icon" viewBox="0 0 32 32" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="2.3"
    stroke-linecap="round" stroke-linejoin="round"><path d="${icons[name]}"/></svg>`;
const colors = ['var(--green)', 'var(--cyan)', 'var(--yellow)', 'var(--red)', 'var(--dim)'];
// 状态下标依次为正常、离线、告警和故障；表格、卡片和环图共用颜色映射。
const stateColors = [colors[0], colors[4], colors[2], colors[3]];
const latencyLimitMs = 1000;
const dash = '—';
// 高频刷新复用数字格式器，避免每行重复创建区域性格式对象。
const formatter = new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 });
const num = (value) => (value == null ? dash : formatter.format(value));
const pct = (n) => (n == null ? dash : n.toFixed(1) + '%');
const rateValue = (n) => n == null ? dash : num(n < 10 ? n : Math.round(n));
const rate = (n) => n == null ? dash : rateValue(n) + ' msg/s';
const hz = (n) => (n ? n + ' Hz' : dash);
const pad = (n) => String(n).padStart(2, '0');
// 告警耗时和设备在线时长复用同一种跨天格式。
function duration(seconds, t) {
    return (seconds >= 86400 ? Math.floor(seconds / 86400) + t.days + ' ' : '') +
        [Math.floor(seconds / 3600) % 24, Math.floor(seconds / 60) % 60, seconds % 60].map(pad).join(':');
}

function clock(ms, date = false) {
    if (!ms) return dash;
    const d = new Date(ms);
    const prefix = date ? `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ` : '';
    return prefix + [d.getHours(), d.getMinutes(), d.getSeconds()].map(pad).join(':');
}

// 所有动态字符串在插入 HTML、SVG 文字和属性前转义。事件使用本地数组索引，不拼接选择器。
function escape(value) {
    return String(value)
        .replaceAll('&', '&amp;')
        .replaceAll('<', '&lt;')
        .replaceAll('>', '&gt;')
        .replaceAll('"', '&quot;')
        .replaceAll("'", '&#39;');
}

// 列配置同时驱动表头和数据单元格，采集、转发只共享有相同含义的字段。
const collectorColumns = { name: 14, status: 14, points: 11, frequency: 12, quality: 11, target: 12, uptime: 12, updated: 14 };
const forwarderColumns = { name: 17, status: 15, collector: 22, rate: 15, uptime: 14, updated: 17 };

// 按字段复用面板图标，保证两张表的同一指标在中英文界面中使用相同图形。
const columnIcons = {
    name: 'device', status: 'power', points: 'layers', frequency: 'wave', quality: 'check',
    target: 'send', collector: 'chip', rate: 'trend', uptime: 'clock', updated: 'history'
};

// 详情标题与单链路共用点位仪表；不同位置仅由样式调整排列和尺寸。
function coverageMeter(t) {
    return `<svg viewBox="-28 -28 56 56" fill="none" stroke-width="4" aria-hidden="true">
        <circle r="25" stroke="var(--grid)"/>
        <circle class="portion" r="25" pathLength="100" transform="rotate(-90)" stroke="currentColor"/>
        <circle r="10" stroke="currentColor" stroke-width="1.6"/>
        <path class="quality-mark" stroke="currentColor" stroke-linecap="round" stroke-width="2"/>
    </svg><span>${t.valid}<span class="valid"></span></span>
    <span class="segments" aria-hidden="true"></span>`;
}

function statusTable(t, source) {
    const key = source ? 'collector' : 'target';
    const columns = source ? collectorColumns : forwarderColumns;
    const headers = Object.entries(columns).map(([name, width]) =>
        `<th scope="col" style="width:${width}%">${icon(columnIcons[name])}${t[name]}</th>`).join('');
    return `<section class="panel" id="${key}Table">
        <h2>${icon(source ? 'chip' : 'send')}${t[key]}<small></small></h2>
        <div class="scroll"><table aria-label="${t[key]}"><thead><tr>${headers}</tr></thead><tbody></tbody></table>
        <div class="empty" hidden>${source ? t.noDevices : t.empty}</div></div>
    </section>`;
}

// 以字段绑定标题、图标和装饰，避免调整顺序时错配。线框图仅作标识，圆环按实测比例更新。
function metricCards(t) {
    const cards = [
        ['collector', 'chip', 'cyan', 'M4 27h14V12H4zM25 27h14V4H25zM46 27h14V16H46z'],
        ['target', 'send', 'plot-b', 'M2 16h58M39 6l10 10-10 10M50 6l10 10-10 10'],
        ['total', 'layers', 'plot-d', 'M5 6h55M5 16h55M5 26h55'],
        ['frequency', 'wave', 'cyan', 'M2 17h12l7-13 9 25 8-18 5 6h19'],
        ['average', 'check', 'dim'],
        ['onlineRate', 'link', 'dim']
    ];
    return cards.map(([key, symbol, tone, path]) => {
        const graphic = path
            ? `<svg class="tile-art" viewBox="0 0 66 32" fill="none" stroke="currentColor" stroke-linecap="round"
                stroke-linejoin="round" aria-hidden="true" ${key === 'total' ? 'stroke-width="5" stroke-dasharray="1 9"' : 'stroke-width="2.3"'}>
                <path d="${path}"/></svg>`
            : `<div class="metric-ring" aria-hidden="true">${icon(symbol)}</div>`;
        return `<div class="tile${path ? '' : ' gauge'}" style="--tone:var(--${tone})">
            <span>${icon(symbol)}${t[key]}</span><b id="${key}"></b>${graphic}</div>`;
    }).join('');
}

// 坐标容器只创建一次，实时刷新时保留键盘焦点、锁定状态和呼吸动画。
function trendCard(key, label, t) {
    const quality = key === 'quality';
    return `<section class="panel trend" id="${key}Trend">
        <h2 title="${t.recent} ${trendMinutes} ${t.minutes} · ${t.cursorHint}">${icon(quality ? 'check' : 'trend')}${label}<b><span></span><small></small></b></h2>
        <div class="trend-readout"></div>
        <div class="chart" tabindex="0" aria-label="${label} · ${t.cursorHint}">
            <svg viewBox="0 0 450 122" aria-hidden="true">
                <defs><linearGradient id="${key}Area" x2="0" y2="1">
                    <stop stop-color="var(--tone)" stop-opacity=".3"/><stop offset="1" stop-color="var(--tone)" stop-opacity=".015"/>
                </linearGradient></defs>
                <g class="plot"></g>
                <g class="latest"><circle class="halo" r="7"/><circle class="marker" r="3.5"/></g>
                <g class="cursor" visibility="hidden"><path d="M0 4V98" stroke="var(--dim)" stroke-dasharray="4 3"/>
                    <circle class="marker focus-point" r="4"/></g>
            </svg>
            <div class="empty" hidden>${t.noData}</div>
        </div>
        <footer>
            <span>${icon('mean')}${t.mean}<b></b></span>
            <span>${icon(quality ? 'high' : 'low')}${quality ? t.high : t.low}<b></b></span>
            <button>${icon(quality ? 'low' : 'peak')}${quality ? t.low : t.peak}<b></b><time></time></button>
        </footer>
    </section>`;
}

// 初始化静态面板和表头，后续刷新只更新动态区域。
function layout(t) {
    // 默认保留完整的链路画布，分布、排行与告警历史按需在原位展开。
    return `<style>${styles}</style><div id="screen">
        <header><img class="logo" alt=""/><strong>${t.title}</strong><code>SNET / DAQ</code>
            <span class="live-label">${t.realtime}</span><time></time>
            <nav><button id="maximize"></button><button id="close" title="${t.close}" aria-label="${t.close}">${icon('close')}</button></nav>
        </header>
        <main><section class="metrics" aria-label="${t.overview}">${metricCards(t)}</section>
        <section class="panel" id="topology">
            <h2>${icon('topology')}<span class="clip" id="caption"></span>
                <small id="deviceCoverage" class="coverage" hidden>${coverageMeter(t)}</small>
                <button id="back" hidden>${icon('arrow')}${t.back}</button>
                <button id="overview" aria-controls="summary" aria-expanded="false">${icon('overview')}${t.overview}</button></h2>
            <div id="map"></div>
            <button id="notice" aria-controls="summary" aria-expanded="false"></button>
            <div id="summary" hidden>
                <h2>${icon('overview')}${t.overview}<button id="collapseTrace" hidden>${icon('arrow')}${t.returnSummary}</button>
                    <button id="dismiss">${icon('arrow')}${t.topology}</button></h2>
                <div id="summaryStats">
                    <section><h2>${icon('overview')}${t.health}</h2><div id="health">${healthPanel(t)}</div></section>
                    <section><h2 title="${t.bandHint}">${icon('layers')}${t.distribution}<small></small></h2>
                        <div id="distribution"></div>
                        <h2 id="rankTitle" title="${t.rateHint}">${icon('wave')}${t.rank}<small></small></h2>
                        <div id="shares"></div><div class="rank"><span>${t.target}</span><span>msg/s</span><span>${t.share}</span></div>
                        <div id="noTargets" hidden>${t.empty}</div><div id="ranking" class="scroll" tabindex="0"></div>
                    </section>
                    <section><h2>${icon('bell')}${t.events}<small id="eventCount"></small></h2>
                        <div id="issues"></div><div id="alerts" class="scroll"></div></section>
                </div>
                <div id="tracePair">${timelinePanel(t,true)}${timelinePanel(t,false)}</div>
                ${timelinePanel(t)}
            </div>
        </section>
        <aside>${trendCard('quality', t.quality, t)}${trendCard('rate', t.rateTrend, t)}</aside>
        <div id="status">${statusTable(t, true)}${statusTable(t, false)}</div>
        </main></div>`;
}

// 速率和趋势沿用同一断段阈值。长时间缺帧后先观测当前计数，不把空档内的发送量挤进恢复后的第一秒。
const graphGapMs = 5000;

// 每个窗口单独保存计数对应的时刻。宿主采样时钟和旧协议的浏览器接收时钟原点不同，切换时不能相减。
// 只传入已通过结构校验的帧。传输被拒、重同步、跳号或时间异常时保留告警历史，单独中断速率比较。
function createRateClock() {
    let previous, host, sequence;
    return frame => {
        const supplied = frame && frame.sampledMs !== undefined;
        const time = frame ? (supplied ? frame.sampledMs : performance.now()) : null;
        const valid = Number.isFinite(time) && time >= 0;
        const consecutive = sequence == null || frame?.sequence === sequence + 1;
        const gap = valid && previous != null && supplied === host && consecutive && !frame.reset ? time - previous : 0;
        previous = valid ? time : null;
        host = supplied;
        sequence = frame?.sequence;
        return gap > 0 && gap <= graphGapMs ? gap / 1000 : 0;
    };
}

// 每条分支独立计算成功发送速率。多台采集设备共用同一个配置时，总览只创建一个目标节点，汇总其所有来源。
function sample(devices, previous, elapsed, now, t) {
    const targets = new Map();
    const alarms = new Map();
    // 只检查上帧仍告警的对象。缺少样本、停机、删除和暂停都不能作为恢复依据。
    const recovered = new Set();
    // 告警按角色和原始标识定位；共享目标的分支告警仍保留来源和目标的完整名称。
    const alarm = (key, name, message, severity = 3, time = now, trace = 's:' + key.slice(key.indexOf(':') + 1)) =>
        alarms.set(key, { name, message, severity, now: time, trace });
    // 与托盘共用已采样点位口径，避免点位数相差很大的设备按台数平均后掩盖异常。
    let sampled = 0, valid = 0;
    for (const d of devices) {
        d.quality = !d.running || d.valid == null || !d.sampled ? null : (100 * d.valid) / d.sampled;
        if (d.quality != null) {
            sampled += d.sampled;
            valid += d.valid;
        }
        // 插件错误与点位质量是两条独立信号。重连优先显示，但不篡改上次采样的质量。
        const failed = d.running && d.pluginFailed;
        const bad = d.running && d.quality != null && d.quality < 100;
        if (!d.running) {
            d.state = 1;
            d.status = t.stopped;
        } else if (failed || d.quality === 0) {
            d.state = 3;
            d.status = failed ? (d.reconnecting ? t.reconnecting : t.pluginError) : t.fault;
        } else if (d.blocked || bad) {
            d.state = 2;
            d.status = d.blocked ? t.paused : t.warning;
        } else {
            // 空点表允许仅运行通信通道；已配置点位但尚无样本的设备仍显示未采集。
            d.state = d.sampled || d.points === 0 ? 0 : 1;
            d.status = d.state === 0 ? t.running : t.unknown;
        }
        if (failed) {
            d.failureTime = d.lastIncident || previous.get(d.id)?.failureTime || now;
            alarm('plugin:' + d.id, d.name, d.status, 3, d.failureTime);
        }
        if (d.running && d.blocked) alarm('blocked:' + d.id, d.name, t.paused, 2);
        if (bad) alarm('bad:' + d.id, d.name, t.bad, d.quality === 0 ? 3 : 2);
        const last = previous.get(d.id);
        if (d.running && last?.running) {
            if (last.pluginFailed && !failed) recovered.add('plugin:' + d.id);
            if (last.blocked && !d.blocked && !failed) recovered.add('blocked:' + d.id);
            if (last.quality != null && last.quality < 100 && d.quality === 100) recovered.add('bad:' + d.id);
        }
        // 同一个转发插件可供多个采集端使用，详情只累计当前来源的分支增量。
        let sourceRate = null;
        d.branches = new Map();
        for (const edge of d.targets) {
            d.branches.set(edge.id, edge);
            // 同一配置标识可能已在两帧之间换过实例，即使计数更高也必须重建基线。
            const prior = last?.branches.get(edge.id);
            const old = prior?.session === edge.session ? prior : null;
            edge.rate =
                !d.running || failed || d.blocked
                    ? 0
                    : old && last.running && !last.pluginFailed && !last.blocked && edge.success != null &&
                      old.success != null && edge.sent >= old.sent && elapsed > 0
                      ? (edge.sent - old.sent) / elapsed
                      : null;
            // 只有单目标采集端使用微趋势。按来源和目标继承最近 16 帧，避免混入共享转发端的总速率。
            // 断连、计数器重置或时钟回拨后重新建立基线，不跨空档连线。
            if (d.targets.length === 1 && edge.success && edge.rate != null && d.running && !failed && !d.blocked) {
                const recent = old?.recent ?? [];
                const gap = recent.length ? now - recent.at(-1)[0] : 0;
                edge.recent = gap > 0 && gap <= graphGapMs ? recent.slice(-15) : [];
                edge.recent.push([now, edge.rate]);
            }
            edge.live = d.running && !failed && !d.blocked && edge.success === true && d.valid > 0;
            edge.state = !d.running ? 1 : d.blocked ? 2 : failed || edge.success == null ? 1 : edge.success ? 0 : 3;
            edge.status = !d.running ? t.stopped : d.blocked ? t.paused :
                failed || edge.success == null ? t.waiting : edge.success ? t.connected : t.failed;
            let target = targets.get(edge.id);
            if (!target) {
                target = {
                    id: edge.id,
                    name: edge.name,
                    plugin: edge.plugin,
                    edges: [],
                    updated: 0,
                    rate: null,
                    since: 0
                };
                targets.set(edge.id, target);
            }
            edge.sourceName = d.name;
            target.edges.push(edge);
            if (edge.rate != null) {
                target.rate = (target.rate ?? 0) + edge.rate;
                sourceRate = (sourceRate ?? 0) + edge.rate;
            }
            target.updated = Math.max(target.updated, edge.updated);
            if (edge.state === 0 && edge.since && (!target.since || edge.since < target.since)) target.since = edge.since;
            if (edge.state === 0 && old?.state === 3)
                recovered.add('failed:' + JSON.stringify([d.id, edge.id]));
            if (edge.state === 0 && old?.delay >= latencyLimitMs && edge.delay < latencyLimitMs)
                recovered.add('slow:' + edge.id);
            if (edge.state === 3)
                alarm('failed:' + JSON.stringify([d.id, edge.id]), d.name + ' → ' + edge.name, t.failed, 3, now, 't:' + edge.id);
            // 按插件调用完成耗时判断高延迟，阈值为一秒，不把消息间隔误当作网络时延。
            if (edge.state === 0 && edge.delay >= latencyLimitMs) alarm('slow:' + edge.id, edge.name, t.slow, 3, now, 't:' + edge.id);
        }
        // 按设备标识延续历史。仅保存数值，不持有旧快照；移除设备时随快照释放。
        d.trend = last?.trend ?? [];
        appendTrend(d.trend, now, d.quality, sourceRate);
    }
    for (const target of targets.values()) {
        // 与托盘按同一优先级合并。单个来源路径冲突不会暂停其他正常转发来源，发送失败优先提示。
        const chosen =
            target.edges.find((e) => e.state === 3) ??
            target.edges.find((e) => e.state === 0) ??
            target.edges.find((e) => e.state === 2) ??
            target.edges.find((e) => e.status === t.waiting) ??
            target.edges[0];
        target.state = chosen.state;
        target.status = chosen.status;
        target.uptime = target.since ? Math.max(0, Math.floor((now - target.since) / 1000)) : 0;
    }
    const average = sampled ? (100 * valid) / sampled : null;
    return { devices, targets: [...targets.values()], alarms, recovered, average, now };
}

// 两张趋势图固定使用最近三分钟。设备时间线单独保留半小时，不受趋势窗口影响。
const trendMinutes = 3;

// 全局和单设备共用同一滚动窗口。相同时间戳覆盖末帧，缺测保留为空，实测零值参与统计。
function appendTrend(list, now, average, total) {
    if (list.at(-1)?.now === now) list.pop();
    list.push({ now, average, total });
    while (list.length > 1801 || now - list[0].now > trendMinutes * 60000) list.shift();
}

// 吞吐波动使用相邻两个五秒窗口。
// 每秒只判断一次，低流量、刚启动和停机时不以正常的零值触发波动告警。
function record(history, snapshot) {
    const { now, targets, alarms, recovered, average } = snapshot;
    const targetIds = new Set();
    let total = null;
    for (const target of targets) {
        const available = target.state === 0 && target.rate != null;
        const values = available ? (history.windows.get(target.id) ?? []) : [];
        if (available) values.push([now, target.rate]);
        while (values.length > 16 || (values.length && now - values[0][0] > 10000)) values.shift();
        history.windows.set(target.id, values);
        if (values.length >= 6 && now - values[0][0] >= 8500) {
            const mean = (list) => list.reduce((s, v) => s + v[1], 0) / list.length;
            const before = mean(values.filter((v) => now - v[0] >= 5000));
            const after = mean(values.filter((v) => now - v[0] < 5000));
            // 连续零吞吐会使基准窗口也归零。仅延续已触发的波动，避免误判正常或丢失恢复时间。
            if ((before >= 10 && Math.abs(after - before) >= before * 0.5) ||
                (after === 0 && history.active.has('swing:' + target.id)))
                alarms.set('swing:' + target.id, {
                    name: target.name,
                    trace: 't:' + target.id,
                    message: history.t.swing,
                    severity: 2,
                    now
                });
            else if (after > 0) recovered.add('swing:' + target.id);
        }
        // 成功发送但出现性能告警时保留流光，使用黄色状态灯，不改变连接或采集行为。
        const swing = alarms.has('swing:' + target.id);
        if (target.state === 0 && (alarms.has('slow:' + target.id) || swing)) {
            for (const edge of target.edges) {
                if (edge.state === 0 && (edge.delay >= latencyLimitMs || swing)) {
                    edge.state = 2;
                    edge.status = history.t.warning;
                }
            }
            target.state = 2;
            target.status = history.t.warning;
        }
        targetIds.add(target.id);
        // 共享转发端只计一次。全部缺测时保持空值，实测为零时保留零。
        if (target.rate != null) total = (total ?? 0) + target.rate;
    }
    for (const key of history.windows.keys()) if (!targetIds.has(key)) history.windows.delete(key);
    // 恢复只进入历史，不占用实时告警数。共享目标仍有慢分支时不提前报恢复。
    for (const [key, previous] of history.active) {
        if (alarms.has(key) || !recovered.has(key)) continue;
        // 用恢复的对象命名，避免在绿色记录中继续显示“重连中”或“转发失败”。
        const kind = key.slice(0, key.indexOf(':'));
        const message = kind === 'plugin' ? history.t.plugin : kind === 'bad' ? history.t.quality
            : kind === 'swing' ? history.t.rate : history.t.forwarding;
        history.alerts.unshift({
            name: previous.name, trace: previous.trace, message, severity: 0, now,
            elapsed: Math.max(0, Math.floor((now - previous.started) / 1000))
        });
    }
    for (const [key, event] of alarms) {
        // 持续告警沿用首次发生时间，恢复后立即从实时区移除，但保留历史记录。
        const previous = history.active.get(key);
        const continuing = previous && (!key.startsWith('plugin:') || previous.started === event.now);
        event.started = continuing ? previous.started : event.now;
        if (continuing && previous.message === event.message && previous.severity === event.severity) {
            event.now = previous.now;
            continue;
        }
        history.alerts.unshift(event);
    }
    if (history.alerts.length > 10) history.alerts.length = 10;
    history.active = alarms;
    appendTrend(history.series, now, average, total);
}

// 以绝对采样时间定位，滚动窗口移除旧数据后仍能锁定同一个观测。
function closestSample(rows, time) {
    let lo = 0, hi = rows.length - 1;
    while (lo < hi) {
        const mid = (lo + hi) >> 1;
        if (rows[mid].now < time) lo = mid + 1;
        else hi = mid;
    }
    return lo && time - rows[lo - 1].now <= rows[lo].now - time ? lo - 1 : lo;
}

// 质量取最低点，转发速率取最高点。数值相同时保留首次发生时间；缺测不参与平均。
function trendData(rows, quality, width = 450, height = 122) {
    const values = rows.map(row => quality ? row.average : row.total);
    let low = -1, high = -1, sum = 0, count = 0;
    values.forEach((v, i) => {
        if (v == null) return;
        if (low < 0 || v < values[low]) low = i;
        if (high < 0 || v > values[high]) high = i;
        sum += v;
        count++;
    });
    const min = quality ? Math.min(99, Math.floor(values[low] ?? 99)) : 0;
    const max = quality ? 100 : Math.ceil(Math.max(1, values[high] ?? 1) * 1.1 / 2) * 2;
    const start = rows[0].now, span = rows.at(-1).now - start;
    // 图表视口与 CSS 内容区同尺寸，只改变坐标范围，宽屏和竖屏均保持字形比例。
    const right = width - 26, bottom = height - 26;
    const x = i => 59 + (span ? Math.round((right - 59) * 100 * (rows[i].now - start) / span) / 100 : 0);
    const y = v => 10 + (bottom - 10) * (max - v) / (max - min);
    return { rows, values, x, y, min, max, span, width, right, bottom, mean: count ? sum / count : null,
        extreme: quality ? low : high, other: values[quality ? high : low], format: quality ? pct : rateValue };
}

// 同一横向像素只保留首尾和局部极值，按原时间排序，缩放不丢尖峰。缺测或长时间中断处断开。
function trendPath({ rows, values, x, y, bottom }, emit) {
    let path = '', first = -1, last = -1, begin, low, high, column = -1;
    const flush = () => {
        if (column < 0) return;
        for (const i of [begin, Math.min(low, high), Math.max(low, high), column]) {
            if (i === last) continue;
            path += (first < 0 ? 'M' : 'L') + x(i) + ' ' + y(values[i]).toFixed(2);
            if (first < 0) first = i;
            last = i;
        }
        column = -1;
    };
    const finish = () => {
        flush();
        if (first < 0) return;
        if (first === last) emit(null, x(first), y(values[first]));
        else emit(path, path + `V${bottom}H${x(first)}Z`);
        first = last = -1;
        path = '';
    };
    values.forEach((v, i) => {
        if (v == null || (i && rows[i].now - rows[i - 1].now > graphGapMs)) finish();
        if (v == null) return;
        if (column < 0 || Math.floor(x(i)) !== Math.floor(x(column))) {
            flush();
            begin = low = high = i;
        }
        if (v < values[low]) low = i;
        if (v > values[high]) high = i;
        column = i;
    });
    finish();
}

// 图表每秒刷新，固定坐标轴、极值气泡及连续线段复用现有元素，不重建整棵 SVG 子树。
function setSvg(node, name, value) {
    const text = String(value);
    if (node.getAttribute(name) !== text) node.setAttribute(name, text);
}

function createTrendPlot(plot, key, label) {
    const add = (parent, tag, attributes = {}) => {
        const node = plot.ownerDocument.createElementNS('http://www.w3.org/2000/svg', tag);
        for (const [name, value] of Object.entries(attributes)) node.setAttribute(name, value);
        parent.append(node);
        return node;
    };
    const grid = Array.from({ length: 3 }, () => ({
        line: add(plot, 'path', { stroke: 'var(--grid)', 'stroke-dasharray': '3 4' }),
        value: add(plot, 'text', { x: 52, 'text-anchor': 'end' }),
        time: add(plot, 'text', { x: 59, y: 0, 'text-anchor': 'middle' })
    }));
    const curves = add(plot, 'g');
    const mark = add(plot, 'g');
    const dot = add(mark, 'circle', { r: 4, fill: 'var(--yellow)', stroke: 'var(--panel)' });
    const bubble = add(mark, 'g', { class: 'callout', 'font-size': 13 });
    const bounds = add(bubble, 'rect', { height: 23, rx: 6, fill: 'var(--panel)', stroke: 'var(--grid)' });
    const caption = add(bubble, 'text', { y: 16, 'text-anchor': 'middle', fill: 'var(--yellow)' });

    // 一个连续区间是一对折线和填充，孤立有效样本是圆点。仅当断点数或区间类型变化时增删图元。
    const segments = [];
    let used;
    function emit(path, areaOrX, y) {
        const point = path === null;
        let part = segments[used];
        if (!part) {
            part = { group: add(curves, 'g') };
            segments.push(part);
        }
        used++;
        if (part.point !== point) {
            part.group.replaceChildren();
            part.point = point;
            part.fill = point ? null : add(part.group, 'path', { fill: 'url(#' + key + 'Area)' });
            part.line = point ? add(part.group, 'circle', { r: 3, fill: 'var(--tone)' })
                : add(part.group, 'path', { fill: 'none', stroke: 'var(--tone)', 'stroke-width': 2.2, 'stroke-linejoin': 'round' });
        }
        if (point) {
            setSvg(part.line, 'cx', areaOrX);
            setSvg(part.line, 'cy', y);
        } else {
            setSvg(part.fill, 'd', areaOrX);
            setSvg(part.line, 'd', path);
        }
    }

    return data => {
        const { rows, values, min, max, span, format, x, y, extreme, right, bottom } = data;
        setSvg(plot, 'display', extreme < 0 ? 'none' : 'inline');
        if (extreme < 0) return;
        // 刻度按时间等分，首尾密集采样不影响标签间距。缩放和切换设备时也须更新坐标。
        const ticks = Math.min(3, rows.length, Math.floor(span / 1000) + 1);
        grid.forEach(({ line, value, time }, i) => {
            const v = max - (max - min) * i / 2;
            const text = format(v);
            setSvg(line, 'd', 'M59 ' + y(v) + 'H' + right);
            setSvg(value, 'y', y(v) + 4);
            if (text.length > 6) setSvg(value, 'font-size', Math.min(12, 78 / text.length));
            else if (value.hasAttribute('font-size')) value.removeAttribute('font-size');
            setText(value, text);
            setSvg(time, 'display', i < ticks ? 'inline' : 'none');
            if (i >= ticks) return;
            const f = i / Math.max(1, ticks - 1);
            const stamp = clock(rows[0].now + span * f);
            setSvg(time, 'x', 59 + (right - 59) * f);
            setSvg(time, 'y', bottom + 20);
            setText(time, span < 240000 ? stamp.slice(3) : stamp.slice(0, 5));
        });
        used = 0;
        trendPath(data, emit);
        while (segments.length > used) segments.pop().group.remove();

        const show = values[extreme] !== data.other;
        setSvg(mark, 'display', show ? 'inline' : 'none');
        if (!show) return;
        const px = x(extreme), py = y(values[extreme]);
        const title = label + ' ' + format(values[extreme]);
        const w = Math.max(92, title.length * 8 + 16);
        const left = Math.max(59, Math.min(right - w, px - w / 2));
        setSvg(dot, 'cx', px);
        setSvg(dot, 'cy', py);
        setSvg(bubble, 'transform', 'translate(' + left + ' ' + (py + (py > (bottom + 10) / 2 ? -34 : 10)) + ')');
        setSvg(bounds, 'width', w);
        setSvg(caption, 'x', w / 2);
        setText(caption, title);
    };
}

// 每个图谱独立维护悬浮和锁定状态。指针移动只更新标记与读数，不重绘曲线。
function createTrends(root, t) {
    const cards = ['quality', 'rate'].map(key => {
        const panel = root.getElementById(key + 'Trend');
        const find = selector => panel.querySelector(selector);
        const plot = find('.plot');
        return { key, panel, chart: find('.chart'), plot, latest: find('.latest'),
            render: createTrendPlot(plot, key, key === 'quality' ? t.low : t.peak),
            cursor: find('.cursor'), readout: find('.trend-readout'),
            extreme: find('footer button'), fields: panel.querySelectorAll('footer b') };
    });
    let rows = [];
    let pinned = null, hover = null;

    function pointAt(time) {
        const i = time == null ? -1 : closestSample(rows, time);
        for (const card of cards) {
            const { data, cursor, readout, panel } = card;
            const active = i >= 0 && data.extreme >= 0;
            setSvg(cursor, 'visibility', active ? 'visible' : 'hidden');
            panel.classList.toggle('inspecting', active);
            if (!active) {
                setText(readout, card.key === 'quality' ? t.realtime : trendMinutes + ' ' + t.minutes);
                continue;
            }
            const value = data.values[i];
            setSvg(cursor, 'transform', `translate(${data.x(i)} 0)`);
            const dot = cursor.lastElementChild;
            dot.style.display = value == null ? 'none' : '';
            if (value != null) setSvg(dot, 'cy', data.y(value));
            const text = card.key === 'quality' ? pct(value) : rate(value);
            if (!readout.firstElementChild) readout.innerHTML = icon('clock') + '<time></time><b></b>';
            setText(readout.querySelector('time'), clock(rows[i].now));
            setText(readout.lastElementChild, text);
        }
    }

    function draw() {
        if (!rows.length || document.hidden) return;
        if (pinned != null && (pinned < rows[0].now || pinned > rows.at(-1).now)) pinned = null;
        if (hover != null && (hover < rows[0].now || hover > rows.at(-1).now)) hover = null;
        for (const card of cards) {
            const { key, panel, plot, latest, extreme, fields } = card;
            const quality = key === 'quality';
            const width = card.chart.clientWidth || 450, height = card.chart.clientHeight || 122;
            const data = card.data = trendData(rows, quality, width, height);
            setSvg(plot.ownerSVGElement, 'viewBox', `0 0 ${width} ${height}`);
            setSvg(card.cursor.firstElementChild, 'd', 'M0 4V' + data.bottom);
            const { values, format, x, y } = data;
            const current = values.at(-1);
            setText(panel.querySelector('h2 b span'), format(current));
            setText(panel.querySelector('h2 b small'), quality || current == null ? '' : 'msg/s');
            const empty = panel.querySelector('.empty');
            if (empty.hidden !== (data.extreme >= 0)) empty.hidden = data.extreme >= 0;
            card.render(data);
            const display = current == null ? 'none' : '';
            if (latest.style.display !== display) latest.style.display = display;
            if (current != null) setSvg(latest, 'transform', `translate(${x(rows.length-1)} ${y(current)})`);
            setText(fields[0], format(data.mean));
            setText(fields[1], format(data.other));
            setText(fields[2], format(values[data.extreme]));
            const time = data.extreme < 0 ? '' : clock(rows[data.extreme].now);
            if (extreme.disabled !== !time) extreme.disabled = !time;
            if (extreme.title !== time) extreme.title = time;
            setText(extreme.querySelector('time'), time);
        }
        pointAt(pinned ?? hover);
    }

    function lock(time) {
        pinned = time;
        hover = null;
        pointAt(time);
    }
    for (const card of cards) {
        const { chart, extreme } = card;
        // 将屏幕坐标换算到共用 SVG 视口，不受桌面缩放和窗口最大化影响。
        const timeAt = event => {
            const rect = chart.getBoundingClientRect();
            const fraction = ((event.clientX - rect.left) * card.data.width / rect.width - 59) / (card.data.right - 59);
            return rows[closestSample(rows, rows[0].now + fraction * card.data.span)].now;
        };
        chart.onpointermove = event => {
            if (pinned != null || !rows.length || event.pointerType === 'touch') return;
            const time = timeAt(event);
            if (time === hover) return;
            hover = time;
            pointAt(time);
        };
        chart.onpointerleave = () => {
            hover = null;
            if (pinned == null && rows.length) pointAt(null);
        };
        chart.onclick = event => {
            if (!rows.length) return;
            const time = timeAt(event);
            lock(time === pinned ? null : time);
        };
        chart.onkeydown = event => {
            if (!rows.length || !['ArrowLeft', 'ArrowRight', 'Enter'].includes(event.key)) return;
            event.preventDefault();
            if (event.key === 'Enter') return lock(pinned == null ? hover ?? rows.at(-1).now : null);
            const i = closestSample(rows, pinned ?? hover ?? rows.at(-1).now);
            lock(rows[Math.max(0, Math.min(rows.length-1, i + (event.key === 'ArrowLeft' ? -1 : 1)))].now);
        };
        extreme.onclick = () => {
            if (card.data?.extreme < 0 || !rows.length) return;
            const time = rows[card.data.extreme].now;
            lock(time === pinned ? null : time);
            chart.focus({ preventScroll: true });
        };
    }
    // 第一次 Escape 只解除定位，第二次交由各宿主关闭窗口。
    const onEscape = event => {
        if (event.key === 'Escape' && pinned != null) {
            event.preventDefault();
            event.stopPropagation();
            lock(null);
        }
    };
    root.addEventListener('keydown', onEscape);

    // 窗内最大化、还原及宿主缩放都会改变卡片比例，无须等待下一次采集。
    const resize = new ResizeObserver(draw);
    for (const card of cards) resize.observe(card.chart);
    return {
        // 点击和定时采样共用刷新入口。仅在切换数据源时清除旧游标，缩放和普通刷新保留锁定。
        update(series) {
            if (rows !== series) {
                rows = series;
                pinned = hover = null;
            }
            draw();
        },
        dispose() {
            resize.disconnect();
            root.removeEventListener('keydown', onEscape);
        }
    };
}


// 分档条按全部点位计算，未采集点单列，零点位时不生成无效比例。
function distribution(items, total) {
    return items.map(([name, count, color]) => {
        const share = total ? 100 * count / total : 0;
        return `<div class="band"><label style="--tone:${color}">${escape(name)}</label><i style="--tone:${color};--value:${share}%"></i>
            <b>${num(count)}</b><span>${pct(share)}</span></div>`;
    }).join('');
}

// 环图只初始化一次，刷新时改变弧长，保持过渡连续。图例顺序由外向内。
function healthPanel(t) {
    const tones = [colors[0], colors[1], 'var(--plot-d)'];
    const circles = tones.map((tone,i) => {
        const shape = `cx="60" cy="60" r="${55-11*i}"`;
        return `<circle ${shape}/><circle ${shape} class="arc" pathLength="100" style="--tone:${tone}"/>`;
    });
    return `<div class="health-rings"><svg viewBox="0 0 120 120" aria-hidden="true">${circles.join('')}</svg>
        <div><b></b>${t.onlineRate}</div></div>` +
        [t.excellent,t.onlineDevices,t.channels].map((label,i) =>
            `<div class="measure" style="--tone:${tones[i]}">${label}<b></b></div>`).join('');
}

// 概览可见时才进行排行排序。占比分母包含所有已测速通道，零吞吐与尚未得到基线分开显示。
function createRanking(get, t) {
    let total;
    const tones = [colors[1], 'var(--plot-d)', 'var(--plot-b)', colors[4]];
    const tone = i => tones[Math.min(i, 3)];
    const viewport = virtualRows(get('ranking'), 21, (d,i) => `<div class="rank" style="--tone:${tone(i)}">
        <b class="clip" title="${escape(d.name)}">${escape(d.name)}</b><span>${rateValue(d.rate)}</span>
        <span>${d.rate == null || !total ? dash : pct(100*d.rate/total)}</span></div>`);
    return {
        update(targets, sum) {
            total = sum;
            const ranked = [...targets].sort((a,b) => (b.rate ?? -1) - (a.rate ?? -1));
            setText(get('rankTitle').querySelector('small'), rate(total));
            // 进度条最多展示前三名及其余合计，完整占比由虚拟列表提供。
            const shares = ranked.slice(0,3).map(d => d.rate || 0);
            const rest = total - shares.reduce((a,b) => a+b,0);
            if (rest > 0) shares.push(rest);
            get('shares').innerHTML = shares.map((value,i) => value > 0 ?
                `<i style="flex:${value};background:${tone(i)}"></i>` : '').join('');
            get('noTargets').hidden = targets.length > 0;
            viewport.update(ranked);
        },
        dispose: viewport.dispose
    };
}

// 每个设备只保留半小时的秒级状态与读数。按角色隔离标识，避免同名设备或共用转发端串线。
// 状态码按严重程度排列；同一时间格内优先展示最严重的观测，行末始终显示最新状态。
const historySeconds = 1800;
const traceColors = ['var(--grid)', colors[4], colors[0], colors[1], colors[2], colors[2], colors[2],
    colors[3], colors[3], colors[3], colors[3]];

function traceCode(device, source, alarms) {
    if (device.state === 1) return 1;
    if (device.state === 3) {
        if (!source) return 8;
        if (device.reconnecting) return 10;
        return device.pluginFailed ? 9 : 7;
    }
    if (device.state === 2) {
        if (!source && alarms.has('swing:' + device.id)) return 6;
        if (!source && alarms.has('slow:' + device.id)) return 5;
        return 4;
    }
    return source ? 2 : 3;
}

// 秒槽采用环形覆盖。刷新暂停时清空跨过的槽位，系统时间回拨时整体重置。
function recordTimeline(traces, snapshot) {
    const second = Math.floor(snapshot.now / 1000);
    // 用独立帧标记识别同一毫秒内的设备删除，不保留整份历史快照。
    const frame = Symbol();
    let affected = 0;
    const append = (d, source) => {
        const key = (source ? 's:' : 't:') + d.id;
        let row = traces.get(key);
        if (!row) {
            row = { key, source, states: new Uint8Array(historySeconds), values: new Float64Array(historySeconds) };
            traces.set(key, row);
        }
        if (row.second > second || second - row.second >= historySeconds) row.states.fill(0);
        else if (row.second + 1 < second) {
            const from = (row.second + 1) % historySeconds, to = second % historySeconds;
            if (from > to) row.states.fill(0, from);
            row.states.fill(0, from > to ? 0 : from, to);
        }
        row.frame = frame;
        row.device = d;
        row.code = traceCode(d, source, snapshot.alarms);
        if (row.code >= 4) affected++;
        const index = second % historySeconds;
        // 同秒重复推送不抹掉已经观察到的异常，但行末状态仍取最新帧。
        if (row.second !== second || row.code >= row.states[index]) {
            row.states[index] = row.code;
            row.values[index] = (source ? d.valid : d.rate) ?? NaN;
        }
        row.second = second;
    };
    for (const device of snapshot.devices) append(device, true);
    for (const target of snapshot.targets) append(target, false);
    for (const [key, row] of traces) if (row.frame !== frame) traces.delete(key);
    return affected;
}

// 时间范围固定分为 60 格，分钟数恰好等于每格的秒数。缺测槽没有读数，不用零补齐。
function traceSample(row, start, seconds) {
    let code = 0, at = start;
    for (let s = Math.max(0,start); s < start + seconds; s++) {
        const state = row.states[s % historySeconds];
        if (state >= code) {
            code = state;
            at = s;
        }
    }
    return { code, at, value: code ? row.values[at % historySeconds] : NaN };
}

// 时间线和排行共用虚拟窗口。只在跨行或尺寸变化时重绘可见区，滚动不遍历全部设备。
function virtualRows(box, height, render, onRange) {
    const space = document.createElement('div');
    const layer = document.createElement('div');
    space.className = 'row-space';
    layer.className = 'row-layer';
    space.append(layer);
    box.append(space);
    let items = [], first = -1, pending = 0, previous = '';
    function paint(force = false) {
        if (!box.clientHeight) return;
        const start = Math.max(0, Math.floor((box.scrollTop + 0.5) / height));
        if (!force && first === start) return;
        first = start;
        const end = Math.min(items.length, start + Math.ceil(box.clientHeight / height) + 1);
        const offset = 'translateY(' + start * height + 'px)';
        if (layer.style.transform !== offset) layer.style.transform = offset;
        // 相同的可见内容沿用原节点，让悬浮详情不被每秒一次的宿主刷新打断。
        const markup = items.slice(start, end).map((item, i) => render(item, start + i)).join('');
        if (markup !== previous) {
            layer.innerHTML = markup;
            previous = markup;
        }
        onRange?.(start, Math.min(items.length, start + Math.floor(box.clientHeight / height)), items.length);
    }
    const observer = new ResizeObserver(() => paint(true));
    observer.observe(box);
    box.onscroll = () => {
        if (!pending) pending = requestAnimationFrame(() => {
            pending = 0;
            paint();
        });
    };
    return {
        update(list, rowHeight = height, reset = false) {
            const anchor = reset ? 0 : box.scrollTop / height;
            height = rowHeight;
            items = list;
            const extent = list.length * height + 'px';
            if (space.style.height !== extent) space.style.height = extent;
            if (reset || box.scrollTop !== anchor * height) box.scrollTop = anchor * height;
            paint(true);
        },
        dispose() {
            observer.disconnect();
            cancelAnimationFrame(pending);
            box.onscroll = null;
        }
    };
}

// 静态控件与动态行分离，实时刷新不替换搜索框、筛选按钮和固定时间刻度。
const tracePeriods = [3, 10, 15, 30];
function timelinePanel(t, source) {
    const detail = source === undefined;
    const id = detail ? 'timeline' : source ? 'sourceTrace' : 'targetTrace';
    const title = detail ? '' : source ? t.sourceTimeline : t.targetTimeline;
    const buttons = (labels, group) => labels.map((label, i) =>
        `<button data-${group}="${i}" aria-pressed="${group === 'filter' ? !i : i === 1}">${label}${group === 'filter' ? '<span></span>' : ''}</button>`).join('');
    const controls = detail ? `
        <div id="ranges" role="group" aria-label="${t.period}">${buttons(tracePeriods.map(m => m + ' ' + t.minutes), 'period')}</div>
        <div id="filters" role="group" aria-label="${t.type}">${buttons([t.all,t.abnormal], 'filter')}</div>
        <input id="traceSearch" type="search" autocomplete="off" placeholder="${t.searchName}" aria-label="${t.searchName}">` :
        `<small>${t.recent} 10 ${t.minutes}</small>
        <button class="expand-trace" aria-controls="timeline" aria-label="${t.expand} · ${title}">${icon('expand')}${t.expand}</button>`;
    return `<section id="${id}" class="trace-panel" style="--tone:${source ? colors[0] : colors[1]}">
        <div class="trace-tools">
            <h2>${icon(detail ? 'history' : source ? 'chip' : 'send')}<span class="trace-title">${title}</span><small class="trace-count"></small></h2>
            ${controls}
        </div>
        ${detail ? '<div class="trace-legend"></div>' : ''}
        <div class="trace-body"><div class="trace-rows" tabindex="0" aria-label="${title}"></div><div class="trace-empty" hidden></div></div>
        <div class="trace-row trace-axis"><span class="trace-range"></span><span class="trace-ticks"></span>${detail ? '<span class="trace-state">' + t.status + '</span>' : ''}<span class="trace-unit">${source ? t.valid : t.rate}</span></div>
    </section>`;
}

// 概览始终显示完整的同一时间窗。明细只筛选所属角色，按稳定标识定位同名设备。
function traceSelection(traces, source, query = '', issuesOnly = false, located = null) {
    const rows = [];
    let count = 0, issues = 0;
    for (const row of traces.values()) {
        if (row.source !== source) continue;
        count++;
        if (row.code >= 4) issues++;
        if (located ? row.key === located : (!issuesOnly || row.code >= 4) &&
            (!query || row.device.name.toLowerCase().includes(query))) rows.push(row);
    }
    return { rows, count, issues };
}

// 三个视口仅保存可见行及其索引，直接引用同一份设备历史，切换视图不复制秒级数据。
function createTimeline(get, traces, t, onCollapse, preferences) {
    const summary = get('summary'), search = get('traceSearch'), detail = get('timeline');
    const filters = get('filters'), periods = get('ranges');
    const labels = [t.unobserved, t.offline, t.normalSource, t.normalTarget, t.warning, t.slow, t.swing, t.bad, t.failed, t.pluginError, t.reconnecting];
    let active = null, second = 0, trigger, summaryTop;
    const reading = (source, value) => !Number.isFinite(value) ? dash : source ? num(value) + ' ' + t.pointUnit : rate(value);
    function render(row, index, minutes, expanded, second) {
        const d = row.device;
        const status = row.code === 5 || row.code === 6 ? labels[row.code] : d.status;
        const cells = [];
        for (let i = 0; i < 60; i++) {
            const start = second + 1 - (60 - i) * minutes;
            const { code } = traceSample(row, start, minutes);
            cells.push(`<i data-slot="${i}" style="background:${traceColors[code]}"></i>`);
        }
        const value = row.source ? (d.valid == null ? dash : num(d.valid)) + ' / ' + num(d.points) : rate(d.rate);
        return `<div class="trace-row" data-index="${index}" style="--tone:${traceColors[row.code]}" title="${escape(d.name)} · ${status}">
            <span class="trace-name"><small>${pad(index+1)}</small>${expanded ? icon(row.source ? 'chip' : 'send') : ''}<b class="clip">${escape(d.name)}</b></span>
            <span class="trace-track">${cells.join('')}</span>${expanded ? `<span class="trace-state clip">${status}</span>` : ''}
            <span class="trace-value">${value}</span></div>`;
    }
    // 每个视口独立维护滚动偏移；时间刻度和悬浮读数采用同一帧的采样时间。
    function createView(panel, expanded) {
        const find = name => panel.querySelector('.trace-' + name);
        const rows = find('rows'), ticks = find('ticks'), range = find('range'), empty = find('empty'), count = find('count');
        const height = expanded ? 27 : 21;
        let list = [], minutes = tracePeriods[1], second = 0;
        const viewport = virtualRows(rows, height, (row, index) => render(row, index, minutes, expanded, second),
            (first, last, total) => setText(range, total ? `${t.shown} ${first+1}–${last} / ${total}` : '0'));
        // 悬浮时才格式化时间和历史读数，避免每秒构造数百个重复提示。
        rows.onpointerover = event => {
            const cell = event.target.closest('[data-slot]');
            if (!cell) return;
            const row = list[cell.closest('[data-index]').dataset.index];
            const start = second + 1 - (60 - Number(cell.dataset.slot)) * minutes;
            const { code, at, value } = traceSample(row, start, minutes);
            cell.title = row.device.name + ' · ' + clock(start*1000) + ' – ' + clock((start+minutes)*1000) +
                '\n' + labels[code] + (code ? ' · ' + clock(at*1000) + ' · ' + reading(row.source, value) : '');
        };
        return {
            rows,
            update(data, time, period, message, reset = false) {
                list = data.rows;
                second = time;
                minutes = period;
                setText(count, num(data.count));
                empty.hidden = list.length > 0;
                setText(empty, message);
                const steps = expanded ? (minutes === 3 ? 3 : 5) : 2;
                const times = Array.from({length:steps+1}, (_, i) =>
                    clock((second - (steps-i)*60*minutes/steps)*1000).slice(0, minutes === 3 ? 8 : 5));
                const stamp = times.join(',');
                if (ticks.dataset.stamp !== stamp) {
                    ticks.dataset.stamp = stamp;
                    ticks.innerHTML = times.map(value => '<span>' + value + '</span>').join('');
                }
                viewport.update(list, height, reset);
            },
            // 隐藏时解绑旧帧的行引用，保留滚动占位高度，防止已删除设备的历史常驻。
            release() {
                list.length = 0;
            },
            dispose: viewport.dispose
        };
    }

    const full = createView(detail, true);
    const sides = [true, false].map(source => {
        const panel = get(source ? 'sourceTrace' : 'targetTrace');
        const button = panel.querySelector('.expand-trace');
        const side = { source, view: createView(panel, false), query: '', filter: 0, minutes: tracePeriods[1], top: 0,
            ...preferences?.get(source) };
        button.onclick = () => open(side, button);
        return side;
    });

    // 仅刷新当前可见的列表。告警定位使用一次性筛选，不覆盖手动展开时的查询条件。
    function refresh(reset = false) {
        if (summary.hidden) return;
        if (!active) {
            for (const side of sides)
                side.view.update(traceSelection(traces, side.source), second, tracePeriods[1], t.noData);
            return;
        }
        const { source, filter, minutes, located } = active;
        const query = search.value.trim().toLowerCase();
        const data = traceSelection(traces, source, query, filter, located);
        if (located && data.rows.length && search.value !== data.rows[0].device.name) search.value = data.rows[0].device.name;
        for (const button of filters.children) {
            const index = Number(button.dataset.filter);
            setText(button.firstElementChild, num(index ? data.issues : data.count));
            button.setAttribute('aria-pressed', index === filter);
        }
        full.update(data, second, minutes, located ? t.noLonger : query || filter ? t.noMatch : t.noData, reset);
    }

    // 从哪一栏或哪条告警进入就返回该入口。隐藏拓扑入口，禁止键盘焦点跳到下层。
    function open(side, button) {
        active = side;
        trigger = button;
        summaryTop = summary.scrollTop;
        for (const item of sides) item.view.release();
        summary.classList.add('expanded');
        get('dismiss').hidden = true;
        get('collapseTrace').hidden = false;
        const title = side.source ? t.sourceTimeline : t.targetTimeline;
        setText(detail.querySelector('.trace-title'), title);
        setText(detail.querySelector('.trace-unit'), side.source ? t.valid : t.rate);
        full.rows.setAttribute('aria-label', title);
        search.value = side.query;
        detail.querySelector('.trace-legend').innerHTML = [side.source ? 2 : 3, 4, 7, 1, 0].map(code =>
            `<span style="--tone:${traceColors[code]}">${code === 7 ? t.fault : labels[code]}</span>`).join('') + '<small id="bucketSize"></small>';
        summary.scrollTop = 0;
        setPeriod(side.minutes);
        full.rows.scrollTop = side.top;
        get('collapseTrace').focus({ preventScroll: true });
    }
    function closeDetail() {
        if (!active) return;
        active.top = full.rows.scrollTop;
        full.release();
        active = null;
        summary.classList.remove('expanded');
        get('collapseTrace').hidden = true;
        get('dismiss').hidden = false;
        const origin = trigger;
        trigger = null;
        if (summary.hidden) return;
        onCollapse();
        summary.scrollTop = summaryTop;
        (origin.isConnected ? origin : get('dismiss')).focus({ preventScroll: true });
    }
    function setPeriod(minutes) {
        active.minutes = minutes;
        for (const item of periods.children) item.setAttribute('aria-pressed', tracePeriods[item.dataset.period] === minutes);
        setText(get('bucketSize'), t.perCell + ' ' + minutes + ' ' + t.sec);
        refresh();
    }
    get('collapseTrace').onclick = closeDetail;
    search.oninput = () => {
        active.query = search.value;
        active.located = null;
        refresh(true);
    };
    search.onkeydown = event => {
        if (event.key !== 'Escape') return;
        event.preventDefault();
        event.stopPropagation();
        search.value = '';
        search.oninput();
    };
    filters.onclick = event => {
        const button = event.target.closest('button');
        if (!button) return;
        active.filter = Number(button.dataset.filter);
        if (active.located) active.query = search.value = '';
        active.located = null;
        refresh(true);
    };
    periods.onclick = event => {
        const button = event.target.closest('button');
        if (button) setPeriod(tracePeriods[button.dataset.period]);
    };
    return {
        update(now) {
            second = Math.floor(now / 1000);
            refresh();
        },
        collapse() {
            closeDetail();
            for (const side of sides) side.view.release();
        },
        locate(button) {
            const key = button.dataset.trace;
            open({ source: key.startsWith('s:'), located: key, query: traces.get(key)?.device.name ?? t.noLonger,
                filter: 0, minutes: tracePeriods[1], top: 0 }, button);
        },
        // 词条重新载入时只带回两侧各自的查询条件，不保留旧视图或告警临时定位。
        preferences: () => new Map(sides.map(({ source, query, filter, minutes, top }) =>
            [source, { query, filter, minutes, top }])),
        dispose() {
            full.dispose();
            for (const side of sides) side.view.dispose();
        }
    };
}

// 保留提示栏原有的图标和文本节点，状态相同的采样无需重排。元素销毁后缓存可随之回收。
const alertMarkup = new WeakMap();
function updateAlert(node, tone, markup) {
    if (node.style.getPropertyValue('--tone') !== tone) node.style.setProperty('--tone', tone);
    if (alertMarkup.get(node) === markup) return;
    node.innerHTML = markup;
    alertMarkup.set(node, markup);
}

// 本窗口最近十条告警，持续异常只入列一次，恢复后再次发生才追加。
function showAlerts(box, notice, history, t) {
    // 主视图固定一行，完整记录在运行概览中滚动查看，告警到达时不挤压图谱。
    const events = history.alerts;
    let latest;
    for (const alarm of history.active.values()) {
        if (!latest || alarm.now >= latest.now) latest = alarm;
    }
    updateAlert(notice, latest ? colors[latest.severity] : colors[0], latest
        ? `<b class="clip">${t.alerts} (${history.active.size}) · ${escape(latest.name)} ${latest.message}</b><time>${clock(latest.now)}</time>`
        : icon('check') + t.ok);
    if (!box) return;
    const issues = box.previousElementSibling;
    const count = history.affected;
    updateAlert(issues, count ? colors[2] : colors[0],
        icon(count ? 'bell' : 'check') + (count ? t.issues + ' ' + num(count) : t.healthy) +
        '<small>' + (events.length ? t.locate : t.ok) + '</small>');
    setText(issues.previousElementSibling.querySelector('small'), num(events.length));
    // 持续刷新不替换已有记录按钮，保留滚动位置和键盘焦点。
    if (box.firstEvent === events[0] && box.childElementCount) return;
    box.firstEvent = events[0];
    if (!events.length) {
        box.innerHTML = `<div class="empty">${icon('check')}${t.ok}</div>`;
        return;
    }
    box.innerHTML = events
        .map((event) => {
            const text = escape(event.name) + ' ' + event.message;
            const recovery = event.elapsed == null ? '' : t.recovered + ' ' + duration(event.elapsed, t);
            return `<button class="alert" data-trace="${escape(event.trace)}" style="--tone:${colors[event.severity]}" title="${text} ${recovery}">
            ${icon(event.severity ? 'bell' : 'check')}<b class="clip">${text} ${recovery}</b><time>${clock(event.now)}</time></button>`;
        })
        .join('');
}

// 机架和传输灯共用层间距，避免光点偏离前面板。
const shelfOffsets = [0, -31, -62];

// 每个 SVG 只定义一套硬件图元。引用实例通过 currentColor 继承各自的状态色。
function equipment() {
    // 机箱正面和侧面投影斜率相反。翻折边、密封圈和散热片与外壳处于同一坐标系。
    const rack = shelfOffsets.map(y => `<use href="#blade" y="${y}"/>`).join('');
    const slots = [0, 17, 34].map(x => `<use href="#channel" x="${x}"/>`).join('');
    return `<defs>
        <linearGradient id="alloy" x2=".9" y2=".36">
            <stop stop-color="#6e90af"/><stop offset=".23" stop-color="#d5edff"/>
            <stop offset=".54" stop-color="#7395ba"/><stop offset=".8" stop-color="#385678"/><stop offset="1" stop-color="#94bada"/>
        </linearGradient>
        <linearGradient id="bezel">
            <stop stop-color="#395573"/><stop offset=".06" stop-color="#9dbbd4"/><stop offset=".12" stop-color="#547390"/>
            <stop offset=".8" stop-color="#365371"/><stop offset="1" stop-color="#8eacc7"/>
        </linearGradient>
        <linearGradient id="carbon" x2="0" y2="1">
            <stop stop-color="#2b465f"/><stop offset=".42" stop-color="#10243c"/><stop offset="1" stop-color="#061429"/>
        </linearGradient>
        <linearGradient id="steel" x2=".8" y2=".4">
            <stop stop-color="#10213a"/><stop offset=".75" stop-color="#355371"/><stop offset="1" stop-color="#162c44"/>
        </linearGradient>
        <linearGradient id="sweep" x2="0" y2="1">
            <stop stop-color="#23f4ff" stop-opacity="0"/><stop offset="1" stop-color="#23f4ff" stop-opacity=".44"/>
        </linearGradient>
        <radialGradient id="halo"><stop stop-color="#48caff" stop-opacity=".4"/><stop offset="1" stop-color="#48caff" stop-opacity="0"/></radialGradient>
        <path id="lightGuide" pathLength="100" d="M-132 26L-13 75H13L132 26"/>
        <path id="rim" d="M-132 9L-13 -40H13L132 9V18L13 67H-13L-132 18Z"/>
        <g id="pedestal" stroke-linejoin="round">
            <ellipse cy="19" rx="155" ry="74" fill="url(#halo)"/>
            <use href="#rim" y="12" fill="url(#steel)" stroke="#3c6281" stroke-width="2"/>
            <use href="#rim" y="8" fill="#071526" stroke="currentColor" stroke-width="2.5"/>
            <use href="#rim" y="5" fill="url(#bezel)" stroke="#091b33" stroke-width="2"/>
            <use href="#rim" fill="url(#steel)" stroke="#83abc6" stroke-width="1.5"/>
            <use href="#rim" transform="translate(0 2) scale(.91)" fill="#0b1d32" stroke="currentColor" stroke-opacity=".6"/>
            <path d="M-108 13L0 57L108 13L0 -30Z" stroke="#274d6e" fill="url(#halo)"/>
            <path d="M-126 23l40 16M126 23L86 39M-11 75H11" stroke="currentColor" stroke-width="4"/>
        </g>
        <g id="channel">
            <rect width="16" height="95" rx="2" fill="url(#bezel)" stroke="#031021" stroke-width="1.5"/>
            <rect x="2" y="6" width="12" height="80" rx="2" fill="url(#carbon)"/>
            <path d="M4 13h8M4 17h8" stroke="currentColor" stroke-width="2"/>
            <path d="M6 25v40" stroke="#7094ae" stroke-width="3" stroke-dasharray="2 3"/>
            <path d="M10 25v31" stroke="currentColor" stroke-width="3" stroke-dasharray="2 3"/>
            <path d="M4 71h8v10H4Z" fill="#010b19" stroke="#547695"/>
            <path d="M5 76h6" stroke="#f9b564" stroke-width="3" stroke-dasharray="1 1"/>
        </g>
        <g id="plc" stroke-linejoin="round">
            <use href="#pedestal"/>
            <g transform="matrix(1 .4 0 1 -96 -102)">
                <rect width="114" height="99" rx="3" fill="url(#bezel)" stroke="#8caabf"/>
                <rect x="3" y="3" width="56" height="93" rx="3" fill="url(#carbon)" stroke="#051328"/>
                <path d="M8 11h46" stroke="currentColor" stroke-width="3"/>
                <rect x="8" y="20" width="46" height="38" rx="2" fill="#031526" stroke="#587a93"/>
                <path d="M9 29h44M9 39h44M9 49h44M19 21v36M31 21v36M43 21v36" fill="none" stroke="#163951"/>
                <path d="M10 42H17L21 35L25 47L30 25L35 51L40 38H44L47 42H52" fill="none" stroke="currentColor" stroke-width="2.4"/>
                <path d="M9 66h29" stroke="currentColor" stroke-width="3" stroke-dasharray="5 3"/>
                <path d="M9 75h19v14H9ZM34 75h19v14H34Z" stroke="#527392" fill="#000c19"/>
                <path d="M12 85h13M37 85h13" stroke="#edb87c" stroke-width="4" stroke-dasharray="2 1"/>
                <g transform="translate(61 2)">${slots}</g>
            </g>
            <g transform="matrix(1 -.4 0 1 18 -56.4)">
                <path d="M0 0H78V99H0Z" fill="url(#steel)" stroke="#56718c"/>
                <path d="M5 9h68v79H5Z" fill="url(#carbon)" stroke="#48637f"/>
                <path d="M10 16h58" stroke="currentColor" stroke-width="3"/>
                <path d="M10 51h59" stroke="#020e20" stroke-width="51" stroke-dasharray="4 2"/>
                <path d="M10 49h59" stroke="#50728b" stroke-width="47" stroke-dasharray="1 5"/>
                <path d="M14 83h49" stroke="#7795ae" stroke-width="2" stroke-dasharray="4 3"/>
            </g>
            <g transform="matrix(1 .4 -1 .4 -18 -133.2)">
                <path d="M0 0H114V78H0Z" fill="url(#alloy)" stroke="#d6ecff"/>
                <rect x="6" y="6" width="102" height="66" rx="4" fill="url(#steel)" stroke="#405469"/>
                <path d="M15 25h81M15 49h81" stroke="#061527" stroke-width="18" stroke-dasharray="4 3"/>
                <path d="M15 64h36M59 64h9" stroke="currentColor" stroke-width="3"/>
            </g>
        </g>
        <g id="blade" stroke-linejoin="round">
            <g transform="matrix(1 .4 0 1 -97 -21)">
                <rect width="106" height="24" rx="3" fill="url(#bezel)" stroke="#84a4c2"/>
                <rect x="4" y="3" width="98" height="18" rx="2" fill="url(#carbon)" stroke="#020f22"/>
                <path d="M10 12h47" stroke="#58758e" stroke-width="10" stroke-dasharray="2 2"/>
                <path d="M68 12h26" stroke="currentColor" stroke-width="5" stroke-dasharray="4 3"/>
                <path d="M4 25h99" stroke="currentColor" stroke-width="2.5"/>
            </g>
            <g transform="matrix(1 -.4 0 1 9 21.4)">
                <path d="M0 0H88V24H0Z" fill="url(#steel)" stroke="#58768f"/>
                <path d="M6 12h75" stroke="#061323" stroke-width="11" stroke-dasharray="4 2"/>
                <path d="M3 25h81" stroke="currentColor" stroke-width="2.5"/>
            </g>
            <path d="M-97 -21L-9 -56.2L97 -13.8L9 21.4Z" fill="url(#alloy)" stroke="#bdd5ef"/>
            <path d="M-86 -21L-9 -52L86 -14L9 17Z" fill="url(#carbon)" stroke="#293e59"/>
        </g>
        <g id="rack">
            <use href="#pedestal"/>${rack}
            <ellipse cy="-80" rx="78" ry="31" fill="url(#halo)"/>
            <g fill="none" stroke="currentColor">
                <ellipse cy="-80" rx="47" ry="18" stroke-opacity=".45"/>
                <ellipse cy="-80" rx="32" ry="12" stroke-width="2"/>
                <path d="M-20 -80L0 -88L20 -80L0 -72Z" fill="currentColor" fill-opacity=".36"/>
            </g>
        </g>
    </defs>`;
}
const defs = equipment();

// 将动效与静态模型分开，避免重复实例化 SVG 时共享动画状态或影响卡片的命中范围。
function activity(source) {
    const lights = source
        ? `<g transform="matrix(1 .4 0 1 -96 -102)">
                <g class="scan"><path fill="url(#sweep)" d="M2 0h110v24H2Z"/><path d="M2 24H112" stroke="#acfff9" stroke-width="2"/></g>
            </g>`
        : `<g transform="translate(0 -80)">
                <path d="M-30 0L-45 -44H45L30 0Z" fill="url(#sweep)" opacity=".58"/>
                <g class="hologram">
                    <g transform="translate(0 -42) scale(1 .42)">
                        <circle r="49" fill="none" stroke="currentColor" stroke-width="2" opacity=".45"/>
                        <circle class="orbit" r="43" fill="none" stroke="currentColor" stroke-width="6" stroke-dasharray="56 14 5 60"/>
                    </g>
                    <path d="M0 -59L17 -48V-31L0 -22L-17 -31V-48Z" fill="#0c4062" stroke="#85e5ff" stroke-width="1.6"/>
                    <path d="M-17 -48L0 -38L17 -48L0 -59Z" fill="#80edff"/>
                    <path d="M0 -38L17 -48V-31L0 -22Z" fill="currentColor"/>
                </g>
            </g>
            ${shelfOffsets.map((y, i) => `<g transform="matrix(1 .4 0 1 -92 ${y+6})">
                <path class="packet" style="animation-delay:-${i * 0.45}s" d="M0 0h18" stroke="#e3ffff" stroke-width="3"/>
            </g>`).join('')}`;
    return `<g class="fx"><use class="rail" href="#lightGuide" fill="none" stroke="#d9ffff" stroke-width="2.5" stroke-dasharray="8 42"/>${lights}</g>`;
}

function topologyLayout(sourceCount, targetCount) {
    const width = 1050;
    const large = sourceCount === 1;
    const pair = large && targetCount === 1;
    const height = Math.max(338, Math.max(sourceCount, targetCount) * 84);
    // 左右节点列到中心线等距，按各列数量单独分布。画布过高时由宿主居中滚动。
    const place = (count, i) => height / 2 + (i - (count - 1) / 2) * Math.min(height / count, 116);
    const sourceX = large ? 216 : 202;
    const targetX = width - sourceX;
    return {
        width, height, large, pair, sourceX, targetX,
        sourceY: (i) => place(sourceCount, i),
        targetY: (i) => place(targetCount, i)
    };
}

// 与 stateColors 顺序一致，分别用对勾、横线、感叹号和叉号区分状态，避免仅依赖颜色。
const stateMarks = ['M-5 0l3 3 7-7', 'M-4 0h8', 'M0-5v6M0 5v.1', 'M-4-4l8 8M4-4l-8 8'];

// 组装拓扑时复用两种设备的动效模板，避免逐个机架重复拼接相同路径。
const collectorEffects = activity(true);
const forwarderEffects = activity(false);

// 复用顶部指标的图标路径。两组读数独立限宽，点位数较大时仍保留完整频率。
const compactCollection = `<g class="collection-reading" transform="translate(-24 6)">
    <g fill="none" stroke="var(--cyan)" stroke-width="2.4" stroke-linejoin="round" stroke-linecap="round" transform="scale(.56)">
        <path d="${icons.layers}"/>
        <g transform="translate(146 0)">
            <path d="${icons.wave}"/>
            <path class="wave-trace" pathLength="100" d="${icons.wave}"/>
        </g>
    </g>
    <path d="M76 1v16" stroke="var(--grid)"/>
    <text x="21" y="15"><tspan class="point-number"></tspan><tspan></tspan></text>
    <text x="103" y="15"><tspan class="frequency-number"></tspan><tspan></tspan></text>
</g>`;

// 五根柱形以各自的中心线伸缩。模板只生成一次，采样更新时仅替换读数。
const rateBars = `<g class="rate-bars" aria-hidden="true">
    ${[0, 3, 1, 4, 2].map((phase, i) =>
        `<rect x="${i * 5}" y="-9" width="3" height="18" rx="1.5" style="animation-delay:-${phase * .32}s"/>`).join('')}
</g>`;
const compactRate = `<g transform="translate(-24 15)">${rateBars}</g><text class="rate-reading" x="7" y="22" font-size="15" fill="var(--dim)"><tspan class="rate-number"></tspan><tspan></tspan></text>`;

// 每种机架只生成一次内容模板。命中区域、键盘焦点和可访问名称留在外层，不随滚动销毁。
function machineBody(source, large, t) {
    const model = source ? '#plc' : '#rack';
    const hardware = `<use href="${model}"/>${source ? collectorEffects : forwarderEffects}`;
    const symbol = `<path class="status-symbol" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/>`;
    const heading = `<div xmlns="http://www.w3.org/1999/xhtml" class="node-heading">
        <span class="name clip"></span><span class="node-status">
            <svg width="17" height="17" viewBox="-12 -12 24 24" aria-hidden="true">
                <circle r="10" fill="none" stroke="currentColor" stroke-width="1.6"/>${symbol}</svg>
            <span class="status-label"></span>
        </span>
    </div>`;
    return large
        ? `<g class="hardware" transform="translate(0 7)">${hardware}</g>
            <foreignObject x="-158" y="88" width="316" height="61">
                <div xmlns="http://www.w3.org/1999/xhtml" class="machine-info">
                    ${heading}<div class="machine-role">${icon(source ? 'chip' : 'send')}${source ? t.collector : t.target}</div>
                </div>
            </foreignObject>`
        : `<g class="hardware" transform="translate(-82 ${source ? 10 : 7}) scale(.30)">
                ${hardware}
            </g>
            <foreignObject x="-24" y="-29" width="155" height="28">${heading}</foreignObject>
            ${source ? compactCollection : compactRate}`;
}

// 保留所有设备的原始索引。仅当进入可见区时才为大拓扑实例化机架、状态和动态读数。
function machine(device, x, y, index, source, large, single, body) {
    const clickable = source && !single;
    const role = clickable ? `role="button" tabindex="0" data-device="${index}" aria-label="${escape(device.name)}"` : '';
    const w = large ? 166 : 138, h = large ? 152 : 41;
    return `<g class="${source ? 'source' : 'destination'}${clickable ? ' node' : ''}" transform="translate(${x} ${y})"
        text-anchor="${large ? 'middle' : 'start'}" data-index="${index}" ${role}>
        <title>${escape(device.name)} · ${escape(device.plugin)}</title>
        <rect class="hit" x="${-w}" y="${-h}" width="${2*w}" height="${2*h}" rx="12" fill="transparent"/>
        <g class="machine-body">${body}</g></g>`;
}

// 轨道、光尾和脉冲共用一条路径，弯曲分支也能贴合轨道。每个图谱的标识仅在自身 Shadow DOM 内使用。
function channel(from, to, x, y, end, last, pair, clip) {
    const mid = (x + end) / 2;
    const id = `route-${from}-${to}`;
    const route = `M${x} ${y}C${mid} ${y} ${mid} ${last} ${end} ${last}`;
    // 密集分支仅保留完整路径供视口观察和长度测量，避免为屏外连线创建六层绘图节点。
    const group = `<g class="edge" data-from="${from}" data-to="${to}" fill="none">`;
    if (clip) return `${group}<path d="${route}"/></g>`;
    // 单链路使用横向渐变淡入底座，保留完整的脉冲通路。分支仍用小圆点标记连接位置。
    const port = (px, py) => `<circle cx="${px}" cy="${py}" r="4" fill="var(--panel)" stroke="currentColor" stroke-width="2"/>`;
    return `${group}
        <defs><path id="${id}" d="${route}" pathLength="100"/></defs>
        ${pair ? `<defs>
            <linearGradient id="beam" x1="${x}" x2="${end}" gradientUnits="userSpaceOnUse">
                <stop stop-color="currentColor" stop-opacity=".24"/>
                <stop offset=".12" stop-color="currentColor"/>
                <stop offset=".88" stop-color="currentColor"/>
                <stop offset="1" stop-color="currentColor" stop-opacity=".24"/>
            </linearGradient>
        </defs>
        <g stroke="url(#beam)">
            <use href="#${id}" stroke-width="14" opacity=".045"/>
            <use href="#${id}" stroke-width="8" opacity=".09"/>
            <use href="#${id}" stroke-width="4" opacity=".18"/>
            <use href="#${id}" stroke-width="2" opacity=".85"/>
        </g>` : `<use href="#${id}" stroke="currentColor" stroke-width="8" opacity=".09"/>
        <use href="#${id}" stroke="currentColor" stroke-width="2" opacity=".65"/>`}
        <g class="pulse" stroke="currentColor">
            <use href="#${id}" stroke-width="${pair ? 8 : 5}" stroke-dasharray="0 37 13 0" opacity=".16"/>
            <use href="#${id}" stroke-width="${pair ? 4 : 3}" stroke-dasharray="0 41 9 0" opacity="${pair ? .38 : .64}"/>
            <use href="#${id}" stroke-width="3" stroke-dasharray="0 46 4 0" stroke-linecap="round"/>
            <use href="#${id}" stroke-width="2" stroke-dasharray="0 48 2 0" stroke="var(--text)"/>
        </g>
        ${pair ? '' : port(x, y) + port(end, last)}
    </g>`;
}

// 按绑定标识定位目标，连线与流光共用路径，不依赖设备名称或列表顺序。
function buildMap(box, sources, targets, single, t, viewport) {
    if (!sources.length) {
        box.innerHTML = `<div class="empty">${t.noDevices}</div>`;
        return;
    }
    const {width, height, large, pair, sourceX, targetX, sourceY, targetY} = topologyLayout(sources.length, targets.length);
    const sourceBody = machineBody(true, large, t), targetBody = machineBody(false, pair, t);
    const indices = new Map(targets.map((target, i) => [target.id, i]));
    // 仅密集拓扑启用分段，单设备、少量连线和缺少尺寸观察能力的宿主继续使用整条路径。
    const clip = viewport && !large && routeContext(sources.reduce((n, d) => n + d.targets.length, 0));
    const mid = width / 2, center = height / 2;
    let nodes = '', links = '';
    sources.forEach((device, i) => {
        nodes += machine(device, sourceX, sourceY(i), i, true, large, single, viewport ? '' : sourceBody);
        device.targets.forEach((edge, j) => {
            const x = sourceX + (large ? 130 : 140);
            const end = targetX - (pair ? 130 : 140);
            const y = sourceY(i) + (large ? 15 : 0);
            const last = targetY(indices.get(edge.id)) + (pair ? 15 : 0);
            links += channel(i, j, x, y, end, last, pair, clip);
        });
    });
    nodes += targets.map((device, i) => machine(device, targetX, targetY(i), i, false, pair, single, viewport ? '' : targetBody)).join('');
    if (!targets.length)
        nodes += `<text x="${targetX}" y="${center}" text-anchor="middle" fill="var(--dim)" font-size="20">${t.empty}</text>`;
    // 一对一链路集中展示转发指标，多目标时速率仍跟随各自的机架。
    if (pair)
        nodes += `<foreignObject x="${mid-166}" y="${center-137}" width="332" height="270">
            <div xmlns="http://www.w3.org/1999/xhtml" class="transfer-info">
                <div>${icon('send')}${t.forwarding}</div>
                <div class="throughput"><svg width="30" height="26" viewBox="-1 -10 25 20">${rateBars}</svg>
                    <span class="speed"></span><span class="unit">msg/s</span></div>
                <svg class="spark" stroke="currentColor" viewBox="0 0 192 36" aria-hidden="true">
                    <path fill="currentColor" stroke="none" opacity=".1"/>
                    <path id="rate-line" fill="none" stroke-width="2" stroke-linejoin="round" pathLength="100" style="stroke:inherit"/>
                    <use class="shine" href="#rate-line" stroke="var(--text)"/>
                    <circle cx="189" r="3" fill="currentColor"/>
                </svg>
                <div class="coverage">${coverageMeter(t)}</div>
            </div>
        </foreignObject>`;
    box.innerHTML = `<svg viewBox="0 0 ${width} ${height}" style="height:${height === 338 ? '100%' : 'auto'}">${defs}${links}${nodes}</svg>`;
    box.scrollTop = single ? Math.max(0, (box.scrollHeight - box.clientHeight) / 2) : 0;
    box.scrollLeft = Math.max(0, (box.scrollWidth - box.clientWidth) / 2);
    viewport?.observe(sourceBody, targetBody, clip);
}

// 通道的纵坐标按三次平滑曲线单调变化。反求任意裁切线对应的参数，兼容上行、下行及两端恰好相交。
function routeParameter(fraction) {
    return fraction <= 0 ? 0 : fraction >= 1 ? 1 : .5 - Math.sin(Math.asin(1 - 2 * fraction) / 3);
}

// 返回贝塞尔原曲线在 [a,b] 的精确子曲线。由端点和切线还原控制点，不使用折线近似。
function routeSection(x, y, end, last, a, b) {
    const dx = end - x, dy = last - y, span = b - a;
    const px = t => x + dx * t * (1.5 + t * (t - 1.5));
    const py = t => y + dy * t * t * (3 - 2 * t);
    const tx = t => dx * span * (.5 + t * (t - 1));
    const ty = t => dy * span * 2 * t * (1 - t);
    return `M${px(a)} ${py(a)}C${px(a)+tx(a)} ${py(a)+ty(a)} ${px(b)-tx(b)} ${py(b)-ty(b)} ${px(b)} ${py(b)}`;
}

// 只为密集总览申请画布。上下文不可用时仍生成原有 SVG，单设备和低密度图谱不额外分配内存。
function routeContext(count) {
    if (count < 32 || typeof ResizeObserver !== 'function' || typeof Path2D !== 'function') return null;
    // 大量细曲线使用同一软件画布批量绘制，避免每一条虚线都在合成器中单独分配纹理。
    return document.createElement('canvas').getContext('2d', { willReadFrequently: true });
}

// 同一拓扑内下标和路径不变。按节点记录长度供周期计算和视口裁切共用，重建拓扑时随窗口释放。
function routeInfo(cache, edge) {
    let info = cache.get(edge);
    if (!info) {
        info = { edge, from: Number(edge.dataset?.from), to: Number(edge.dataset?.to) };
        cache.set(edge, info);
    }
    return info;
}

// 长曲线只保留视口附近的子段。按原路径的长度计算四层光尾，裁切处用前缀弧长补偿相位。
function routeGeometry(route) {
    const { edge } = route;
    const path = edge.firstElementChild;
    const length = route.length ??= path.getTotalLength();
    const { x, y } = path.getPointAtLength(0);
    const { x: end, y: last } = path.getPointAtLength(length);
    const masks = [.37, .41, .46, .48].map(gap => [0, gap * length, (.5 - gap) * length, 0]);
    const ports = new Path2D();
    ports.arc(x, y, 4, 0, 2 * Math.PI);
    ports.moveTo(end + 4, last);
    ports.arc(end, last, 4, 0, 2 * Math.PI);
    Object.assign(route, { x, y, end, last, masks, ports });
    return route;
}

// 按 SVG 的绘制顺序逐条叠加轨道、流光和端口。每层光尾的头部相同，尾部距头部分别为全长的
// 13%、9%、4%、2%。只有确定整层在子段外才跳过，保留 3 个路径单位覆盖端帽和弧长测量误差。
// 半程为一个周期。靠近周期末端时上一组的圆头仍可能进入子段，长度为零的圆头虚线也能留下像素。
function paintRoute(ctx, route, now, text, panel) {
    const { color, path, rate, length, masks } = route;
    ctx.strokeStyle = color;
    ctx.globalAlpha = .09;
    ctx.lineWidth = 8;
    ctx.stroke(path);
    ctx.globalAlpha = .65;
    ctx.lineWidth = 2;
    ctx.stroke(path);
    if (rate) {
        const half = length / 2;
        const shift = ((now - route.start - route.delay) * rate - route.offset + length) % half;
        const beyond = shift >= half - 3 ? 0 : shift - route.span - 3;
        if (beyond <= .13 * length) {
            ctx.lineDashOffset = -shift;
            ctx.setLineDash(masks[0]);
            ctx.globalAlpha = .16;
            ctx.lineWidth = 5;
            ctx.stroke(path);
            if (beyond <= .09 * length) {
                ctx.setLineDash(masks[1]);
                ctx.globalAlpha = .64;
                ctx.lineWidth = 3;
                ctx.stroke(path);
            }
            if (beyond <= .04 * length) {
                ctx.setLineDash(masks[2]);
                ctx.globalAlpha = 1;
                ctx.lineCap = 'round';
                ctx.stroke(path);
                ctx.lineCap = 'butt';
            }
            if (beyond <= .02 * length) {
                ctx.setLineDash(masks[3]);
                ctx.strokeStyle = text;
                ctx.lineWidth = 2;
                ctx.stroke(path);
            }
            ctx.setLineDash([]);
        }
    }
    if (route.showPorts) {
        ctx.globalAlpha = 1;
        ctx.lineWidth = 2;
        ctx.strokeStyle = color;
        ctx.fillStyle = panel;
        ctx.fill(route.ports);
        ctx.stroke(route.ports);
    }
}

// 密集图谱的曲线光圈与背景设备灯使用同一帧时间，保留 CSS 的缓动、周期和相位。
// 只接管原本正在播放的指定动画。离开拓扑时归还浏览器，不能影响关闭后的设备墙或其他弹窗。
function createCompanionClock(screen, wall) {
    const owned = new Map();
    const visible = [];
    function release(animation, start, now) {
        owned.delete(animation);
        if (animation.playState !== 'paused') return;
        animation.currentTime = Math.max(0, now - start);
        animation.play();
    }

    function restore(now) {
        visible.length = 0;
        for (const [animation, start] of owned) release(animation, start, now);
    }

    return {
        refresh(now) {
            visible.length = 0;
            const current = new Set();
            function include(container, background) {
                if (!container) return;
                const bounds = background && container.getBoundingClientRect();
                // 同一个灯的本体和伪元素共享位置。读取一次布局后再推进两条原生动画。
                const inView = new Map();
                for (const animation of container.getAnimations({subtree:true})) {
                    const name = animation.animationName;
                    if (background ? name !== 'led-breathe' && name !== 'led-ring' : name !== 'trendBeat') continue;
                    if (!owned.has(animation)) {
                        if (animation.playState !== 'running') continue;
                        owned.set(animation, now - (animation.currentTime ?? 0));
                        animation.pause();
                    }
                    current.add(animation);
                    // Web 模态窗口下设备墙不可操作。只刷新滚动容器内的灯，恢复时屏外设备直接跟进当前相位。
                    if (background) {
                        const target = animation.effect.target;
                        if (!inView.has(target)) {
                            const rect = target.getBoundingClientRect();
                            inView.set(target, rect.bottom >= bounds.top && rect.top <= bounds.bottom);
                        }
                        if (!inView.get(target)) continue;
                    }
                    visible.push(animation);
                }
            }
            include(screen?.querySelector('aside'), false);
            include(wall, true);
            for (const [animation, start] of owned)
                if (!current.has(animation)) release(animation, start, now);
        },
        tick(now) {
            for (const animation of visible) animation.currentTime = Math.max(0, now - owned.get(animation));
            return visible.length > 0;
        },
        restore
    };
}

// 动画区域仅覆盖当前视口内的连线列。机架、文字、键盘焦点和指针交互仍由原 SVG 承载。
function createRouteClip(box, edges, ctx, geometry = new WeakMap()) {
    const svg = box.firstElementChild, canvas = ctx.canvas;
    const motion = matchMedia('(prefers-reduced-motion: no-preference)');
    const measure = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    const starts = new WeakMap(), visible = [];
    const palette = new Map();
    let layout = true, dirty = true, pending = 0, next = 0, animations = [];
    let machines = true, companions = true;
    let text, panel, active;
    box.classList.add('links');
    canvas.hidden = true;
    box.append(canvas);

    function getRoute(edge) {
        const route = routeInfo(geometry, edge);
        return route.ports ? route : routeGeometry(route);
    }

    // 保留上下各一小段滚动余量。画布尺寸按设备像素对齐，避免大图按全部设备高度创建位图。
    function clip() {
        // 某些采集设备没有转发目标，滚进空白区时也要清除上一屏的连线。
        visible.length = 0;
        const projection = svg.getScreenCTM();
        if (!projection?.d || !edges.size) return false;
        // 屏幕坐标已经包含宿主的 CSS zoom。只在定位画布时还原布局单位，避免窗口缩放两次。
        const scale = projection.d;
        const rect = svg.getBoundingClientRect();
        const bounds = box.getBoundingClientRect();
        const top = bounds.top - projection.f;
        const zoom = box.currentCSSZoom || bounds.height / box.clientHeight;
        const ratio = devicePixelRatio || 1;
        const first = getRoute(edges.values().next().value);
        const left = Math.floor((first.x - 6) * scale);
        const right = Math.ceil((first.end + 6) * scale);
        const upper = Math.max(rect.top - projection.f, Math.floor(top - 64));
        const lower = Math.min(rect.bottom - projection.f, Math.ceil(top + bounds.height + 64));
        const width = right - left, height = lower - upper;
        if (width <= 0 || height <= 0) return false;
        if (canvas.width !== Math.round(width * ratio)) canvas.width = Math.round(width * ratio);
        if (canvas.height !== Math.round(height * ratio)) canvas.height = Math.round(height * ratio);
        Object.assign(canvas.style, {
            left: (left + projection.e - rect.left) / zoom + 'px',
            top: (upper + projection.f - rect.top) / zoom + 'px',
            width: width / zoom + 'px', height: height / zoom + 'px'
        });
        ctx.setTransform(ratio * scale, 0, 0, ratio * scale, -left * ratio, -upper * ratio);
        const min = upper / scale - 5, max = lower / scale + 5;
        for (const edge of edges) {
            const route = getRoute(edge);
            const { x, y, end, last } = route;
            if (Math.max(y, last) < min || Math.min(y, last) > max) continue;
            const a = y === last ? 0 : routeParameter(((last > y ? min : max) - y) / (last - y));
            const b = y === last ? 1 : routeParameter(((last > y ? max : min) - y) / (last - y));
            if (a >= b) continue;
            visible.push(route);
            // 滚动与观察器可能重复报告同一视口。裁切端点相同即可复用子曲线、前缀和可见弧长。
            if (route.a === a && route.b === b) continue;
            route.a = a;
            route.b = b;
            if (a > 0) measure.setAttribute('d', routeSection(x, y, end, last, 0, a));
            route.offset = a > 0 ? measure.getTotalLength() : 0;
            const section = routeSection(x, y, end, last, a, b);
            measure.setAttribute('d', section);
            route.span = measure.getTotalLength();
            route.path = new Path2D(section);
            route.showPorts = a === 0 || b === 1;
        }
        // 视口滚动会改变观察回调的先后顺序，按原始层次还原交叉处颜色。
        visible.sort((a,b) => a.from - b.from || a.to - b.to);
        return visible.length > 0;
    }

    // 数据、主题或运动偏好变化时才读取样式。使用与原动画相同的周期和负延迟，不逐帧访问设备数据。
    function refresh(now) {
        const values = getComputedStyle(box);
        text = values.getPropertyValue('--text');
        panel = values.getPropertyValue('--panel');
        active = false;
        for (const route of visible) {
            const edge = route.edge;
            // 同一主题下连线颜色仅由状态类决定。用实际 CSS 计算色，切换主题时统一清空。
            const key = edge.getAttribute('class');
            if (!palette.has(key)) palette.set(key, getComputedStyle(edge).color);
            route.color = palette.get(key);
            route.rate = 0;
            if (edge.classList.contains('live') && motion.matches) {
                route.rate = route.length / (parseFloat(edge.style.getPropertyValue('--duration')) * 1000);
                route.delay = parseFloat(edge.style.getPropertyValue('--delay')) * 1000;
                route.start ??= now;
                active = true;
            } else route.start = null;
        }
    }

    // 仅在可见机架增删、点亮状态或运动偏好改变时重新枚举动画。数字和速率变化不重启灯带。
    function refreshMachines(now) {
        animations = motion.matches ? svg.getAnimations({subtree:true}) : [];
        for (const animation of animations) {
            if (starts.has(animation)) continue;
            starts.set(animation, now - (animation.currentTime ?? 0));
            animation.pause();
        }
    }

    function paint(now) {
        pending = 0;
        if (box.inert || box.hidden || document.hidden) {
            companion.restore(now);
            layout = machines = companions = true;
            canvas.hidden = true;
            return;
        }
        // 按绝对时间推进，不追补迟到的帧。新布局和状态立即显示，空闲、遮挡或减弱动画时不轮询。
        if (!layout && !dirty && !machines && !companions && now + .5 < next) return schedule();
        const interval = 1000 / 30;
        if (now + .5 >= next) next += (1 + Math.floor((now + .5 - next) / interval)) * interval;
        // 窗口缩窄会让 SVG 比上一屏的画布底部更短。绝对定位元素即使清空像素仍会撑大
        // 滚动范围，必须让无效画布退出布局，浏览器才能按 SVG 的新高度自动收回滚动位置。
        if (layout) canvas.hidden = !clip();
        if (dirty || layout) refresh(now);
        if (machines) refreshMachines(now);
        if (companions) {
            if (motion.matches) companion.refresh(now);
            else companion.restore(now);
        }
        // 当前视口内没有活动连线时，画布本身就是完整的静态轨道图。继续推进机架和背景灯，
        // 只在连线状态、主题或布局改变后按原次序重画一次，避免跨层合成改变交叉点颜色。
        const repaint = !canvas.hidden && (active || dirty || layout);
        dirty = layout = machines = companions = false;
        for (const animation of animations) animation.currentTime = now - starts.get(animation);
        if (repaint) {
            ctx.save();
            ctx.resetTransform();
            ctx.clearRect(0, 0, canvas.width, canvas.height);
            ctx.restore();
            for (const route of visible) paintRoute(ctx, route, now, text, panel);
        }
        if (companion.tick(now) || active || animations.length) schedule();
    }
    function schedule() {
        if (!pending) pending = requestAnimationFrame(paint);
    }
    function relayout() {
        layout = true;
        schedule();
    }
    function resume() {
        dirty = machines = companions = true;
        schedule();
    }
    function refreshCompanions() {
        companions = true;
        schedule();
    }
    const resize = new ResizeObserver(relayout);
    resize.observe(box);
    const appearance = new MutationObserver(() => {
        palette.clear();
        relayout();
    });
    appearance.observe(box.getRootNode().host, { attributeFilter:['data-theme'] });
    const screen = box.closest('#screen');
    const dialog = box.getRootNode().host?.closest('dialog.device-graph-window');
    const wall = dialog?.parentElement?.querySelector('.console-page .device-wall');
    const companion = createCompanionClock(screen, wall);
    // 趋势光圈仅在有读数时显示。Web 背景设备墙可独立滚动、改变大小或由宿主增删设备及切换灯色。
    // 监听实际动画的创建与撤销，不随每秒的指标刷新反复查询所有灯及其位置。
    const wallResize = wall && new ResizeObserver(refreshCompanions);
    wallResize?.observe(wall);
    wall?.addEventListener('scroll', refreshCompanions, {passive:true});
    const lights = new MutationObserver(records => {
        // 移除卡片后 animationcancel 未必能冒泡到原父级。只关心元素变动，忽略采集时间等文本更新。
        for (const record of records) {
            if (record.type === 'attributes') {
                if (record.target.classList.contains('led') || record.target.classList.contains('latest'))
                    return refreshCompanions();
            } else {
                for (const node of record.addedNodes) if (node.nodeType === 1) return refreshCompanions();
                for (const node of record.removedNodes) if (node.nodeType === 1) return refreshCompanions();
            }
        }
    });
    if (wall) lights.observe(wall, {subtree:true, childList:true, attributeFilter:['class']});
    screen?.querySelectorAll('aside .latest').forEach(node => lights.observe(node, {attributeFilter:['style']}));
    if (screen) appearance.observe(screen, { attributeFilter:['style'] });
    box.addEventListener('scroll', relayout, {passive:true});
    motion.addEventListener('change', resume);
    return {
        schedule() {
            machines = true;
            relayout();
        },
        update(changed, energized) {
            dirty ||= changed;
            machines ||= energized;
            if (dirty || machines || layout || companions) schedule();
        },
        resume,
        dispose() {
            box.removeEventListener('scroll', relayout);
            motion.removeEventListener('change', resume);
            appearance.disconnect();
            resize.disconnect();
            wallResize?.disconnect();
            wall?.removeEventListener('scroll', refreshCompanions);
            lights.disconnect();
            cancelAnimationFrame(pending);
            companion.restore(performance.now());
            canvas.remove();
            box.classList.remove('links');
        }
    };
}

// 按拓扑滚动容器裁剪，提前加载上下各一段内容。观察整条曲线，保留两端均在屏外但穿过视口的分支。
// 对每个窗口只持有当前拓扑和最新一帧，切换设备、切换语言或关闭时解除旧节点的观察。
function createMapViewport(box, t) {
    const sources = new Set(), targets = new Set(), edges = new Set();
    const visible = { sources, targets, edges };
    let sourceBody, targetBody, frame, routes;
    const observer = new IntersectionObserver(entries => {
        if (!frame) return;
        for (const {target, isIntersecting} of entries) {
            if (target.classList.contains('edge')) {
                if (isIntersecting) edges.add(target);
                else {
                    edges.delete(target);
                    target.classList.remove('live');
                    // 重新滚入时必须重新应用最新的连线状态，原有几何和起始相位仍可使用。
                    const route = visible.geometry?.get(target);
                    if (route) route.live = undefined;
                }
                continue;
            }
            const source = target.classList.contains('source');
            const items = source ? sources : targets;
            const body = target.querySelector('.machine-body');
            if (isIntersecting) {
                if (items.has(target)) continue;
                body.innerHTML = source ? sourceBody : targetBody;
                items.add(target);
            } else if (items.delete(target)) {
                body.replaceChildren();
                // 状态图标已移除，下一次进入视口必须从最新帧重填，不能复用旧的状态标记。
                delete target.dataset.state;
            }
        }
        // 概览遮挡期间仍接收滚出事件，避免缩放后旧机架留在集合中。恢复拓扑时再读取最新指标。
        if (!box.inert) refreshMap(box, frame.sources, frame.targets, t, visible);
        routes?.schedule();
    }, { root: box, rootMargin: '100px 0px' });
    return {
        observe(source, target, clip) {
            sourceBody = source;
            targetBody = target;
            if (clip) {
                visible.geometry = new WeakMap();
                visible.routes = routes = createRouteClip(box, edges, clip, visible.geometry);
            }
            box.querySelectorAll('.source,.destination,.edge').forEach(node => observer.observe(node));
        },
        update(sources, targets) {
            frame = { sources, targets };
            refreshMap(box, sources, targets, t, visible);
        },
        dispose() {
            frame = null;
            routes?.dispose();
            observer.disconnect();
        }
    };
}

// 仅在数值或单位变化时重新测量，采样缺失时保留占位符并隐藏单位。
function setReading(number, text, unit, width, measurements) {
    const suffix = text === dash || !unit ? '' : ' ' + unit;
    if (number.textContent === text && number.nextElementSibling.textContent === suffix) return;
    number.textContent = text;
    number.nextElementSibling.textContent = suffix;
    const node = number.parentNode;
    node.removeAttribute('transform');
    measurements.push({ node, width });
}

// 值相同则跳过 DOM 写入。
function setText(node, value) {
    if (node.textContent !== value) node.textContent = value;
}

// 只用当前分支的实测速率绘制曲线。单样本仅显示一个点，缺失样本不补零。
function refreshTransfer(panel, source, edge) {
    const samples = edge.recent ?? [];
    const current = edge.rate;
    panel.classList.toggle('energized', edge.live && current > 0);
    setText(panel.querySelector('.speed'), rateValue(current));
    const unit = panel.querySelector('.unit');
    if (unit.hidden !== (current == null)) unit.hidden = current == null;
    const spark = panel.querySelector('.spark');
    spark.style.visibility = samples.length ? 'visible' : 'hidden';
    if (samples.length) {
        const start = samples[0][0];
        const span = samples.at(-1)[0] - start;
        const values = samples.map((entry) => entry[1]);
        const min = Math.min(...values);
        const range = Math.max(...values) - min;
        const y = (value) => range ? 31 - 26 * (value - min) / range : 18;
        const path = samples.map(([time, value], i) =>
            (i ? 'L' : 'M') + (span ? 3 + 186 * (time - start) / span : 189) + ' ' + y(value)).join('');
        spark.querySelector('#rate-line').setAttribute('d', path);
        spark.firstElementChild.setAttribute('d', span ? path + 'V36H3Z' : '');
        spark.lastElementChild.setAttribute('cy', y(current));
    }

    refreshCoverage(panel.querySelector('.coverage'), source);
}

// 仅在有效数或总数变化时更新仪表。无样本、无点位时保持中性显示。
function refreshCoverage(panel, source) {
    const { valid, points } = source;
    const label = `${num(valid)} / ${num(points)}`;
    const count = panel.querySelector('.valid');
    if (count.textContent === label) return;
    setText(count, label);
    const state = !points || valid == null ? 1 : valid === points ? 0 : valid > 0 ? 2 : 3;
    const percent = state === 1 ? 0 : 100 * valid / points;
    panel.style.setProperty('--coverage', stateColors[state]);
    panel.style.setProperty('--portion', percent + '%');
    panel.querySelector('.portion').setAttribute('stroke-dasharray', percent + ' 100');
    panel.querySelector('.quality-mark').setAttribute('d', stateMarks[state]);
}

// 仅更新测量值和边状态，避免重启动画和丢失当前焦点。
function refreshMap(box, sources, targets, t, visible) {
    const panel = !visible && box.querySelector('.transfer-info');
    if (panel) refreshTransfer(panel, sources[0], sources[0].targets[0]);
    const measurements = [];
    let changed = false, energized = false;
    // 保留完整的设备名称和参数供悬浮查看。
    function updateNode(g, device, value) {
        // 停机、等待和故障时不播放传输动画。状态未变时不重建图元或重启动画。
        if (g.dataset.state !== String(device.state)) {
            g.dataset.state = device.state;
            g.style.setProperty('--state', stateColors[device.state]);
            g.querySelector('.status-symbol').setAttribute('d', stateMarks[device.state]);
        }
        const rateNumber = g.querySelector('.rate-number');
        const on = device.state === 0 && (!rateNumber || device.rate > 0);
        if (g.classList.contains('energized') !== on) {
            energized = true;
            g.classList.toggle('energized', on);
        }
        if (rateNumber) setReading(rateNumber, rateValue(device.rate), 'msg/s', 124, measurements);
        const collection = g.querySelector('.collection-reading');
        if (collection) {
            // 大点数保留图标和完整数字，避免英文单位挤压读数。悬浮说明始终保留指标名称。
            const count = num(device.points);
            setReading(collection.querySelector('.point-number'), count, count.length > 3 ? '' : t.pointUnit, 52, measurements);
            setReading(collection.querySelector('.frequency-number'), device.frequency ? String(device.frequency) : dash, 'Hz', 52, measurements);
        }
        setText(g.querySelector('.name'), device.name);
        setText(g.querySelector('.status-label'), device.status);
        setText(g.querySelector('title'), [device.name, device.plugin, device.status, value].filter(Boolean).join(' · '));
    }
    (visible?.sources ?? box.querySelectorAll('.source')).forEach(g => {
        const d = sources[g.dataset.index];
        updateNode(g, d, t.points + ' ' + num(d.points) + ' · ' + hz(d.frequency));
    });
    (visible?.targets ?? box.querySelectorAll('.destination')).forEach(g => {
        const d = targets[g.dataset.index];
        updateNode(g, d, rate(d.rate));
    });
    const animations = [];
    (visible?.edges ?? box.querySelectorAll('.edge')).forEach(g => {
        const route = visible?.geometry && routeInfo(visible.geometry, g);
        const source = sources[route ? route.from : g.dataset.from];
        const edge = source.targets[route ? route.to : g.dataset.to];
        // 密集视口内大部分边的计数一直在变，只有连接、告警或采集频率变化才需重新应用外观。
        if (!route || route.live !== edge.live || route.state !== edge.state) {
            g.classList.toggle('live', edge.live);
            g.classList.toggle('fail', edge.state === 3);
            g.classList.toggle('warning', edge.state === 2);
            if (route) {
                route.live = edge.live;
                route.state = edge.state;
                changed = true;
            }
        }
        if (!edge.live || (route ? route.frequency === source.frequency && route.length != null
            : g.dataset.hz === String(source.frequency))) return;
        g.dataset.hz = source.frequency;
        if (route) {
            route.frequency = source.frequency;
            changed = true;
        }
        animations.push({g, route});
    });
    // 按先写、再读、最后统一应用的顺序批量测量，避免逐节点触发布局。
    // 长数字绕文字基线起点等比缩小，保持字宽和字高的比例。
    for (const item of measurements) item.length = item.node.getComputedTextLength();
    for (const item of animations) {
        item.length = item.route?.length ?? item.g.querySelector('path').getTotalLength();
        if (item.route) item.route.length = item.length;
    }
    for (const { node, length, width } of measurements) {
        if (length <= width) continue;
        const x = node.getAttribute('x'), y = node.getAttribute('y');
        node.setAttribute('transform', `translate(${x} ${y}) scale(${width/length}) translate(-${x} -${y})`);
    }
    animations.forEach(({g, length}) => {
        const speed = 36 + Math.log2(1 + Number(g.dataset.hz)) * 44;
        const duration = length / speed;
        // 相邻分支错开起始相位，避免同频设备在交叉处同时闪动。延迟只影响起点，不改变流速。
        const phase = (Number(g.dataset.from) * 0.19 + Number(g.dataset.to) * 0.31) % 0.5;
        g.style.setProperty('--duration', duration.toFixed(2) + 's');
        g.style.setProperty('--delay', (-duration * phase).toFixed(2) + 's');
    });
    visible?.routes?.update(changed, energized);
}

// 关联列按配置顺序列出对端，悬浮时逐项显示速率，便于区分共享目标的不同来源。
function connections(edges, source) {
    const names = [], details = [];
    for (const edge of edges) {
        const name = source ? edge.name : edge.sourceName;
        names.push(name);
        details.push(name + ' · ' + rate(edge.rate));
    }
    return { text: names.join(' / ') || dash, title: details.join('\n') || dash };
}

// 两张状态表沿用原生表格和固定表头。长表仅保留视口、上下各三行缓冲及键盘入口，空白区由无内容的行撑开。
// 时间线的虚拟列表会替换整段 HTML，这里需要保留按钮节点和焦点，因此按设备下标增删行。
function createTableWindow(panel, source, columnCount, createRow, updateRow) {
    const body = panel.querySelector('tbody');
    const table = body.parentElement;
    const scroller = table?.parentElement;
    const supported = !!scroller && typeof ResizeObserver === 'function';
    const active = (item, selected) => source ? selected?.id === item.id : !!selected?.branches.has(item.id);
    let entries = new Map(), items = [], selected, pending = 0, disposed = false;
    // 与 td 的固定高度保持一致，使用未缩放的 CSS 像素，和 scrollTop 采用同一坐标系。
    const height = 36;
    let virtual = false, first = -1, end = -1, pinned = -1;

    function spacer(count) {
        const row = document.createElement('tr');
        row.setAttribute('aria-hidden', 'true');
        const cell = row.insertCell();
        cell.colSpan = columnCount;
        cell.style.cssText = 'padding:0;border:0;height:' + count * height + 'px';
        return row;
    }

    // 在 ShadowRoot 中取实际焦点。即使鼠标把该行滚出视口，也不能移除正在接收键盘输入的按钮。
    function focusedIndex() {
        if (!source || !scroller) return -1;
        const row = table.getRootNode().activeElement?.closest('tr[data-device]');
        return row && body.contains(row) ? Number(row.dataset.device) : -1;
    }

    function paint(rebuild = false, restore = -1) {
        if (disposed) return;
        const focus = restore >= 0 ? restore : focusedIndex();
        const start = virtual ? Math.max(0, Math.floor(scroller.scrollTop / height) - 3) : 0;
        const stop = virtual ? Math.min(items.length, Math.ceil((scroller.scrollTop + scroller.clientHeight) / height) + 3) : items.length;
        const pin = virtual && focus >= 0 && (focus < start || focus >= stop) ? focus : -1;
        if (rebuild || start !== first || stop !== end || pinned !== pin) {
            first = start;
            end = stop;
            pinned = pin;
            const next = new Map();
            if (!virtual) {
                const fragment = document.createDocumentFragment();
                for (let i = 0; i < items.length; i++) {
                    const entry = createRow(items[i], i);
                    next.set(i, entry);
                    fragment.append(entry.row);
                }
                body.replaceChildren(fragment);
            } else {
                // 首末按钮保证从表外 Tab / Shift+Tab 进入仍按原有文档顺序。中间发生空档时补上对应高度。
                const indexes = new Set();
                for (let i = start; i < stop; i++) indexes.add(i);
                if (source) {
                    indexes.add(0);
                    indexes.add(items.length - 1);
                    if (pin >= 0 && pin < items.length) indexes.add(pin);
                }
                const rows = new Set();
                let cursor = 0;
                for (const i of [...indexes].sort((a, b) => a - b)) {
                    if (cursor < i) rows.add(spacer(i - cursor));
                    let entry = rebuild ? null : entries.get(i);
                    if (!entry) {
                        entry = createRow(items[i], i);
                        entry.row.setAttribute('aria-rowindex', i + 2);
                    }
                    next.set(i, entry);
                    rows.add(entry.row);
                    cursor = i + 1;
                }
                if (cursor < items.length) rows.add(spacer(items.length - cursor));
                // 留下相交区的原节点。直接替换 tbody 会让屏外焦点、悬浮提示和按下中的鼠标失效。
                for (const row of Array.from(body.children)) if (!rows.has(row)) row.remove();
                let sibling = body.firstChild;
                for (const row of rows) {
                    if (row === sibling) sibling = sibling.nextSibling;
                    else body.insertBefore(row, sibling);
                }
            }
            entries = next;
        }
        for (const [i, entry] of entries) updateRow(entry, items[i], active(items[i], selected));
        if (restore >= 0) entries.get(restore)?.cells.name.firstElementChild?.focus({ preventScroll: true });
    }

    // 选中设备时仍居中定位首条关联分支。键盘换行只滚动刚好能露出目标行的距离，不移动外层页面。
    function reveal(index, center) {
        if (index < 0 || !scroller) return;
        const header = table.tHead.offsetHeight;
        const visible = scroller.clientHeight - header;
        const row = virtual ? null : entries.get(index).row;
        const top = row ? row.offsetTop - header : index * height;
        if (center) scroller.scrollTop = Math.max(0, top - (visible - (row?.offsetHeight ?? height)) / 2);
        else if (top < scroller.scrollTop) scroller.scrollTop = top;
        else if (top + height > scroller.scrollTop + visible) scroller.scrollTop = top + height - visible;
        if (virtual) paint();
    }

    function onKey(event) {
        if (!virtual || event.key !== 'Tab' || event.altKey || event.ctrlKey || event.metaKey || event.defaultPrevented) return;
        const current = focusedIndex();
        const index = current + (event.shiftKey ? -1 : 1);
        if (current < 0 || index < 0 || index >= items.length) return;
        event.preventDefault();
        reveal(index, false);
        entries.get(index).cells.name.firstElementChild.focus({ preventScroll: true });
    }

    function schedule() {
        if (disposed || !virtual || pending) return;
        pending = requestAnimationFrame(() => {
            pending = 0;
            paint();
        });
    }

    const resize = supported ? new ResizeObserver(schedule) : null;
    if (supported) {
        resize.observe(scroller);
        scroller.addEventListener('scroll', schedule, { passive: true });
        if (source) body.addEventListener('keydown', onKey);
    }

    function update(list, device, rebuild) {
        rebuild ||= items.length !== list.length;
        let restore = -1;
        if (rebuild) {
            const focused = items[focusedIndex()];
            if (focused) restore = list.findIndex(item => item.id === focused.id);
            virtual = supported && list.length > 64;
            if (table) table.setAttribute('aria-rowcount', list.length + 1);
            setText(panel.querySelector('small'), num(list.length));
            panel.querySelector('.empty').hidden = list.length !== 0;
        }
        items = list;
        selected = device;
        paint(rebuild, restore);
    }
    update.reveal = () => reveal(items.findIndex(item => active(item, selected)), true);
    update.dispose = () => {
        disposed = true;
        resize?.disconnect();
        if (pending) cancelAnimationFrame(pending);
        if (supported) {
            scroller.removeEventListener('scroll', schedule);
            if (source) body.removeEventListener('keydown', onKey);
        }
        entries.clear();
        items = [];
        selected = null;
    };
    return update;
}

// 拓扑变更或滚入视口时按列定义定位单元格。差量帧只更新变动的字段，离开视口后释放行上的缓存。
function createDeviceTable(panel, columns, t) {
    const source = columns === collectorColumns;
    const keys = Object.keys(columns);
    const relation = source ? 'target' : 'collector';
    const highlight = source ? 'selected' : 'related';
    function createRow(item, index) {
        const row = document.createElement('tr');
        const cells = {};
        for (const key of keys) cells[key] = row.insertCell();
        if (source) row.dataset.device = index;
        const name = item.name || dash;
        cells.name.title = name;
        if (source) {
            const button = document.createElement('button');
            button.textContent = name;
            cells.name.append(button);
        } else cells.name.textContent = name;
        const status = document.createTextNode('');
        cells.status.append(document.createElement('i'), status);
        const edges = source ? item.targets : item.edges;
        const peers = connections(edges, source);
        cells[relation].textContent = peers.text;
        cells[relation].title = peers.title;
        return { row, cells, status, rates: edges.map(e => e.rate), highlighted: false, ready: false };
    }

    function write(cell, text, title = text) {
        if (cell.title !== title) cell.title = title;
        setText(cell, text);
    }

    function updateRow(entry, d, active) {
        const { cells, rates } = entry;
        if (entry.highlighted !== active) {
            entry.row.classList.toggle(highlight, active);
            entry.highlighted = active;
        }
        if (!entry.ready || entry.state !== d.state || entry.label !== d.status) {
            entry.state = d.state;
            entry.label = d.status;
            cells.status.style.color = stateColors[d.state];
            cells.status.title = entry.status.data = d.status || dash;
        }
        if (!entry.ready || entry.uptime !== d.uptime) {
            entry.uptime = d.uptime;
            write(cells.uptime, d.uptime ? duration(d.uptime, t) : dash);
        }
        // 时间戳精确到毫秒，但表格只显示到秒。日期与时分秒共用一次格式化结果。
        const second = d.updated ? Math.floor(d.updated / 1000) : null;
        if (entry.second !== second) {
            entry.second = second;
            const title = clock(d.updated, true);
            write(cells.updated, title.slice(-8), title);
        }
        if (source) {
            if (!entry.ready || entry.points !== d.points) {
                entry.points = d.points;
                write(cells.points, num(d.points));
            }
            if (!entry.ready || entry.frequency !== d.frequency) {
                entry.frequency = d.frequency;
                write(cells.frequency, hz(d.frequency));
            }
            if (!entry.ready || entry.quality !== d.quality) {
                entry.quality = d.quality;
                cells.quality.style.color = d.quality == null ? '' : d.quality === 100 ? colors[0] : d.quality ? colors[2] : colors[3];
                write(cells.quality, pct(d.quality));
            }
        } else if (!entry.ready || entry.rate !== d.rate) {
            entry.rate = d.rate;
            write(cells.rate, rate(d.rate));
        }
        entry.ready = true;
        // 同名目标可能来自不同采集端，按固定连接顺序比较，不能仅凭合计速率跳过提示更新。
        const edges = source ? d.targets : d.edges;
        let changed = false;
        for (let j = 0; j < edges.length; j++) {
            if (rates[j] === edges[j].rate) continue;
            rates[j] = edges[j].rate;
            changed = true;
        }
        if (changed) {
            const title = connections(edges, source).title;
            if (cells[relation].title !== title) cells[relation].title = title;
        }
    }
    return createTableWindow(panel, source, keys.length, createRow, updateRow);
}

// 标签页在后台时只累计数据，恢复时基于最新快照绘制一次。期间只要拓扑发生过变化，就不能复用旧行或节点。
function createGraphPainter(page, render) {
    let pending = false, rebuild = false;
    function flush() {
        if (page.hidden || !pending) return;
        render(rebuild);
        pending = rebuild = false;
    }
    page.addEventListener('visibilitychange', flush);
    return {
        update(changed) {
            pending = true;
            rebuild ||= changed;
            flush();
        },
        dispose() {
            pending = false;
            page.removeEventListener('visibilitychange', flush);
        }
    };
}

// 与 GraphBaseline 的槽位顺序一致。差量只携带字段掩码和有变化的值，空值明确表示清除观测。
const deviceMetrics = ['uptime', 'updated', 'sampled', 'valid', 'frequency', 'running', 'pluginFailed',
    'reconnecting', 'incidents', 'lastIncident', 'best', 'good', 'fair', 'poor'];
const targetMetrics = ['session', 'updated', 'since', 'delay', 'success', 'sent'];

// 仅写入传输基线。行按设备、分支下标升序排列，重复、越界、字段不完整时废弃整套基线。
function applyChanges(devices, changes) {
    let previous = -1;
    for (const row of changes) {
        if (!Array.isArray(row) || row.length < 3) return false;
        const index = row[0];
        if (!Number.isInteger(index) || index <= previous || index >= devices.length) return false;
        previous = index;
        const device = devices[index];
        let cursor = 1, last = -1;
        while (cursor < row.length) {
            const source = cursor === 1;
            if (!source) {
                const branch = row[cursor++];
                if (!Number.isInteger(branch) || branch <= last || branch >= device.targets.length) return false;
                last = branch;
            }
            const item = source ? device : device.targets[last];
            const keys = source ? deviceMetrics : targetMetrics;
            const mask = row[cursor++];
            if (!Number.isInteger(mask) || mask < (source ? 0 : 1) || mask >= (1 << keys.length)) return false;
            for (let i = 0; i < keys.length; i++) {
                if (!(mask & (1 << i))) continue;
                const value = row[cursor++], key = keys[i];
                if (value === null && (key === 'valid' || key === 'success')) item[key] = null;
                else if (!Number.isSafeInteger(value)) return false;
                else if (key === 'frequency') item.frequency = value / 1000;
                else if (key === 'success' || key === 'running' || key === 'pluginFailed' || key === 'reconnecting') {
                    if (value !== 0 && value !== 1) return false;
                    item[key] = value === 1;
                } else if (source && i >= 10) {
                    if (!Array.isArray(item.bands) || item.bands.length !== 4) return false;
                    item.bands[i - 10] = value;
                }
                else item[key] = value;
            }
        }
    }
    return true;
}

// sample 会写入趋势、告警和速率。每次采样取独立行，未变化的计数也要参与本秒速率、恢复与告警判断。
function copyGraphRows(devices) {
    return devices.map(d => ({ ...d, bands: d.bands?.slice(), targets: d.targets.map(edge => ({ ...edge })) }));
}

// 每个窗口只持有一份纯传输基线，不保存运行时派生字段。旧版全量、逐行 updates 与新版差量协议互不混用。
function createGraphFrames() {
    let topology, version, sequence;
    return frame => {
        if (Array.isArray(frame?.devices)) {
            if (frame.devices.some(d => !Array.isArray(d?.targets) || d.targets.some(e => !e) ||
                (d.bands != null && (!Array.isArray(d.bands) || d.bands.length !== 4)))) return null;
            if (frame.sequence != null) {
                if (!Number.isSafeInteger(frame.sequence) || frame.sequence <= 0 || !Number.isSafeInteger(frame.version) ||
                    (sequence != null && frame.sequence <= sequence)) return null;
                sequence = frame.sequence;
                version = frame.version;
                topology = copyGraphRows(frame.devices);
                return frame;
            }
            // 兼容旧版宿主的无版本完整 Dashboard，但不能把它当作增量帧的结构基线。
            sequence = null;
            version = frame.version;
            topology = frame.devices.map(({id, name, plugin, points, blocked, targets}) => ({
                id, name, plugin, points, blocked,
                targets: targets.map(({id, name, plugin}) => ({ id, name, plugin }))
            }));
            return frame;
        }
        if (sequence != null) {
            if (!topology || frame?.sequence !== sequence + 1 || frame.version !== version ||
                !Array.isArray(frame.changes) || !applyChanges(topology, frame.changes)) {
                topology = null;
                return null;
            }
            sequence = frame.sequence;
            return { incremental: true, devices: copyGraphRows(topology) };
        }
        const updates = frame?.updates;
        if (!topology || version == null || version !== frame?.version ||
            !Array.isArray(updates) || updates.length !== topology.length) return null;
        const devices = [];
        for (let i = 0; i < updates.length; i++) {
            const row = topology[i], metrics = updates[i];
            if (!Array.isArray(metrics?.targets) || row.targets.length !== metrics.targets.length) return null;
            devices.push({ ...row, ...metrics,
                targets: row.targets.map((target, index) => ({ ...target, ...metrics.targets[index] }))
            });
        }
        return { devices, incremental: true };
    };
}

// 窗口切换语言时保留告警时间和原始对象引用，避免同一故障因翻译文本变化而重新触发。
function translateGraphHistory(history, t) {
    const messages = new Map();
    for (const key of ['reconnecting', 'pluginError', 'paused', 'bad', 'failed', 'slow', 'swing', 'plugin', 'quality', 'rate', 'forwarding'])
        messages.set(history.t[key], t[key]);
    for (const event of new Set([...history.alerts, ...history.active.values()]))
        event.message = messages.get(event.message) ?? event.message;
    history.t = t;
}

// 每次打开创建独立的选择与趋势状态，Shadow DOM 隔离宿主页面主题。仅同一窗口切换语言时续用原有数据。
function createView(surface, t, toggle, close, retained) {
    // Web 读取外层页面的主题，WebView2 读取 WPF 写入的同名属性。只切换样式，不重建图谱。
    const syncTheme = () => {
        surface.dataset.theme = document.documentElement.dataset.theme === 'light' ? 'light' : 'dark';
    };
    syncTheme();
    const root = surface.shadowRoot ?? surface.attachShadow({ mode: 'open' });
    root.innerHTML = layout(t);
    // 桌面宿主提供离线资源，Web 复用站点已有的静态图标。
    root.querySelector('header .logo').src = surface.dataset.logo || '/images/nuget.png';
    const get = (id) => root.getElementById(id);
    const screen = get('screen'),
        box = get('map'),
        back = get('back'),
        coverage = get('deviceCoverage');
    const english = /^[A-Za-z]/.test(t.title);
    screen.classList.toggle('english', english);
    const history = retained?.history ?? { series: [], windows: new Map(), active: new Map(), alerts: [], t };
    if (retained) translateGraphHistory(history, t);
    const traces = retained?.traces ?? new Map();
    const timeline = createTimeline(get, traces, t, updateSummary, retained?.preferences);
    const ranking = createRanking(get, t);
    get('alerts').onclick = event => {
        const record = event.target.closest('[data-trace]');
        if (record) timeline.locate(record);
    };
    const trends = createTrends(root, t);
    const collectors = createDeviceTable(get('collectorTable'), collectorColumns, t);
    const forwarders = createDeviceTable(get('targetTable'), forwarderColumns, t);
    let { snapshot, selected } = retained ?? {};
    const rateClock = retained?.rateClock ?? createRateClock();
    let layoutKey, viewport;
    const observer = new ResizeObserver(() => {
        const w = surface.clientWidth,
            h = surface.clientHeight;
        const compact = w < 1040 || h < 540;
        const zoom = compact ? Math.min(1, w / 440) : Math.min(w / 1600, h / 900);
        if (!zoom) return;
        screen.classList.toggle('compact', compact);
        screen.classList.toggle('narrow', w < 770);
        screen.style.zoom = zoom;
        screen.style.height = h / zoom + 'px';
    });
    observer.observe(surface);
    const themeObserver = new MutationObserver(syncTheme);
    themeObserver.observe(document.documentElement, { attributeFilter: ['data-theme'] });

    // 切换详情时只重建中央拓扑，不清空表格。数据源配置变化时才重建两者。
    function draw(rebuild, resetTable = false) {
        const { devices, targets } = snapshot;
        const device = devices.find((d) => d.id === selected);
        // 拓扑、表格选中和两张趋势卡使用同一设备，删除当前设备或返回时恢复全局历史。
        trends.update(device ? device.trend : history.series);
        const sources = device ? [device] : devices;
        const ends = device ? device.targets : targets;
        // 概览和告警条属于全部设备。详情复用整块画布，返回时立即恢复最新告警。
        if (back.hidden !== !device) back.hidden = !device;
        if (get('overview').hidden !== !!device) get('overview').hidden = !!device;
        if (get('notice').hidden !== !!device) get('notice').hidden = !!device;
        if (!device && !box.inert) showAlerts(null, get('notice'), history, t);
        const title = device ? t.detail + ' · ' + device.name : t.topology;
        const caption = get('caption');
        setText(caption, title);
        if (caption.title !== title) caption.title = title;
        // 概览覆盖拓扑时暂停不可见的 SVG 动画和测量，返回时补建期间发生变化的拓扑。
        mapDirty ||= rebuild;
        if (!box.inert && mapDirty) {
            viewport?.dispose();
            // 小拓扑同步绘制，避免为少量设备引入额外一帧等待。旧版嵌入式浏览器保留完整渲染路径。
            viewport = Math.max(sources.length, ends.length) > 12 && typeof IntersectionObserver === 'function'
                ? createMapViewport(box, t) : null;
            buildMap(box, sources, ends, !!device, t, viewport);
            mapDirty = false;
        }
        // 单目标的仪表随连线显示；无转发或多目标时在标题栏展示一次。
        const hideCoverage = !device || ends.length === 1;
        if (coverage.hidden !== hideCoverage) coverage.hidden = hideCoverage;
        if (!coverage.hidden) refreshCoverage(coverage, device);
        if (!box.inert) {
            if (viewport) viewport.update(sources, ends);
            else refreshMap(box, sources, ends, t);
        }
        collectors(devices, device, resetTable);
        forwarders(targets, device, resetTable);
    }

    // 只滚动表格容器，防止手机上进入详情后整个大屏跳到底部。
    function revealRow() {
        collectors.reveal();
        forwarders.reveal();
    }

    // 点击或键盘激活设备后将焦点移至返回按钮；返回时恢复原采集卡片焦点。
    function select(id) {
        if (!get('summary').hidden) showSummary(false);
        const old = selected;
        selected = id;
        draw(true);
        if (id) {
            back.focus({ preventScroll: true });
            revealRow();
        } else {
            const i = snapshot.devices.findIndex((d) => d.id === old);
            box.querySelectorAll('.source')[i]?.focus();
        }
        screen.scrollTop = 0;
        if (screen.classList.contains('compact')) screen.scrollTop = get('topology').offsetTop - root.querySelector('header').offsetHeight;
    }
    // 统计面板只在可见时更新，折叠期间无需构造分布圆环和全部排行条。
    function updateSummary() {
        timeline.update(snapshot.now);
        if (get('summary').classList.contains('expanded')) return;
        const { devices, targets } = snapshot;
        const total = devices.reduce((sum, d) => sum + d.points, 0);
        const bands = ['≥ 99.9%', '99 – 99.9%', '95 – 99%', '< 95%'].map((name, i) => [
            name, devices.reduce((sum, d) => sum + d.bands[i], 0), colors[i]
        ]);
        const unknown = total - bands.reduce((sum, b) => sum + b[1], 0);
        if (unknown > 0) bands.push([t.unknown, unknown, colors[4]]);
        const dist = get('distribution');
        dist.innerHTML = distribution(bands, total);
        setText(dist.previousElementSibling.querySelector('small'), t.total + '  ' + num(total));
        // 与顶部在线率采用同一口径。通道是否可用按实际连接判断，性能告警不等同于掉线。
        const available = targets.filter(d => d.edges.some(e => e.live)).length;
        const measures = [[bands[0][1],total],[snapshot.online,traces.size],[available,targets.length]];
        const health = get('health');
        setText(health.querySelector('.health-rings b'), get('onlineRate').textContent);
        const arcs = health.querySelectorAll('.arc');
        health.querySelectorAll('.measure b').forEach((label,i) => {
            const [count,size] = measures[i];
            setText(label, num(count) + ' / ' + num(size));
            arcs[i].setAttribute('stroke-dasharray', (size ? 100*count/size : 0) + ' 100');
        });
        ranking.update(targets, history.series.at(-1).total);
        showAlerts(get('alerts'), get('notice'), history, t);
    }

    // 展开时冻结下层交互，避免 Tab 键落到不可见的设备卡片。返回时恢复入口焦点。
    let summaryTrigger, mapDirty = false;
    function showSummary(visible, trigger) {
        if (!snapshot) return;
        get('summary').hidden = !visible;
        if (!visible) timeline.collapse();
        box.inert = visible;
        box.hidden = visible;
        box.previousElementSibling.inert = visible;
        get('notice').inert = visible;
        for (const id of ['overview', 'notice']) get(id).setAttribute('aria-expanded', String(visible));
        if (visible) {
            updateSummary();
            summaryTrigger = trigger;
            get('summary').scrollTop = 0;
            get('dismiss').focus();
        } else {
            draw(false);
            summaryTrigger?.focus({ preventScroll: true });
        }
    }
    get('notice').onclick = () => showSummary(true, get('notice'));
    get('overview').onclick = () => showSummary(get('summary').hidden, get('overview'));
    get('dismiss').onclick = () => showSummary(false);
    back.onclick = () => select(null);
    const onDeviceClick = event => {
        const node = event.target.closest('[data-device]');
        if (node) select(snapshot.devices[node.dataset.device].id);
    };
    root.addEventListener('click', onDeviceClick);
    box.onkeydown = (event) => {
        if (event.target.matches('.node') && (event.key === 'Enter' || event.key === ' ')) {
            event.preventDefault();
            select(snapshot.devices[event.target.dataset.device].id);
        }
    };
    get('maximize').onclick = toggle;
    get('close').onclick = close;
    // 窗口状态由各宿主维护，按钮图标和可访问名称跟随实际状态。
    function updateWindow(maximized) {
        const button = get('maximize');
        const name = maximized ? t.restore : t.maximize;
        if (button.title === name) return;
        button.title = name;
        button.setAttribute('aria-label', name);
        button.innerHTML = icon(maximized ? 'restore' : 'max');
    }
    updateWindow(false);

    // 数字和单位分开排版，概览仍可读取完整在线率。值未变时不重建内容。
    function metric(key, value, unit = '') {
        const box = get(key);
        if (box.textContent === String(value) + unit) return;
        box.textContent = value;
        if (unit) {
            const suffix = document.createElement('small');
            suffix.textContent = unit;
            box.append(suffix);
        }
    }

    // 仅满值使用绿色，避免无数据或四舍五入到满值时误报健康。
    function percentage(key, value) {
        const card = get(key).parentElement;
        const fill = (value ?? 0) + '%';
        const tone = value == null ? 'var(--dim)' : value === 100 ? 'var(--green)' : 'var(--yellow)';
        if (card.style.getPropertyValue('--fill') !== fill) card.style.setProperty('--fill', fill);
        if (card.style.getPropertyValue('--tone') !== tone) card.style.setProperty('--tone', tone);
        metric(key, value == null ? dash : value.toFixed(1), value == null ? '' : '%');
    }

    // 首帧消费入口标识。此后设备更名、顺序变化、最大化或定时刷新都不能覆盖用户选择。
    const receive = createGraphFrames();
    const painter = createGraphPainter(document, renderSnapshot);
    function update(frame) {
        const data = receive(frame);
        if (!data) {
            rateClock(null);
            return false;
        }
        const { devices, initialId, incremental } = data;
        // 在原始帧读取计时元数据，避免在重建每台设备和分支时复制。墙钟只用于图表、告警和日期展示。
        const elapsed = rateClock(frame);
        const now = Date.now();
        if (!snapshot) selected = initialId;
        if (!devices.some((d) => d.id === selected)) selected = null;
        // 系统时间回拨时重新建立计数基线，避免新时间轴复用旧帧和错误的速率增量。
        const resetClock = snapshot && now < snapshot.now;
        if (resetClock) {
            traces.clear();
            history.series.length = 0;
            history.windows.clear();
            history.active.clear();
            history.alerts.length = 0;
        }
        const previous = new Map(resetClock ? [] : snapshot?.devices.map((d) => [d.id, d]));
        snapshot = sample(devices, previous, elapsed, now, t);
        record(history, snapshot);
        history.affected = recordTimeline(traces, snapshot);
        // 指标帧已经按版本和设备、目标数量校验，沿用原布局，避免每秒重建全设备结构字符串。
        const key = incremental ? layoutKey : JSON.stringify(
            devices.map((d) => [d.id, d.name, d.plugin, d.targets.map((e) => [e.id, e.name, e.plugin])])
        );
        painter.update(key !== layoutKey);
        layoutKey = key;
        return true;
    }

    // 只在文档可见时更新 DOM。后台仍按实际时间完成速率、历史、告警与时间线的计算，切回时不补排旧帧。
    function renderSnapshot(changed) {
        const { devices, targets, average, now } = snapshot;
        draw(changed, changed);
        if (changed && selected) revealRow();
        root.querySelector('header time').textContent = clock(now, true);
        const total = devices.reduce((sum, d) => sum + d.points, 0);
        const rates = devices.filter((d) => d.running && d.frequency).map((d) => d.frequency);
        const unit = english ? '' : t.count;
        metric('collector', num(devices.length), unit);
        metric('target', num(targets.length), unit);
        metric('total', num(total));
        const frequency = rates.length ? Number((rates.reduce((a, b) => a + b, 0) / rates.length).toFixed(3)) : 0;
        metric('frequency', frequency || dash, frequency ? 'Hz' : '');
        const all = [...devices, ...targets];
        const online = all.reduce((sum, device) => sum + (device.state === 0 ? 1 : 0), 0);
        percentage('average', average);
        percentage('onlineRate', all.length ? (100 * online) / all.length : null);
        snapshot.online = online;
        if (!get('summary').hidden) updateSummary();
    }
    // Blazor 移除组件时也可能没有 close 事件，宿主可主动解除尺寸监听。
    return {
        update, updateWindow,
        // 只传递数据基线，不保留 DOM、回调和旧视图实例。
        capture: () => ({ snapshot, selected, rateClock, history, traces, preferences: timeline.preferences() }),
        dispose() {
            root.removeEventListener('click', onDeviceClick);
            painter.dispose();
            viewport?.dispose();
            trends.dispose();
            timeline.dispose();
            ranking.dispose();
            collectors.dispose();
            forwarders.dispose();
            observer.disconnect();
            themeObserver.disconnect();
        }
    };
}

// 浏览器使用原生模态层限制焦点，Escape 与按钮共用关闭回调；页面销毁时解除尺寸观察。
export function openDialog(dialog, surface, labels, callback) {
    dialog.showModal();
    const view = createView(
        surface,
        labels,
        () => view.updateWindow(dialog.classList.toggle('maximized')),
        () => dialog.close()
    );
    return bindGraphDialog(dialog, view, callback, document);
}

// 宿主调用与原生关闭事件可能交错，先停止渲染再通知宿主，每个窗口只解除一次全局监听。
function bindGraphDialog(dialog, view, callback, page) {
    // 即使掉线很短、恰好没有未完成的互操作，也在连接恢复后主动申请完整结构。
    const reconnect = page.getElementById('components-reconnect-modal');
    const resync = event => {
        if (dialog.open && event.detail?.state === 'hide')
            callback.invokeMethodAsync('ResyncAsync').catch(() => {});
    };
    reconnect?.addEventListener('components-reconnect-state-changed', resync);
    const { dispose, update } = view;
    let closed = false;
    // 对话框存续期间保持原采样节奏，切到后台也要记录趋势和告警。只有连接中断后需单独探测。
    view.isOpen = () => !closed && dialog.open;
    view.update = frame => view.isOpen() && update(frame);
    const close = () => {
        view.dispose();
        callback.invokeMethodAsync('CloseAsync').catch(() => {});
    };
    view.dispose = () => {
        if (closed) return;
        closed = true;
        reconnect?.removeEventListener('components-reconnect-state-changed', resync);
        dialog.removeEventListener('close', close);
        dispose();
    };
    dialog.addEventListener('close', close, { once: true });
    return view;
}

// 桌面窗口通过 WebView2 消息桥使用同一渲染器，页面只发送约定的窗口指令和数据重同步请求。
export function openWindow(surface) {
    const host = window.chrome.webview;
    let view;
    host.addEventListener('message', ({ data }) => {
        if (data.theme) document.documentElement.dataset.theme = data.theme;
        if (data.labels) {
            // WPF 可能多次下发词条。新视图复用同一个 ShadowRoot，重建前先释放旧的全局监听。
            const retained = view?.capture();
            view?.dispose();
            view = createView(
                surface,
                data.labels,
                () => host.postMessage('toggle'),
                () => host.postMessage('close'),
                retained
            );
        } else if (view) {
            if (typeof data.maximized === 'boolean') view.updateWindow(data.maximized);
            // 超时探测只确认文档仍可处理消息，不读取设备。确认必须带原序号，主机忽略迟到回复。
            if (data.probe != null) host.postMessage('ack:' + data.probe);
            if (data.data) {
                if (!view.update(data.data)) host.postMessage('resync');
                else if (data.data.sequence != null) host.postMessage('ack:' + data.data.sequence);
            }
        }
    });
    document.addEventListener('keydown', (event) => {
        if (event.key === 'Escape') host.postMessage('close');
    });
    host.postMessage('ready');
}
