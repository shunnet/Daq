window.snet = {
    pluginSettingsTab: {
        get: function () {
            try {
                var value = sessionStorage.getItem('snet-plugin-settings-tab');
                return value === null ? null : Number(value);
            } catch (e) { return null; }
        },
        set: function (tab) {
            try { sessionStorage.setItem('snet-plugin-settings-tab', String(tab)); } catch (e) { }
        }
    },
    modalFocus: {
        entries: new Map(),
        open: function (el, id) {
            // 页面切换或快速关闭时，延迟到达的调用不再注册已脱离文档的弹窗。
            if (!el || !el.isConnected || this.entries.has(id)) return;
            var previous = document.activeElement;
            var candidates = function () {
                return Array.from(el.querySelectorAll('button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), a[href], [tabindex="0"]'))
                    .filter(function (node) { return node.getClientRects().length > 0; });
            };
            var handler = function (event) {
                if (event.key !== 'Tab') return;
                var items = candidates();
                if (!items.length) { event.preventDefault(); el.focus(); return; }
                var first = items[0], last = items[items.length - 1];
                if (event.shiftKey && (document.activeElement === first || document.activeElement === el)) {
                    event.preventDefault(); last.focus();
                } else if (!event.shiftKey && document.activeElement === last) {
                    event.preventDefault(); first.focus();
                }
            };
            el.addEventListener('keydown', handler);
            this.entries.set(id, { element: el, previous: previous, handler: handler });
            (candidates()[0] || el).focus();
        },
        close: function (id) {
            var entry = this.entries.get(id);
            if (!entry) return;
            entry.element.removeEventListener('keydown', entry.handler);
            this.entries.delete(id);
            // 后打开的弹窗已经获得焦点时，旧弹窗的延迟释放不能抢回焦点。
            if (entry.previous && entry.previous.isConnected &&
                (document.activeElement === document.body || entry.element.contains(document.activeElement))) {
                entry.previous.focus();
            }
        }
    },
    /* 外部点击关闭：点击 .tree-actions 区域外任意处 → 回调全部注册方收起（移出不关闭，区域外点击才关闭） */
    outsideClick: {
        ownerId: null,
        handler: null,
        register: function (dotnetRef, ownerId) {
            // 菜单互斥，只保存当前监听；组件销毁按身份注销，不能清除新页面的监听。
            this.unregisterAll();
            var fn = function (e) {
                if (!e.target.closest('.tree-actions, .device-more')) {
                    snet.outsideClick.unregister(ownerId);
                    // 电路可能已经断开，回调失败不形成未处理的 Promise。
                    try {
                        var invoke = dotnetRef.invokeMethodAsync('CloseAllActions');
                        if (invoke && invoke.catch) invoke.catch(function () { });
                    } catch (err) { }
                }
            };
            this.ownerId = ownerId;
            this.handler = fn;
            document.addEventListener('click', fn);
        },
        unregister: function (ownerId) {
            if (this.ownerId === ownerId) this.unregisterAll();
        },
        unregisterAll: function () {
            if (this.handler) document.removeEventListener('click', this.handler);
            this.handler = null;
            this.ownerId = null;
        }
    },
    /* 设备/用户列表 ⋯ 操作菜单：菜单脱离滚动容器，按视口锚定。
       菜单绝对定位于 .device-more 内，而容器（如 .snet-table-wrap）带 overflow：
       - 向下弹出在滚动视口底部被裁剪（视觉上像被下方卡片遮挡）；
       - 即使向上/向下翻转，视口内剩余空间不足时（如半个视口行数）仍会被裁。
       因此这里改为一律使用 position:fixed 按视口坐标摆放：
       fixed 不受祖先 overflow 裁剪（.card 无 backdrop-filter/transform，不含固定包含块），
       若上方空间不足则贴视口底边，避免越界。 */
    deviceMenu: {
        place: function (root) {
            // 用户列表有桌面和移动两种视图，必须选择当前可见的操作菜单。
            var menu = root && Array.from(root.querySelectorAll('.device-more-menu'))
                .find(function (item) { return item.getClientRects().length > 0; });
            if (!menu) return;
            var toggle = menu.parentElement ? menu.parentElement.querySelector('.device-more-toggle') : null;
            if (!toggle) return;
            var tr = toggle.getBoundingClientRect();
            var w = menu.offsetWidth || 170;
            var h = menu.offsetHeight || 150;
            // 视口上下剩余空间：空间大的一侧弹出
            var downSpace = window.innerHeight - tr.bottom - 4;
            var upSpace = tr.top - 4;
            var useUp = upSpace > downSpace;
            // 用 Math.max/min 夹住视口边界，任何情况下菜单都完整可见
            var top = useUp
                ? Math.max(8, tr.top - h - 4)
                : Math.max(8, Math.min(window.innerHeight - h - 8, tr.bottom + 4));
            var left = Math.min(Math.max(8, tr.right - w), Math.max(8, window.innerWidth - w - 8));
            menu.classList.remove('menu-down', 'menu-up');
            menu.style.position = 'fixed';
            menu.style.top = top + 'px';
            menu.style.left = left + 'px';
            menu.style.right = 'auto';
            menu.style.bottom = 'auto';
        }
    },
    clickFileInput: function () {
        var input = document.querySelector('input.upload-input-hidden');
        if (input) input.click();
    },
    download: function (filename, content) {
        var blob = new Blob([content], { type: 'application/json;charset=utf-8' });
        var url = URL.createObjectURL(blob);
        var a = document.createElement('a');
        a.href = url;
        a.download = filename;
        document.body.appendChild(a);
        a.click();
        document.body.removeChild(a);
        URL.revokeObjectURL(url);
    },
    setTheme: function (dark) {
        var theme = dark ? 'dark' : 'light';
        document.documentElement.setAttribute('data-theme', theme);
        try { localStorage.setItem('snet-theme', theme); } catch (e) { }
    },
    getTheme: function () {
        return document.documentElement.getAttribute('data-theme') || 'dark';
    },
    setLang: function (lang) {
        document.documentElement.setAttribute('lang', lang === 'en' ? 'en' : 'zh-Hans');
        try { localStorage.setItem('snet-lang', lang); } catch (e) { }
    },
    getLang: function () {
        try { return localStorage.getItem('snet-lang') || ''; } catch (e) { return ''; }
    },
    /* 日志自动跟随滚动：新日志到达时滚到底部；用户上滚回溯时暂停跟随 */
    logScroll: {
        init: function (el) {
            if (!el || el._snetLogScroll) return;
            el._snetLogAuto = true;
            el._snetLogScroll = function () {
                el._snetLogAuto = el.scrollHeight - (el.scrollTop + el.clientHeight) < 60;
            };
            el.addEventListener('scroll', el._snetLogScroll, { passive: true });
        },
        stick: function (el) {
            if (el && el._snetLogAuto) el.scrollTop = el.scrollHeight;
        }
    }
};

