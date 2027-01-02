// 验证真实前端脚本的重绘条件。手动推进动画帧与 DOM 通知，避免依赖计时器和浏览器窗口大小。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = name => fs.readFileSync(path.join(__dirname, '../Snet.Iot.Daq.Web/wwwroot/js', name), 'utf8');

// 表格只受面板、表头和列结构影响。模拟导航插入整个页面和 Blazor 单独替换表头两条路径。
{
    const queue = [];
    let notify;
    const sandbox = {
        window: {},
        document: { readyState: 'complete', documentElement: {}, querySelectorAll: () => [] },
        MutationObserver: class { constructor(callback) { notify = callback; } observe() {} },
        setTimeout: callback => queue.push(callback)
    };
    vm.runInNewContext(source('app.js'), sandbox);
    queue.shift()();
    const element = (selector, ancestor, nested) => ({
        nodeType: 1,
        matches: list => list.split(', ').includes(selector),
        closest: list => list.split(', ').includes(ancestor),
        querySelector: name => name === nested
    });
    const log = element('.log-editor', '.console-page');
    const tbody = element('tbody', '.snet-table-panel');
    const main = element('main');
    notify([{ target: log, addedNodes: [element('div')] }, { target: tbody, addedNodes: [element('tr')] },
        { target: main, addedNodes: [{ nodeType: 3 }] }]);
    assert.equal(queue.length, 0);
    notify([{ target: main, addedNodes: [element('section', null, '.snet-table-panel')] }]);
    assert.equal(queue.length, 1);
    queue.shift()();
    notify([{ target: element('.snet-table-panel'), addedNodes: [element('.snet-table-head')] }]);
    notify([{ target: element('colgroup'), addedNodes: [] }]);
    assert.equal(queue.length, 1);
    queue.shift()();
    notify([{ target: element('colgroup'), addedNodes: [] }]);
    assert.equal(queue.length, 1);
}

// 手动控制原生对话框的挂载、最大化、透明度和关闭。半透明背景下必须继续刷新。
{
    const listeners = new Map();
    class Observer {
        constructor(fn) { this.fn = fn; }
        observe(node) { listeners.set(node, this.fn); }
        disconnect() { for (const [node, fn] of listeners) if (fn === this.fn) listeners.delete(node); }
    }
    let frame, draws = 0, segments = 0, dialog, maximized = false, right = 800;
    const host = { querySelector: () => dialog };
    const colors = { getPropertyValue: () => '#fff', opacity: '1', backgroundColor: 'rgb(7, 19, 35)' };
    const noop = () => {};
    const context = new Proxy({
        clearRect() { draws++; segments = 0; },
        lineTo() { segments++; }
    }, { get: (target, key) => target[key] ?? noop });
    const button = () => ({ addEventListener: noop, getAttribute: () => 'true', textContent: 'CPU' });
    const readings = [{}, {}, {}];
    const legend = { offsetWidth: 60, querySelectorAll: () => [button(), button(), button()] };
    const canvas = { clientWidth: 400, clientHeight: 120, getContext: () => context, addEventListener: noop,
        getBoundingClientRect: () => ({ left: 5, top: 10, right: 405, bottom: 130 }) };
    const plot = { querySelector: name => name === 'canvas' ? canvas : legend, addEventListener: noop, dataset: {} };
    const panel = { closest: () => ({ parentElement: host }), querySelectorAll: () => readings,
        querySelector: name => name === '.monitor-plot' ? plot : button() };
    const sandbox = {
        window: { addEventListener: noop }, document: { documentElement: {} },
        AbortController, MutationObserver: Observer, ResizeObserver: Observer, getComputedStyle: () => colors,
        requestAnimationFrame: fn => { assert.equal(frame, undefined); frame = fn; return 1; },
        cancelAnimationFrame: () => { frame = undefined; }
    };
    const flush = () => { const fn = frame; frame = undefined; fn?.(); };
    vm.runInNewContext(source('monitor.js').replace('export function', 'function'), sandbox);
    const monitor = sandbox.createMonitor(panel, 4, 200, {});
    const append = n => monitor.append([n * 200, n, null, null], 1024, n);
    append(1);
    flush();
    const axis = segments;
    dialog = { open: true, matches: () => true, classList: { contains: () => maximized },
        getBoundingClientRect: () => ({ left: 0, top: 0, right, bottom: 600 }) };
    listeners.get(host)();
    append(2);
    flush();
    assert.equal(draws, 2);
    append(3); // 已经排队的动画帧也应取消。
    maximized = true;
    listeners.get(dialog)();
    for (let i = 4; i <= 9; i++) append(i);
    append(8);
    assert.equal(readings[0].textContent, '9%');
    assert.equal(frame, undefined);
    maximized = false;
    listeners.get(dialog)();
    flush();
    assert.equal(draws, 3);
    assert.equal(segments, axis + 3); // 定长窗口内恰好保留四个连续点，无回放或重复。
    maximized = true;
    colors.opacity = '.8';
    listeners.get(dialog)();
    append(10);
    flush();
    assert.equal(draws, 4);
    colors.opacity = '1';
    right = 380;
    listeners.get(dialog)();
    append(11);
    flush();
    assert.equal(draws, 5);
    right = 800;
    listeners.get(dialog)();
    append(12);
    assert.equal(frame, undefined);
    dialog.open = false;
    listeners.get(dialog)();
    flush();
    assert.equal(draws, 6);
    append(13);
    monitor.dispose();
    flush();
    assert.equal(draws, 6);
    assert.equal(listeners.size, 0);
}
console.log('PASS: console table observer, monitor coverage, bounded history, restore, close and disposal');
