// 词表只从 Core 接收一次。优先识别带括号、空格和点号的短语，单词整段比较，避免把 SendAsync 拆成 Send。
function createHighlighter(colors) {
    const palette = new Map(Object.entries(colors).map(([key, value]) => [key.toLowerCase(), value]));
    const phrases = [...palette.keys()].filter(key => /[^\p{L}\p{N}_]/u.test(key))
        .sort((a, b) => b.length - a.length)
        .map(key => key.replace(/[.*+?^$()|[\]\\]/g, '\\$&'));
    const tokens = new RegExp([...phrases, '[\\p{L}\\p{N}_]+'].join('|'), 'giu');

    // 驱动文本只写入文本节点，保留尖括号、引号和原始空格。
    return (row, text) => {
        let start = 0;
        for (const match of text.matchAll(tokens)) {
            const color = palette.get(match[0].toLowerCase());
            if (!color) continue;
            if (start < match.index) row.append(text.slice(start, match.index));
            const token = document.createElement('span');
            token.className = 'log-token';
            token.style.setProperty('--ink', color);
            token.textContent = match[0];
            row.append(token);
            start = match.index + match[0].length;
        }
        if (start < text.length) row.append(text.slice(start));
    };
}

/** 只读信息区。监听器绑定到面板自身，页面离开后不在 document 上保留引用。 */
export function createLog(editor, colors, capacity) {
    const highlight = createHighlighter(colors);
    let version = -1;
    let length = 0;
    let rows = 0;

    // 控制台获得焦点时，全选只覆盖日志正文。行号为 CSS 计数器，不进入剪贴板。
    function select(element) {
        editor.focus({ preventScroll: true });
        window.getSelection().selectAllChildren(element);
    }
    editor.addEventListener('keydown', event => {
        if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'a') {
            event.preventDefault();
            select(editor);
        }
    });
    editor.addEventListener('click', event => {
        if (event.target.classList.contains('log-number')) select(event.target.parentElement);
    });

    return {
        update(messages, latest, reset) {
            if (!editor.isConnected) return;
            const follow = reset || editor.scrollHeight - editor.clientHeight - editor.scrollTop <= 2;
            if (reset) {
                editor.replaceChildren();
                editor.scrollLeft = 0;
                length = rows = 0;
            }

            // 网络超时可能只丢失回执，按序号跳过已绘制的消息。清空和切换语言始终重建。
            const first = reset ? 0 : Math.max(0, messages.length - (latest - version));
            const fragment = document.createDocumentFragment();
            for (let i = first; i < messages.length; i++) {
                const entry = document.createElement('div');
                entry.className = 'log-entry';
                entry.dataset.size = messages[i].length;
                for (const text of messages[i].split(/\r\n?|\n/)) {
                    const row = document.createElement('div');
                    row.className = 'log-row';
                    const number = document.createElement('span');
                    number.className = 'log-number';
                    number.setAttribute('aria-hidden', 'true');
                    row.append(number);
                    highlight(row, text);
                    entry.append(row);
                }
                rows += entry.childElementCount;
                length += messages[i].length;
                fragment.append(entry);
            }
            editor.append(fragment);
            version = latest;

            // 只按整条消息淘汰，避免切断多行 JSON。回看历史时按被移除的行高补偿滚动位置。
            let removed = 0;
            while (length > capacity && editor.childElementCount > 1) {
                const old = editor.firstElementChild;
                removed += old.childElementCount;
                length -= Number(old.dataset.size);
                old.remove();
            }
            rows -= removed;
            editor.style.setProperty('--gutter', Math.max(2, String(rows).length) + 'ch');
            if (follow) editor.scrollTop = editor.scrollHeight;
            else if (removed) editor.scrollTop -= removed * parseFloat(getComputedStyle(editor).lineHeight);
        }
    };
}
