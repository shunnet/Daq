// 使用真实前端脚本验证监听归属，不连接浏览器或真实 .NET 电路。
const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const path = require('node:path');
const listeners = new Set();
// 独立模拟表格初始化和重绘，避免把 DOMContentLoaded 误计为外部点击监听。
const tasks = [];
const panels = [];
let changed;
const context = {
    MutationObserver: class {
        constructor(callback) { changed = callback; }
        observe() {}
    },
    setTimeout: callback => tasks.push(callback),
    document: {
        documentElement: {},
        readyState: 'complete',
        querySelectorAll: selector => selector === '.snet-table-panel' ? panels : [],
        addEventListener: (type, listener) => { if (type === 'click') listeners.add(listener); },
        removeEventListener: (type, listener) => { if (type === 'click') listeners.delete(listener); }
    }
};
context.window = context;
vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../Snet.Iot.Daq.Web/wwwroot/js/app.js'), 'utf8'), context);
const outside = context.snet.outsideClick;
let firstCalls = 0;
let secondCalls = 0;
outside.register({ invokeMethodAsync: () => { firstCalls++; return Promise.resolve(); } }, 'old-page');
outside.register({ invokeMethodAsync: () => { secondCalls++; return Promise.resolve(); } }, 'new-page');
assert.equal(listeners.size, 1);
// 旧组件的延迟释放不能移除新组件拥有的监听。
outside.unregister('old-page');
assert.equal(listeners.size, 1);
const click = [...listeners][0];
click({ target: { closest: () => ({}) } });
assert.equal(secondCalls, 0);
click({ target: { closest: () => null } });
assert.equal(firstCalls, 0);
assert.equal(secondCalls, 1);
assert.equal(listeners.size, 0);
outside.unregister('new-page');
assert.equal(listeners.size, 0);
console.log('PASS: menu listener ownership, replacement, outside click and idempotent unregister');

// 列表在窄窗口中已经滚动，仅替换表头时也应对齐，连续重绘只保留一个滚动监听。
let head = {};
const scroll = [];
const wrap = { scrollLeft: 90, addEventListener: (name, fn) => scroll.push(fn) };
const tables = ['100px', '130px'].map(width => ({
    style: {}, querySelectorAll: () => [{ style: { width } }, { style: {} }]
}));
panels.push({
    querySelector: selector => selector === '.snet-table-head' ? head : wrap,
    querySelectorAll: () => tables
});
assert.equal(tasks.length, 1);
tasks.shift()();
assert.equal(head.scrollLeft, 90);
assert.deepEqual(tables.map(table => table.style.minWidth), ['210px', '210px']);
const previous = head;
head = {};
changed();
changed();
assert.equal(tasks.length, 1);
tasks.shift()();
assert.equal(head.scrollLeft, 90);
assert.equal(scroll.length, 1);
wrap.scrollLeft = 145;
scroll[0].call(wrap);
assert.equal(head.scrollLeft, 145);
assert.equal(previous.scrollLeft, 90);
console.log('PASS: table width, replaced header and scroll listener ownership');