/* ============================================================
   表格自适应（.snet-table）
   表格列宽由 colgroup 固定（px），窗口放不下时右侧列会被面板裁掉且无法访问。
   这里把表头表与数据表的最小宽度都设为列宽之和：数据区横向滚动，
   表头（overflow:hidden）的 scrollLeft 与数据区同步，表头固定、列始终对齐。
   Blazor 重绘表格后由 MutationObserver 重新应用，窗口够宽时 min-width 小于 100%，不产生滚动。
   ============================================================ */
(function () {
    'use strict';
    var pending = false;

    /** 一个表格 colgroup 中各列宽度之和（px）；缺少宽度的列按 80px 估算，避免最小宽度为 0。 */
    function columnsWidth(table) {
        var cols = table.querySelectorAll('colgroup > col');
        var sum = 0;
        for (var i = 0; i < cols.length; i++) {
            var width = parseFloat(cols[i].style.width);
            sum += isNaN(width) ? 80 : width;
        }
        return Math.ceil(sum);
    }

    /** 为每个表格面板写入统一的最小宽度，并（只绑定一次）同步表头与数据区的横向滚动位置。 */
    function adapt() {
        pending = false;
        var panels = document.querySelectorAll('.snet-table-panel');
        for (var i = 0; i < panels.length; i++) {
            var panel = panels[i];
            var head = panel.querySelector('.snet-table-head');
            var wrap = panel.querySelector('.snet-table-wrap');
            if (!head || !wrap) continue;
            var tables = panel.querySelectorAll('table.snet-table');
            var min = 0;
            for (var j = 0; j < tables.length; j++) min = Math.max(min, columnsWidth(tables[j]));
            for (var k = 0; k < tables.length; k++) tables[k].style.minWidth = min ? min + 'px' : '';
            // Blazor 可以只替换表头。监听跟随数据区存活，重新绑定时立即恢复当前横向位置。
            if (!wrap.snetTableHead) {
                wrap.addEventListener('scroll', function () {
                    this.snetTableHead.scrollLeft = this.scrollLeft;
                }, { passive: true });
            }
            wrap.snetTableHead = head;
            head.scrollLeft = wrap.scrollLeft;
        }
    }

    /** 只有面板挂载、表头或数据区替换、列结构变更才需要重新测宽。读数、日志和单元格内容与固定列宽无关。 */
    function affectsTable(change) {
        var target = change.target;
        if (target.matches('.snet-table-panel, .snet-table-head, .snet-table-wrap, table.snet-table, colgroup')) return true;
        if (target.closest('.console-page, .device-graph-window, .snet-table-panel')) return false;
        // 导航时 Blazor 也可能一次插入包含整张表的页面容器，不能只检查直接插入的节点。
        for (var i = 0; i < change.addedNodes.length; i++) {
            var node = change.addedNodes[i];
            if (node.nodeType === 1 && (node.matches('.snet-table-panel') || node.querySelector('.snet-table-panel'))) return true;
        }
        return false;
    }

    /** 初次加载直接安排适配，后续只合并相关的 DOM 变化。用定时器保证后台标签页仍能完成布局。 */
    function schedule(changes) {
        if (pending) return;
        if (changes?.length && !changes.some(affectsTable)) return;
        pending = true;
        setTimeout(adapt, 50);
    }

    new MutationObserver(schedule).observe(document.documentElement, { childList: true, subtree: true });
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', schedule, { once: true });
    else schedule();
})();
