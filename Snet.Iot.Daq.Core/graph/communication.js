// WPF WebView2 和 Web 共用同一套离线图谱。宿主负责主题、数据采样和窗口控制。
const styles = `
:host {
    display:block;height:100%;overflow:hidden;color-scheme:dark;
    --bg:#071323;--panel:#102136;--tile:#132b43;--grid:#233c54;--text:#eff7ff;--dim:#a0b7cd;
    --cyan:#48caff;--green:#33e5ad;--yellow:#ffd062;--red:#ff8585;
    --plot-a:#48caff;--plot-b:#689fff;--plot-c:#ffd062;--plot-d:#c89aff;
    color:var(--text);background:var(--bg);font:16px "Segoe UI","Microsoft YaHei UI",sans-serif;
    font-variant-numeric:tabular-nums;
}
:host([data-theme="light"]) {
    color-scheme:light;--bg:#ebf2f9;--panel:#fff;--tile:#f1f7fd;--grid:#d6e3ef;--text:#112c47;--dim:#526f89;
    --cyan:#0075b8;--green:#007b60;--yellow:#a66700;--red:#c63d49;
    --plot-a:#007ac4;--plot-b:#2662e7;--plot-c:#aa6900;--plot-d:#8558c5;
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
small,.hint{font-weight:400;color:var(--dim);font-size:14px}
h2 button{flex:none;padding:5px 10px;font-size:15px;color:var(--cyan);font-weight:500}
h2 button:last-child,.hint,h2 b{margin-left:auto}
.clip,td,th,td button,.legend span{display:block;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.metrics,#status{grid-column:1/-1}
/* 指标栏共用一层背景，图标与标题同行，数值和单位按基线对齐。 */
.metrics{display:grid;grid-template-columns:repeat(6,minmax(0,1fr));align-items:center;
    background:linear-gradient(105deg,color-mix(in srgb,var(--cyan) 4%,var(--panel)),var(--panel) 55%)}
.tile{position:relative;min-width:0;padding:0 28px;color:var(--dim);font-size:15px}
.tile+.tile:before{content:"";position:absolute;left:0;inset-block:2px;width:1px;
    background:linear-gradient(transparent,var(--grid) 25% 75%,transparent)}
.tile span{display:flex;align-items:center;gap:8px;line-height:20px}
.tile .icon{width:19px;height:19px;color:var(--cyan)}
.tile b{display:block;margin-top:6px;white-space:nowrap;color:var(--text);font:600 29px/1.1 "Segoe UI",sans-serif;
    font-variant-numeric:tabular-nums}
.tile small{font-size:15px;font-weight:500;margin-left:6px}
#average.healthy,#onlineRate.healthy{color:var(--green)}
#average small,#onlineRate small{color:inherit;margin-left:2px}
#topology{position:relative}
#map{flex:1;min-height:0;overflow:auto;background:radial-gradient(ellipse at 50% 57%,color-mix(in srgb,var(--cyan) 9%,transparent),transparent 72%),
 radial-gradient(circle at center,color-mix(in srgb,var(--dim) 30%,transparent) 1px,transparent 1.2px) center/26px 26px}
#map>svg{display:block;width:100%;min-height:100%;fill:var(--text)}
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
.machine-role,.transfer-info>div{display:flex;align-items:center;gap:8px}
.machine-role .icon,.transfer-info .icon{width:21px;height:21px;color:var(--cyan)}
.source .machine-role .icon{color:var(--green)}
.transfer-info .speed{color:var(--cyan);font-size:40px;font-weight:600;line-height:48px}
.transfer-info .throughput{align-items:baseline;font-size:18px;margin-bottom:56px}
.transfer-info .valid{color:var(--text);font-weight:600}
.node-mark{color:var(--state);pointer-events:none}
/* 小机架的柱形仅指示转发活动，实际速率以旁边的读数为准。 */
.rate-bars{fill:var(--dim)}
.rate-bars rect{transform:scaleY(.2)}
.energized .rate-bars,.energized .rate-number{fill:var(--cyan)}
.rate-number{font-size:22px;font-weight:600}
.fx{display:none}
@media(prefers-reduced-motion:no-preference){
    /* 仅有实际流量时才启动小机架的投影和速率柱，避免空闲时误示传输。 */
    .energized .rate-bars rect{animation:level 1s ease-in-out infinite alternate}
    .energized .fx{display:inline}
    .energized .scan{animation:sweep 2.8s ease-in-out infinite}
    .energized .orbit{animation:rotate 4s linear infinite}
    .energized .hologram{animation:hoverCube 3.2s ease-in-out infinite}
    .energized .packet{animation:send 2.4s ease-in-out infinite}
    .energized .rail{animation:travel 3.6s linear infinite}
}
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
.chart{flex:1;min-height:0;display:flex;flex-direction:column;padding:0 14px 10px;color:var(--dim)}
.chart svg{display:block;flex:1;width:100%;min-height:0}
h2 b{color:var(--plot-a);font-size:19px;white-space:nowrap}
#qualityValue{color:var(--plot-b)}
.legend{display:flex;justify-content:center;gap:12px;font-size:14px}
.legend span:before{content:"";display:inline-block;background:var(--tone);width:10px;height:10px;border-radius:3px;margin-right:6px}
.scroll{min-height:0;overflow:auto}
.empty{height:100%;justify-content:center;color:var(--dim)}
#notice{background:color-mix(in srgb,var(--tone) 9%,transparent);color:var(--tone);padding:10px 16px;border-radius:9px}
#notice{margin:8px 21px 12px;height:48px;flex:none;text-align:left}
#notice:hover{box-shadow:inset 0 0 0 1px var(--tone)}
time{white-space:nowrap}
#notice time,.alert time{margin-left:auto;color:var(--dim);font-size:14px}
/* 概览与拓扑共用主面板。分隔线区分统计区和明细区，不叠加卡片背景。 */
#summary{position:absolute;inset:0;display:grid;grid-template-columns:1.08fr 1fr;
    grid-template-rows:56px minmax(0,1.12fr) minmax(0,1fr);background:var(--panel);overflow:auto}
#summary>h2{grid-column:1/-1;border-bottom:1px solid var(--grid)}
#summary section{display:flex;flex-direction:column;min-height:0;min-width:0;padding:10px 22px 14px}
#summary section:nth-of-type(even){border-left:1px solid var(--grid)}
#summary section:nth-of-type(n+3){border-top:1px solid var(--grid)}
#summary section h2{font-size:16px;padding:0;min-height:32px;margin-bottom:5px}
#summary section .icon,#overview .icon,#dismiss .icon{width:18px;height:18px;color:var(--cyan)}
#summary section h2 small{margin-left:auto}
#summary .scroll{flex:1}
#overview,#dismiss{margin-left:auto;color:var(--cyan);gap:6px;font-size:15px}
#overview{margin-left:0;background:var(--tile)}
#overview:hover{background:var(--grid)}
#topology>h2 #back{margin-left:auto}
#hint[hidden]+#back[hidden]+#overview{margin-left:auto}
#distribution{display:grid;align-content:space-evenly;gap:5px}
.band,.rank{display:grid;grid-template-columns:110px 1fr 54px 68px;gap:10px;align-items:center;font-size:14px}
.band span,.rank span,.states span{color:var(--dim)}
.band b,.band span,.rank strong{text-align:right;font-variant-numeric:tabular-nums}
.band i,.rank i{display:block;height:6px;background:var(--grid);border-radius:6px;overflow:hidden}
.band i:before,.rank i:before{content:"";display:block;width:var(--value);height:100%;border-radius:inherit;background:var(--tone)}
#online{display:flex;align-items:center;justify-content:space-around;gap:20px}
.ring{display:grid;place-content:center;text-align:center;flex:none;position:relative;width:120px;aspect-ratio:1;
    border-radius:50%;background:var(--segments)}
.ring:before{content:"";position:absolute;inset:7px;border-radius:50%;background:var(--panel);box-shadow:inset 0 0 0 5px var(--panel),inset 0 0 0 6px var(--grid)}
.ring b,.ring span{position:relative;font-size:23px}
.ring span{font-size:13px;color:var(--dim)}
.states{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:16px 20px}
.states div{display:grid;grid-template-columns:auto 1fr;gap:3px 8px;align-items:baseline}
.states label{grid-column:1/-1;color:var(--dim);font-size:14px}
.states label:before{content:"";display:inline-block;width:7px;height:7px;border-radius:50%;background:var(--tone);margin-right:7px}
.states b{font-size:20px}
.states span{font-size:13px}
.rank{grid-template-columns:25px minmax(70px,1fr) 1.3fr 98px;min-height:39px}
.rank span{text-align:left;font:14px Consolas,monospace}
.rank strong{font-size:15px;font-weight:500}
.rank i:before{background:linear-gradient(90deg,var(--plot-b),var(--cyan))}
.alert{position:relative;display:flex;align-items:center;gap:12px;padding:9px 0 9px 3px;min-height:40px;font-size:15px}
.alert:before{content:"";width:8px;height:8px;flex:none;border-radius:50%;background:var(--tone);box-shadow:0 0 0 3px color-mix(in srgb,var(--tone) 14%,transparent)}
.alert:not(:last-child):after{content:"";position:absolute;left:6px;top:calc(50% + 8px);height:calc(100% - 16px);border-left:1px solid var(--grid)}
.alert b{color:var(--tone);font-weight:500}
.alert span{color:var(--tone);font-size:14px;flex:none;white-space:nowrap;font-variant-numeric:tabular-nums}
.alert time{font-size:13px}
#alerts .empty .icon{color:var(--green);width:25px;height:25px}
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
.compact header{position:sticky;top:0;z-index:3;background:var(--bg)}
.compact main{flex:none;grid-template-columns:minmax(0,1fr);grid-template-rows:auto 460px auto auto;gap:12px;padding:12px}
.compact .metrics{grid-template-columns:repeat(3,1fr);row-gap:16px;padding:16px 0}
.compact aside{grid-template-columns:1fr 1fr;grid-template-rows:230px;gap:12px}
.compact .tile{padding:0 18px}
.compact:not(.narrow) .tile:nth-child(3n+1):before,.narrow .tile:nth-child(odd):before{display:none}
.compact .tile b{font-size:23px}
.compact .ring{width:100px} .compact .states{gap:6px 12px} .compact .band{grid-template-columns:95px 1fr 40px 55px;gap:6px}
.compact #summary{grid-template-rows:50px repeat(2,197px)}
.narrow main{grid-template-rows:auto 350px auto auto}
.narrow header{gap:8px;padding:0 12px;height:55px}
.narrow strong{font-size:17px}.narrow.english header time{display:none}.narrow nav{margin-left:auto}
.narrow code,.narrow .live-label,.narrow .hint,.narrow header>.logo{display:none}
.narrow header time{margin-left:auto;max-width:92px;white-space:normal;font-size:13px;letter-spacing:0}
.narrow .metrics{grid-template-columns:repeat(2,1fr)}
.narrow aside{grid-template-columns:1fr;grid-template-rows:repeat(2,215px)}
.narrow h2{padding:0 12px;gap:6px;font-size:16px}
.narrow h2 b{font-size:16px}
.narrow #map>svg{min-width:0}
.narrow #summary{grid-template-columns:1fr;grid-template-rows:50px repeat(4,192px);padding:0}
.narrow #summary section:nth-of-type(even){border-left:0;border-top:1px solid var(--grid)}
.narrow #summary>h2{position:sticky;top:0;z-index:1;background:var(--panel)}
.narrow #topology>h2{flex-wrap:wrap;min-height:52px;padding-block:6px}
.narrow #topology>h2 #caption{max-width:100%}
.narrow #overview{margin-left:auto}
.narrow #topology>h2 button{padding:4px;font-size:14px}
.narrow #notice{margin:6px 10px 10px;padding:6px;font-size:14px}
.narrow .tile{padding:0 14px;font-size:14px}
`;
// 图标以 32×32 为基准。面板与图谱使用同一套轮廓，不依赖宿主的图标库或网络字体。
const icons = {
    device: 'M5 4h22v17H5zM16 21v6M10 27h12',
    power: 'M16 3v12M9 7a12 12 0 1 0 14 0',
    clock: 'M16 3a13 13 0 1 0 .01 0M16 9v8l5 3',
    history: 'M4 14a12 12 0 1 1 2 9M4 6v8h8M16 10v7l5 3',
    topology: 'M11 3h10v8H11zM16 11v6M7 22v-5h18v5M2 22h10v7H2zM20 22h10v7H20z',
    overview: 'M4 4h9v13H4zM19 4h9v7h-9zM4 23h9v5H4zM19 17h9v11h-9z',
    trend: 'M4 4v24h24M8 20l7-8 5 4 8-10M21 6h7v7',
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
const lines = ['var(--plot-a)', 'var(--plot-b)', 'var(--plot-c)', 'var(--plot-d)'];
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

// 初始化静态面板和表头，后续刷新只更新动态区域。
function layout(t) {
    // 默认保留完整的链路画布，分布、排行与告警历史按需在原位展开。
    const panel = (name, id, symbol, hint = '') =>
        `<section><h2 title="${hint}">${icon(symbol)}${name}<small></small></h2><div id="${id}" class="scroll"></div></section>`;
    const trend = (key, label) => `<section class="panel" title="${t.trendHint}">
        <h2>${icon(key === 'quality' ? 'check' : 'trend')}${label}<small>${t.recent}</small><b id="${key}Value"></b></h2>
        <div id="${key}Trend" class="chart"></div></section>`;
    const metrics = ['collector', 'target', 'total', 'average', 'frequency', 'onlineRate']
        .map((key, i) => `<div class="tile">
            <span>${icon(['chip', 'send', 'layers', 'check', 'wave', 'link'][i])}${t[key]}</span>
            <b id="${key}"></b></div>`)
        .join('');
    return `<style>${styles}</style><div id="screen">
        <header><img class="logo" alt=""/><strong>${t.title}</strong><code>SNET / DAQ</code>
            <span class="live-label">${t.realtime}</span><time></time>
            <nav><button id="maximize"></button><button id="close" title="${t.close}" aria-label="${t.close}">${icon('close')}</button></nav>
        </header>
        <main><section class="panel metrics" aria-label="${t.overview}">${metrics}</section>
        <section class="panel" id="topology">
            <h2>${icon('topology')}<span class="clip" id="caption"></span><small class="hint" id="hint">${t.hint}</small>
                <button id="back" hidden>${icon('arrow')}${t.back}</button>
                <button id="overview" aria-controls="summary" aria-expanded="false">${icon('overview')}${t.overview}</button></h2>
            <div id="map"></div>
            <button id="notice" aria-controls="summary" aria-expanded="false"></button>
            <div id="summary" hidden>
                <h2>${icon('overview')}${t.overview}<button id="dismiss">${icon('arrow')}${t.topology}</button></h2>
                ${panel(t.distribution, 'distribution', 'layers', t.bandHint)}
                ${panel(t.online, 'online', 'link')}
                ${panel(t.rank, 'ranking', 'wave', t.rateHint)}
                ${panel(t.history, 'alerts', 'bell')}
            </div>
        </section>
        <aside>${trend('quality', t.quality)}${trend('rate', t.rateTrend)}</aside>
        <div id="status">${statusTable(t, true)}${statusTable(t, false)}</div>
        </main></div>`;
}

// 每条分支独立计算成功发送速率。多台采集设备共用同一个配置时，总览只创建一个目标节点，汇总其所有来源。
function sample(devices, previous, elapsed, now, t) {
    const targets = new Map();
    const alarms = new Map();
    // 只检查上帧仍告警的对象。缺少样本、停机、删除和暂停都不能作为恢复依据。
    const recovered = new Set();
    const alarm = (key, name, message, severity = 3, time = now) => alarms.set(key, { name, message, severity, now: time });
    // 仅计算已收到结果的逻辑点；首批数据尚未处理完时，未上报点既不算失败也不触发告警。
    for (const d of devices) {
        d.quality = d.valid == null || !d.sampled ? null : (100 * d.valid) / d.sampled;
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
            d.state = d.sampled ? 0 : 1;
            d.status = d.sampled ? t.running : t.unknown;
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
        d.branches = new Map();
        for (const edge of d.targets) {
            d.branches.set(edge.id, edge);
            const old = last?.branches.get(edge.id);
            edge.rate =
                !d.running || failed || d.blocked
                    ? 0
                    : old && last.running && edge.sent >= old.sent && elapsed > 0
                      ? (edge.sent - old.sent) / elapsed
                      : null;
            edge.live = d.running && !failed && !d.blocked && edge.success === true && d.valid > 0;
            edge.state = !d.running || failed ? 1 : d.blocked ? 2 : edge.success === false ? 3 : edge.success ? 0 : 1;
            edge.status = !d.running || failed
                ? (failed ? t.waiting : t.stopped)
                : d.blocked
                  ? t.paused
                  : edge.success == null
                    ? t.waiting
                    : edge.success
                      ? t.connected
                      : t.failed;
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
            if (edge.rate != null) target.rate = (target.rate ?? 0) + edge.rate;
            target.updated = Math.max(target.updated, edge.updated);
            if (!failed && edge.since && (!target.since || edge.since < target.since)) target.since = edge.since;
            if (edge.state === 0 && old?.state === 3)
                recovered.add('failed:' + JSON.stringify([d.id, edge.id]));
            if (edge.state === 0 && old?.delay >= latencyLimitMs && edge.delay < latencyLimitMs)
                recovered.add('slow:' + edge.id);
            if (edge.state === 3)
                alarm('failed:' + JSON.stringify([d.id, edge.id]), d.name + ' → ' + edge.name, t.failed);
            // 按插件调用完成耗时判断高延迟，阈值为一秒，不把消息间隔误当作网络时延。
            if (edge.state === 0 && edge.delay >= latencyLimitMs) alarm('slow:' + edge.id, edge.name, t.slow);
        }
    }
    for (const target of targets.values()) {
        // 共享目标有任一分支失败时显示故障，避免被最后一条成功连接掩盖。
        const chosen =
            target.edges.find((e) => e.state === 3) ??
            target.edges.find((e) => e.state === 2) ??
            target.edges.find((e) => e.state === 0) ??
            target.edges.find((e) => e.status === t.waiting) ??
            target.edges[0];
        target.state = chosen.state;
        target.status = chosen.status;
        target.uptime = target.since ? Math.max(0, Math.floor((now - target.since) / 1000)) : 0;
    }
    const active = devices.filter((d) => d.quality != null);
    const average = active.length ? active.reduce((sum, d) => sum + d.quality, 0) / active.length : null;
    return { devices, targets: [...targets.values()], alarms, recovered, average, now };
}

// 保留最近半小时的观测，趋势按十秒分桶，吞吐波动使用相邻两个五秒窗口。
// 每秒只判断一次，低流量、刚启动和停机时不以正常的零值触发波动告警。
function record(history, snapshot) {
    const { now, targets, alarms, recovered, average } = snapshot;
    const rates = new Map();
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
            if (before >= 10 && Math.abs(after - before) >= before * 0.5)
                alarms.set('swing:' + target.id, {
                    name: target.name,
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
        rates.set(target.id, target.rate);
    }
    for (const key of history.windows.keys()) if (!rates.has(key)) history.windows.delete(key);
    // 恢复只进入历史，不占用实时告警数。共享目标仍有慢分支时不提前报恢复。
    for (const [key, previous] of history.active) {
        if (alarms.has(key) || !recovered.has(key)) continue;
        // 用恢复的对象命名，避免在绿色记录中继续显示“重连中”或“转发失败”。
        const kind = key.slice(0, key.indexOf(':'));
        const message = kind === 'plugin' ? history.t.plugin : kind === 'bad' ? history.t.quality
            : kind === 'swing' ? history.t.rate : history.t.forwarding;
        history.alerts.unshift({
            name: previous.name, message, severity: 0, now,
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
    // 前两帧分别建立质量与速率基线，始终保留一个实时尾点。
    // 历史点每十秒固化一次，避免刚打开时同一时间桶里的连续样本反复覆盖，图表只剩一个点。
    const list = history.series;
    const point = { now, average, rates };
    if (list.length >= 3 && list.at(-1).now - list.at(-2).now < 10000)
        list[list.length - 1] = point;
    else list.push(point);
    while (list.length > 183 || now - list[0].now > 1800000) list.shift();
}

// 坐标取自真实采样时间，断开时不连接缺失值。只有一个观测时只画一个点。
function trend(history, targets) {
    const rows = history.series;
    const quality = !targets;
    const series = quality ? [rows.map((s) => s.average)] : targets.map((d) => rows.map((s) => s.rates.get(d.id)));
    const values = series.flat().filter((v) => v != null);
    if (!values.length) return `<div class="empty">${history.t.noData}</div>`;
    const max = quality ? 100 : Math.ceil((Math.max(1, ...values) * 1.12) / 4) * 4;
    const min = quality ? Math.min(99, Math.floor(Math.min(...values))) : 0;
    const h = quality || targets.length === 1 ? 113 : 94;
    const areaId = quality ? 'qualityArea' : 'rateArea';
    const mainColor = quality ? lines[1] : lines[0];
    const start = rows[0].now;
    const span = Math.max(0, rows.at(-1).now - start);
    const position = (fraction) => 59 + 365 * fraction;
    const x = (i) => position(span ? (rows[i].now - start) / span : 0);
    const y = (v) => 10 + (h * (max - v)) / (max - min);
    const legend = quality || targets.length === 1
        ? ''
        : `<div class="legend">${targets.map((d, i) => `<span title="${escape(d.name)}" style="--tone:${lines[i]}">${escape(d.name)}</span>`).join('')}</div>`;
    // 首帧和实时尾点可能紧邻固定采样点。刻度按时间范围等分，曲线仍按真实时间定位。
    // 不足一秒时只显示起点，避免相邻刻度显示相同的分秒。
    const tickCount = Math.min(5, rows.length, Math.floor(span / 1000) + 1);
    const axisTime = (ms) => (span < 240000 ? clock(ms).slice(3) : clock(ms).slice(0, 5));
    const axes = Array.from({ length: 5 }, (_, i) => {
        const value = max - ((max - min) * i) / 4;
        const fraction = i / Math.max(1, tickCount - 1);
        return (
            `<path d="M58 ${y(value)}H425" stroke="var(--grid)"/>
            <text x="50" y="${y(value) + 4}" text-anchor="end">${quality ? pct(value) : num(Math.round(value))}</text>` +
            (i < tickCount
                ? `<text x="${position(fraction)}" y="${h + 30}" text-anchor="middle">${axisTime(start + span * fraction)}</text>`
                : '')
        );
    }).join('');
    const curves = series
        .map((list, i) => {
            const color = quality ? mainColor : lines[i];
            let path = '',
                dots = '';
            list.forEach((v, j) => {
                if (v == null) return;
                const px = x(j),
                    py = y(v);
                path += (list[j - 1] == null ? 'M' : 'L') + px + ' ' + py;
                if (j % Math.ceil(list.length / 10) === 0 || j === list.length - 1)
                    dots += `<circle cx="${px}" cy="${py}" r="3" fill="white" stroke="${color}"><title>${clock(rows[j].now)} · ${quality ? pct(v) : rate(v)}</title></circle>`;
            });
            const area =
                series.length === 1 && path && !path.slice(1).includes('M')
                    ? `<path fill="url(#${areaId})" d="${path}V${h + 10}H${x(list.findIndex((v) => v != null))}Z"/>`
                    : '';
            return (
                area +
                `<path d="${path}" stroke="${color}" fill="none" stroke-width="2.4"/>${dots}`
            );
        })
        .join('');
    return (
        legend +
        `<svg viewBox="0 0 450 ${h + 35}" fill="currentColor" font-size="13"><defs><linearGradient id="${areaId}" x2="0" y2="1"><stop stop-color="${mainColor}" stop-opacity=".3"/><stop offset="1" stop-color="${mainColor}" stop-opacity=".02"/></linearGradient></defs>
        ${axes}${curves}</svg>`
    );
}

// 分档条按全部点位计算，未采集点单列，零点位时不生成无效比例。
function distribution(items, total) {
    return items.map(([name, count, color]) => {
        const share = total ? 100 * count / total : 0;
        return `<div class="band">${escape(name)}<i style="--tone:${color};--value:${share}%"></i>
            <b>${num(count)}</b><span>${pct(share)}</span></div>`;
    }).join('');
}

// 在线率保留一个环图，右侧按运行状态列出设备数量和占比。
function availability(items, total, value, label) {
    let start = 0;
    const parts = [], states = [];
    for (const [name, count, color] of items) {
        const share = total ? 100 * count / total : 0;
        parts.push(`${color} ${start}% ${start + share}%`);
        start += share;
        states.push(`<div style="--tone:${color}"><label>${escape(name)}</label>
            <b>${num(count)}</b><span>${pct(share)}</span></div>`);
    }
    return `<div class="ring" style="--segments:conic-gradient(${parts.join(',')},var(--grid) 0)">
        <b>${value}</b><span>${label}</span></div><div class="states">${states.join('')}</div>`;
}

// 排行条使用最高实际吞吐量作基准，零速率不补最小宽度。
function ranking(targets, t) {
    const top = targets[0]?.rate || 1;
    return targets.map((d, i) => `<div class="rank"><span>${pad(i + 1)}</span>
        <b class="clip" title="${escape(d.name)}">${escape(d.name)}</b>
        <i style="--value:${100 * (d.rate ?? 0) / top}%"></i><strong>${rate(d.rate)}</strong></div>`).join('')
        || `<div class="empty">${t.empty}</div>`;
}

// 本窗口最近十条告警，持续异常只入列一次，恢复后再次发生才追加。
function showAlerts(box, notice, history, t) {
    // 主视图固定一行，完整记录在运行概览中滚动查看，告警到达时不挤压图谱。
    const events = history.alerts;
    let latest;
    for (const alarm of history.active.values()) {
        if (!latest || alarm.now >= latest.now) latest = alarm;
    }
    notice.style.setProperty('--tone', latest ? colors[latest.severity] : colors[0]);
    notice.innerHTML = latest
        ? `<b class="clip">${t.alerts} (${history.active.size}) · ${escape(latest.name)} ${latest.message}</b><time>${clock(latest.now)}</time>`
        : icon('check') + t.ok;
    if (box.closest('[hidden]')) return;
    box.previousElementSibling.querySelector('small').textContent = num(events.length);
    if (!events.length) {
        box.innerHTML = `<div class="empty">${icon('check')}${t.ok}</div>`;
        return;
    }
    box.innerHTML = events
        .map((event) => {
            const text = escape(event.name) + ' ' + event.message;
            const recovery = event.elapsed == null ? '' : t.recovered + ' ' + duration(event.elapsed, t);
            return `<div class="alert" style="--tone:${colors[event.severity]}" title="${text} ${recovery}">
            <b class="clip">${text}</b>${recovery ? '<span>' + recovery + '</span>' : ''}<time>${clock(event.now)}</time></div>`;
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

// 五根柱形以各自的中心线伸缩。模板只生成一次，采样更新时仅替换读数。
const compactRate = `<g class="rate-bars" transform="translate(-24 15)" aria-hidden="true">
    ${[0, 3, 1, 4, 2].map((phase, i) =>
        `<rect x="${i * 5}" y="-9" width="3" height="18" rx="1.5" style="animation-delay:-${phase * .32}s"/>`).join('')}
</g><text class="rate-reading" x="7" y="22" font-size="15" fill="var(--dim)"><tspan class="rate-number"></tspan><tspan> msg/s</tspan></text>`;

// 设备只有一条链路时展示大图，分支较多时复用同一机架图元和紧凑的状态标签。
function machine(device, x, y, index, source, large, single, t) {
    const clickable = source && !single;
    const role = clickable ? `role="button" tabindex="0" data-device="${index}" aria-label="${escape(device.name)}"` : '';
    const model = source ? '#plc' : '#rack';
    // 紧凑采集端保留原有角标，转发端把状态符号并入标签，为机架投影留出空间。
    const cornerMark = source && !large;
    const symbol = `<path class="status-symbol" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/>`;
    const heading = `<div xmlns="http://www.w3.org/1999/xhtml" class="node-heading">
        <span class="name clip"></span><span class="node-status">
            ${!cornerMark ? `<svg width="17" height="17" viewBox="-12 -12 24 24" aria-hidden="true">
                <circle r="10" fill="none" stroke="currentColor" stroke-width="1.6"/>${symbol}</svg>` : ''}
            <span class="status-label"></span>
        </span>
    </div>`;
    const body = large
        ? `<g class="hardware" transform="translate(0 7)"><use href="${model}"/>${source ? collectorEffects : forwarderEffects}</g>
            <foreignObject x="-158" y="88" width="316" height="61">
                <div xmlns="http://www.w3.org/1999/xhtml" class="machine-info">
                    ${heading}<div class="machine-role">${icon(source ? 'chip' : 'send')}${source ? t.collector : t.target}</div>
                </div>
            </foreignObject>`
        : `<g class="hardware" transform="translate(-82 ${source ? 10 : 7}) scale(.30)">
                <use href="${model}"/>${source ? '' : forwarderEffects}
            </g>
            <foreignObject x="-24" y="${source ? -27 : -29}" width="155" height="28">${heading}</foreignObject>
            ${source ? `<g class="node-mark" transform="translate(-54 28)" aria-hidden="true">
                <circle r="11" fill="var(--panel)" stroke="var(--panel)" stroke-width="3"/>
                <circle r="11" fill="currentColor" fill-opacity=".18"/>${symbol}
            </g>
            <text class="value" x="-24" y="21" font-size="16" fill="var(--dim)"></text>` : compactRate}`;
    const w = large ? 166 : 138, h = large ? 152 : 41;
    return `<g class="${source ? 'source' : 'destination'}${clickable ? ' node' : ''}" transform="translate(${x} ${y})"
        text-anchor="${large ? 'middle' : 'start'}" ${role}>
        <title>${escape(device.name)} · ${escape(device.plugin)}</title>
        <rect class="hit" x="${-w}" y="${-h}" width="${2*w}" height="${2*h}" rx="12" fill="transparent"/>
        ${body}</g>`;
}

// 轨道、光尾和脉冲共用一条路径，弯曲分支也能贴合轨道。每个图谱的标识仅在自身 Shadow DOM 内使用。
function channel(from, to, x, y, end, last, pair) {
    const mid = (x + end) / 2;
    const id = `route-${from}-${to}`;
    const route = `M${x} ${y}C${mid} ${y} ${mid} ${last} ${end} ${last}`;
    // 单链路使用横向渐变淡入底座，保留完整的脉冲通路。分支仍用小圆点标记连接位置。
    const port = (px, py) => `<circle cx="${px}" cy="${py}" r="4" fill="var(--panel)" stroke="currentColor" stroke-width="2"/>`;
    return `<g class="edge" data-from="${from}" data-to="${to}" fill="none">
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
function buildMap(box, sources, targets, single, t) {
    if (!sources.length) {
        box.innerHTML = `<div class="empty">${t.noDevices}</div>`;
        return;
    }
    const {width, height, large, pair, sourceX, targetX, sourceY, targetY} = topologyLayout(sources.length, targets.length);
    const indices = new Map(targets.map((target, i) => [target.id, i]));
    const mid = width / 2, center = height / 2;
    let nodes = '', links = '';
    sources.forEach((device, i) => {
        nodes += machine(device, sourceX, sourceY(i), i, true, large, single, t);
        device.targets.forEach((edge, j) => {
            const x = sourceX + (large ? 130 : 140);
            const end = targetX - (pair ? 130 : 140);
            const y = sourceY(i) + (large ? 15 : 0);
            const last = targetY(indices.get(edge.id)) + (pair ? 15 : 0);
            links += channel(i, j, x, y, end, last, pair);
        });
    });
    nodes += targets.map((device, i) => machine(device, targetX, targetY(i), i, false, pair, single, t)).join('');
    if (!targets.length)
        nodes += `<text x="${targetX}" y="${center}" text-anchor="middle" fill="var(--dim)" font-size="20">${t.empty}</text>`;
    // 一对一链路集中展示转发指标，多目标时速率仍跟随各自的机架。
    if (pair)
        nodes += `<foreignObject x="${mid-166}" y="${center-84}" width="332" height="158">
            <div xmlns="http://www.w3.org/1999/xhtml" class="transfer-info">
                <div>${icon('send')}${t.forwarding}</div>
                <div class="throughput"><span class="speed"></span><span class="unit">msg/s</span></div>
                <div>${icon('layers')}${t.valid}<span class="valid"></span></div>
            </div>
        </foreignObject>`;
    box.innerHTML = `<svg viewBox="0 0 ${width} ${height}" style="height:${height === 338 ? '100%' : 'auto'}">${defs}${links}${nodes}</svg>`;
    box.scrollTop = single ? Math.max(0, (box.scrollHeight - box.clientHeight) / 2) : 0;
    box.scrollLeft = Math.max(0, (box.scrollWidth - box.clientWidth) / 2);
}

// 限制 SVG 文本占用宽度，避免紧凑节点的指标超出可用空间。
function fit(node, width) {
    node.removeAttribute('textLength');
    if (node.getComputedTextLength() > width) {
        node.setAttribute('lengthAdjust', 'spacingAndGlyphs');
        node.setAttribute('textLength', width);
    }
}

// 值相同则跳过 DOM 写入和文字宽度测量。
function setText(node, value, width) {
    if (node.textContent === value) return;
    node.textContent = value;
    if (width) fit(node, width);
}
// 仅更新测量值和边状态，避免重启动画和丢失当前焦点。
function refreshMap(box, sources, targets, t) {
    const speed = box.querySelector('.speed');
    if (speed) {
        const current = targets[0].rate;
        setText(speed, rateValue(current));
        const unit = box.querySelector('.unit');
        if (unit.hidden !== (current == null)) unit.hidden = current == null;
        setText(box.querySelector('.valid'), `${num(sources[0].valid)} / ${num(sources[0].points)}`);
    }
    // 保留完整的设备名称和参数供悬浮查看。
    function updateNode(g, device, value) {
        // 停机、等待和故障时不播放传输动画。状态未变时不重建图元或重启动画。
        if (g.dataset.state !== String(device.state)) {
            g.dataset.state = device.state;
            g.style.setProperty('--state', stateColors[device.state]);
            g.querySelector('.status-symbol').setAttribute('d', stateMarks[device.state]);
        }
        const reading = g.querySelector('.rate-reading');
        const active = device.state === 0 && (!reading || device.rate > 0);
        g.classList.toggle('energized', active);
        if (reading) {
            const number = reading.firstElementChild;
            const text = rateValue(device.rate);
            if (number.textContent !== text) {
                setText(number, text);
                reading.lastElementChild.style.display = device.rate == null ? 'none' : '';
                fit(reading, 124);
            }
        }
        setText(g.querySelector('.name'), device.name);
        setText(g.querySelector('.status-label'), device.status);
        setText(g.querySelector('title'), [device.name, device.plugin, device.status, value].filter(Boolean).join(' · '));
        const metric = g.querySelector('.value');
        if (metric) setText(metric, value, 155);
    }
    box.querySelectorAll('.source').forEach((g, i) => {
        const d = sources[i];
        updateNode(g, d, t.points + ' ' + num(d.points) + ' · ' + hz(d.frequency));
    });
    box.querySelectorAll('.destination').forEach((g, i) => {
        updateNode(g, targets[i], rate(targets[i].rate));
    });
    box.querySelectorAll('.edge').forEach((g) => {
        const source = sources[g.dataset.from];
        const edge = source.targets[g.dataset.to];
        g.classList.toggle('live', edge.live);
        g.classList.toggle('fail', edge.state === 3);
        g.classList.toggle('warning', edge.state === 2);
        if (!edge.live || g.dataset.hz === String(source.frequency)) return;
        g.dataset.hz = source.frequency;
        // 按实际路径长度计算时长。对数映射使低频和高频设备的流光都清晰可辨。
        const speed = 36 + Math.log2(1 + source.frequency) * 44;
        const duration = g.querySelector('defs path').getTotalLength() / speed;
        // 相邻分支错开起始相位，避免同频设备在交叉处同时闪动。延迟只影响起点，不改变流速。
        const phase = (Number(g.dataset.from) * 0.19 + Number(g.dataset.to) * 0.31) % 0.5;
        g.style.setProperty('--duration', duration.toFixed(2) + 's');
        g.style.setProperty('--delay', (-duration * phase).toFixed(2) + 's');
    });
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

// 表格仅在拓扑变化时替换行。刷新数值时保留键盘焦点以及两张表各自的滚动位置。
function refreshTable(panel, items, columns, selected, t, rebuild) {
    const source = columns === collectorColumns;
    const body = panel.querySelector('tbody');
    const keys = Object.keys(columns);
    if (rebuild) {
        body.replaceChildren();
        panel.querySelector('small').textContent = num(items.length);
        panel.querySelector('.empty').hidden = items.length !== 0;
    }
    items.forEach((d, i) => {
        const row = body.rows[i] ?? body.insertRow();
        if (source) row.dataset.device = i;
        row.classList.toggle('selected', source && selected?.id === d.id);
        row.classList.toggle('related', !source && !!selected?.branches.has(d.id));
        const peers = connections(source ? d.targets : d.edges, source);
        const values = {
            name: d.name, status: d.status, uptime: d.uptime ? duration(d.uptime, t) : dash, updated: clock(d.updated),
            [source ? 'target' : 'collector']: peers.text,
            ...(source ? { points: num(d.points), frequency: hz(d.frequency), quality: pct(d.quality) }
                : { rate: rate(d.rate) })
        };
        keys.forEach((key, j) => {
            const cell = row.cells[j] ?? row.insertCell();
            const content = values[key] || dash;
            const title = key === 'updated' ? clock(d.updated, true)
                : key === 'target' || key === 'collector' ? peers.title : content;
            if (key === 'status') cell.style.color = stateColors[d.state];
            if (key === 'quality') cell.style.color = d.quality == null ? '' : d.quality === 100 ? colors[0] : d.quality ? colors[2] : colors[3];
            if (cell.title === title) return;
            cell.title = title;
            if (key === 'name' && source) cell.innerHTML = `<button>${escape(content)}</button>`;
            else if (key === 'status') cell.innerHTML = `<i></i>${escape(content)}`;
            else cell.textContent = content;
        });
    });
}

// 每次打开创建独立的选择与趋势状态，Shadow DOM 隔离宿主页面主题。
function createView(surface, t, toggle, close) {
    // Web 读取外层页面的主题，WebView2 读取 WPF 写入的同名属性。只切换样式，不重建图谱。
    const syncTheme = () => {
        surface.dataset.theme = document.documentElement.dataset.theme === 'light' ? 'light' : 'dark';
    };
    syncTheme();
    const root = surface.attachShadow({ mode: 'open' });
    root.innerHTML = layout(t);
    // 桌面宿主提供离线资源，Web 复用站点已有的静态图标。
    root.querySelector('header .logo').src = surface.dataset.logo || '/images/nuget.png';
    const get = (id) => root.getElementById(id);
    const screen = get('screen'),
        box = get('map'),
        back = get('back');
    const english = /^[A-Za-z]/.test(t.title);
    screen.classList.toggle('english', english);
    const history = { series: [], windows: new Map(), active: new Map(), alerts: [], t };
    let snapshot, selected, layoutKey, lastTime;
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
        const sources = device ? [device] : devices;
        const ends = device ? device.targets : targets;
        // 概览和告警条属于全部设备。详情复用整块画布，返回时立即恢复最新告警。
        back.hidden = !device;
        get('overview').hidden = !!device;
        get('notice').hidden = !!device;
        if (!device) showAlerts(get('alerts'), get('notice'), history, t);
        get('hint').hidden = !!device || !sources.length;
        const title = device ? t.detail + ' · ' + device.name : t.topology;
        get('caption').textContent = title;
        get('caption').title = title;
        if (rebuild) buildMap(box, sources, ends, !!device, t);
        if (device && ends.length !== 1) {
            get('hint').hidden = false;
            get('hint').textContent = t.valid + ' ' + num(device.valid) + ' / ' + num(device.points);
        } else get('hint').textContent = t.hint;
        refreshMap(box, sources, ends, t);
        refreshTable(get('collectorTable'), devices, collectorColumns, device, t, resetTable);
        refreshTable(get('targetTable'), targets, forwarderColumns, device, t, resetTable);
    }

    // 只滚动表格容器，防止手机上进入详情后整个大屏跳到底部。
    function revealRow() {
        for (const row of [root.querySelector('.selected'), root.querySelector('.related')]) {
            if (!row) continue;
            const scroller = row.closest('.scroll');
            const header = row.closest('table').tHead.offsetHeight;
            scroller.scrollTop = Math.max(0, row.offsetTop - (scroller.clientHeight + header - row.offsetHeight) / 2);
        }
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
        const { devices, targets, ranked } = snapshot;
        const all = [...devices, ...targets];
        const total = devices.reduce((sum, device) => sum + device.points, 0);
        const bands = ['≥ 99.9%', '99 – 99.9%', '95 – 99%', '< 95%'].map((name, i) => [
            name,
            devices.reduce((sum, d) => sum + d.bands[i], 0),
            colors[i]
        ]);
        const unknown = total - bands.reduce((sum, b) => sum + b[1], 0);
        if (unknown > 0) bands.push([t.unknown, unknown, colors[4]]);
        get('distribution').innerHTML = distribution(bands, total);
        get('distribution').previousElementSibling.querySelector('small').textContent = t.total + '  ' + num(total);
        const states = [t.running, t.offline, t.warning, t.fault].map((name, i) => [
            name,
            all.filter((d) => d.state === i).length,
            stateColors[i]
        ]);
        get('online').innerHTML = availability(states, all.length, get('onlineRate').textContent, t.onlineRate);
        get('ranking').innerHTML = ranking(ranked, t);
        get('ranking').previousElementSibling.querySelector('small').textContent = t.realtime;
    }

    // 展开时冻结下层交互，避免 Tab 键落到不可见的设备卡片。返回时恢复入口焦点。
    let summaryTrigger;
    function showSummary(visible, trigger) {
        if (!snapshot) return;
        get('summary').hidden = !visible;
        box.inert = visible;
        box.previousElementSibling.inert = visible;
        get('notice').inert = visible;
        for (const id of ['overview', 'notice']) get(id).setAttribute('aria-expanded', String(visible));
        if (visible) {
            updateSummary();
            showAlerts(get('alerts'), get('notice'), history, t);
            summaryTrigger = trigger;
            get('summary').scrollTop = 0;
            get('dismiss').focus();
        } else {
            summaryTrigger?.focus({ preventScroll: true });
        }
    }
    get('notice').onclick = () => showSummary(true, get('notice'));
    get('overview').onclick = () => showSummary(get('summary').hidden, get('overview'));
    get('dismiss').onclick = () => showSummary(false);
    back.onclick = () => select(null);
    root.addEventListener('click', (event) => {
        const node = event.target.closest('[data-device]');
        if (node) select(snapshot.devices[node.dataset.device].id);
    });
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
        get(key).classList.toggle('healthy', value === 100);
        metric(key, value == null ? dash : value.toFixed(1), value == null ? '' : '%');
    }

    // 首帧消费入口标识。此后设备更名、顺序变化、最大化或定时刷新都不能覆盖用户选择。
    function update({ devices, initialId }) {
        const time = performance.now(),
            now = Date.now();
        if (!snapshot) selected = initialId;
        if (!devices.some((d) => d.id === selected)) selected = null;
        if (snapshot && now < snapshot.now) {
            history.series.length = 0;
            history.windows.clear();
        }
        const previous = new Map(snapshot?.devices.map((d) => [d.id, d]));
        snapshot = sample(devices, previous, (time - lastTime) / 1000, now, t);
        lastTime = time;
        record(history, snapshot);
        const { targets, average } = snapshot;
        const key = JSON.stringify(
            devices.map((d) => [d.id, d.name, d.plugin, d.targets.map((e) => [e.id, e.name, e.plugin])])
        );
        draw(key !== layoutKey, key !== layoutKey);
        if (key !== layoutKey && selected) revealRow();
        layoutKey = key;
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
        const ranked = [...targets].sort((a, b) => (b.rate ?? -1) - (a.rate ?? -1));
        snapshot.ranked = ranked;
        if (!get('summary').hidden) updateSummary();
        get('qualityTrend').innerHTML = trend(history);
        // 排行展示全部设备；趋势限定四条线，避免大量设备时图例覆盖刻度。
        get('rateTrend').innerHTML = trend(history, ranked.slice(0, lines.length));
        get('qualityValue').textContent = pct(average);
        const measured = targets.filter((target) => target.rate != null);
        get('rateValue').textContent = rate(measured.length ? measured.reduce((sum, target) => sum + target.rate, 0) : null);
    }
    // Blazor 移除组件时也可能没有 close 事件，宿主可主动解除尺寸监听。
    return {
        update, updateWindow,
        dispose() {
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
    dialog.addEventListener(
        'close',
        () => {
            view.dispose();
            callback.invokeMethodAsync('CloseAsync').catch(() => {});
        },
        { once: true }
    );
    return view;
}

// 桌面窗口通过 WebView2 消息桥使用同一渲染器，页面只发出三种固定指令。
export function openWindow(surface) {
    const host = window.chrome.webview;
    let view;
    host.addEventListener('message', ({ data }) => {
        if (data.theme) document.documentElement.dataset.theme = data.theme;
        if (data.labels) {
            view = createView(
                surface,
                data.labels,
                () => host.postMessage('toggle'),
                () => host.postMessage('close')
            );
        } else if (view) {
            if (typeof data.maximized === 'boolean') view.updateWindow(data.maximized);
            if (data.data) view.update(data.data);
        }
    });
    document.addEventListener('keydown', (event) => {
        if (event.key === 'Escape') host.postMessage('close');
    });
    host.postMessage('ready');
}
