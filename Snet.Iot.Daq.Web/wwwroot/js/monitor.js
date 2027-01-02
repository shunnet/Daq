// 每个控制台独占浏览器侧视图。宿主只传增量，主题、图例、缩放和图片操作不回传曲线。
export function createMonitor(panel, capacity, interval, callback) {
    const plot = panel.querySelector(".monitor-plot");
    const canvas = plot.querySelector("canvas");
    const context = canvas.getContext("2d");
    const legend = plot.querySelector(".monitor-legend");
    const buttons = [...legend.querySelectorAll("button")];
    const values = [...panel.querySelectorAll(".reading > span")];
    const trigger = panel.querySelector(".monitor-options");
    const menu = panel.querySelector("#monitor-options");
    const lifetime = new AbortController();
    const options = { signal: lifetime.signal };
    const history = [];
    // 图谱是控制台根节点的同级对话框，监听其挂载和窗口状态即可，不观察设备墙、日志或图谱内部的变化。
    const host = panel.closest(".console-page")?.parentElement;
    const graph = new MutationObserver(watchGraph);
    let dialog, covered = false;
    const clock = new Intl.DateTimeFormat("en-GB", { hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" });
    let sequence = 0, totalRam = 0, frame = 0, fit = false, span = 0;
    let style, chartWidth, chartHeight;

    // 样式只在尺寸、语言或主题发生变化时重新读取。颜色经过主题校正，与标题读数保持一致。
    function measure() {
        const css = getComputedStyle(panel);
        style = {
            background: css.getPropertyValue("--surface"),
            border: css.getPropertyValue("--border-strong"),
            label: css.getPropertyValue("--text-secondary"),
            font: "12px " + css.fontFamily,
            series: values.map(node => getComputedStyle(node).color)
        };
        chartWidth = canvas.clientWidth;
        chartHeight = canvas.clientHeight;
        const scale = window.devicePixelRatio || 1;
        canvas.width = Math.round(chartWidth * scale);
        canvas.height = Math.round(chartHeight * scale);
        context.setTransform(scale, 0, 0, scale, 0, 0);
        updateLabels();
        checkCover();
        invalidate();
    }

    // Blazor 打开、关闭或替换窗口时重新关联当前对话框，原生 Escape 关闭会先移除 open 属性。
    function watchGraph() {
        graph.disconnect();
        if (!host || lifetime.signal.aborted) return;
        graph.observe(host, { childList: true });
        dialog = host.querySelector(":scope > dialog.device-graph-window");
        if (dialog) graph.observe(dialog, { attributes: true, attributeFilter: ["open", "class", "style"] });
        checkCover();
    }

    // 普通窗口的半透明背景仍可看到曲线。只有最大化的不透明模态窗口完全盖住画布才暂停绘制。
    // 采样、读数和序号去重照常进行，恢复或关闭时按当前窗口、主题和图例补画一帧，不回放中间帧。
    function checkCover() {
        let hidden = false;
        if (dialog?.open && dialog.classList.contains("maximized") && dialog.matches(":modal")) {
            const css = getComputedStyle(dialog);
            const bounds = dialog.getBoundingClientRect();
            const plot = canvas.getBoundingClientRect();
            hidden = css.opacity === "1" && css.backgroundColor.startsWith("rgb(")
                && bounds.left <= plot.left && bounds.top <= plot.top
                && bounds.right >= plot.right && bounds.bottom >= plot.bottom;
        }
        if (covered === hidden) return;
        covered = hidden;
        if (covered) {
            cancelAnimationFrame(frame);
            frame = 0;
        } else invalidate();
    }

    function updateLabels() {
        const last = history.at(-1);
        values.forEach((node, i) => {
            const value = last?.[i + 1];
            const label = buttons[i].textContent;
            const text = value == null ? "—" : value + "%";
            if (node.textContent !== text) node.textContent = text;
            const title = label + " " + (value == null ? plot.dataset.missing : text)
                + (i === 2 && totalRam ? " · " + Math.round(totalRam) + " MB" : "");
            if (node.title !== title) node.title = title;
        });
    }

    // 合并同一帧内的尺寸变化和采样。后台标签页由浏览器暂停重绘，仍只保留最近的定长窗口。
    function invalidate() {
        if (!covered && !frame) frame = requestAnimationFrame(() => {
            frame = 0;
            draw(context);
        });
    }

    function draw(ctx) {
        const w = chartWidth, h = chartHeight;
        ctx.clearRect(0, 0, w, h);
        if (!w || !h) return;
        ctx.font = style.font;
        ctx.fillStyle = style.label;
        ctx.textBaseline = "middle";
        ctx.textAlign = "center";
        if (!history.length) {
            ctx.fillText(plot.dataset.empty, w / 2, h / 2);
            return;
        }

        const end = history.at(-1)[0];
        const duration = span || Math.max(8000, Math.min(180000, end - history[0][0]));
        const start = end - duration;
        const first = history.findIndex(point => point[0] >= start);
        const visible = buttons.map(button => button.getAttribute("aria-pressed") === "true");
        let low = 0, high = 100;
        if (fit) {
            // 对可见线条做自适应；平直曲线也保留至少一个刻度的上下余量。
            let min = 100, max = 0;
            for (let j = first; j < history.length; j++) {
                for (let i = 0; i < visible.length; i++) {
                    const v = history[j][i + 1];
                    if (!visible[i] || v == null) continue;
                    min = Math.min(min, v);
                    max = Math.max(max, v);
                }
            }
            if (max >= min) {
                low = Math.max(0, Math.floor((min - 2) / 4) * 4);
                high = Math.min(100, Math.ceil((max + 2) / 4) * 4);
            }
        }

        // 只画刻度和轴线，右侧为图例留白，避免关键的最新值被遮挡。
        const left = 36, right = Math.max(left + 20, w - legend.offsetWidth - 12);
        const top = 9, bottom = Math.max(top + 1, h - 24);
        const x = time => left + (right - left) * ((time - start) / duration);
        const y = v => bottom - (v - low) / (high - low) * (bottom - top);
        ctx.lineWidth = 1;
        ctx.strokeStyle = style.border;
        ctx.beginPath();
        ctx.moveTo(left, top);
        ctx.lineTo(left, bottom);
        ctx.lineTo(right, bottom);
        ctx.textAlign = "right";
        for (let i = 0; i <= 4; i++) {
            const value = low + (high - low) * i / 4;
            const py = y(value);
            ctx.fillText(value + "%", left - 6, py);
            ctx.moveTo(left - 3, py);
            ctx.lineTo(left, py);
        }
        const ticks = Math.min(6, Math.max(1, Math.floor((right - left) / 72)));
        ctx.textAlign = "center";
        for (let i = 0; i <= ticks; i++) {
            const time = start + i * duration / ticks;
            const px = x(time);
            ctx.fillText(clock.format(time), px, bottom + 15);
            ctx.moveTo(px, bottom);
            ctx.lineTo(px, bottom + 3);
        }
        ctx.stroke();

        ctx.save();
        ctx.beginPath();
        ctx.rect(left, top - 2, right - left + 3, bottom - top + 4);
        ctx.clip();
        ctx.lineWidth = 1.5;
        ctx.lineJoin = "round";
        visible.forEach((show, i) => {
            if (!show) return;
            ctx.strokeStyle = ctx.fillStyle = style.series[i];
            ctx.beginPath();
            let previous = null;
            for (let j = Math.max(0, first - 1); j < history.length; j++) {
                const point = history[j];
                const value = point[i + 1];
                if (value == null) { previous = null; continue; }
                // 断连、驱动重启或缺测期间保持断线，不插值伪造负载。
                if (previous != null && point[0] - previous <= interval * 3)
                    ctx.lineTo(x(point[0]), y(value));
                else ctx.moveTo(x(point[0]), y(value));
                previous = point[0];
            }
            ctx.stroke();
            const current = history.at(-1)[i + 1];
            if (current != null) {
                ctx.beginPath();
                ctx.arc(right, y(current), 2.4, 0, 2 * Math.PI);
                ctx.fill();
            }
        });
        ctx.restore();
    }

    // 保存与复制均在本地生成 PNG，保留主题底色、图例和当前百分比。
    function snapshot() {
        const image = document.createElement("canvas");
        const scale = window.devicePixelRatio || 1;
        image.width = canvas.width;
        image.height = canvas.height;
        const ctx = image.getContext("2d");
        ctx.scale(scale, scale);
        ctx.fillStyle = style.background;
        ctx.fillRect(0, 0, chartWidth, chartHeight);
        ctx.drawImage(canvas, 0, 0, chartWidth, chartHeight);
        ctx.font = style.font;
        const left = chartWidth - legend.offsetWidth - 4;
        buttons.forEach((button, i) => {
            if (button.getAttribute("aria-pressed") === "false") return;
            ctx.fillStyle = style.series[i];
            ctx.fillText(button.textContent, left, i * 36 + 16);
            ctx.fillText(values[i].textContent, left, i * 36 + 31);
        });
        return new Promise((resolve, reject) =>
            image.toBlob(blob => blob ? resolve(blob) : reject(new Error("PNG")), "image/png"));
    }

    async function exportImage(copy) {
        let failed = false;
        try {
            if (copy) {
                if (!navigator.clipboard?.write || !window.ClipboardItem) throw new Error("Clipboard");
                await navigator.clipboard.write([new ClipboardItem({ "image/png": snapshot() })]);
            } else {
                const link = document.createElement("a");
                link.href = URL.createObjectURL(await snapshot());
                link.download = "monitor.png";
                link.click();
                setTimeout(() => URL.revokeObjectURL(link.href), 1000);
            }
        } catch { failed = true; }
        if (!lifetime.signal.aborted && (copy || failed))
            await callback.invokeMethodAsync("ImageResult", copy, failed).catch(() => {});
    }

    buttons.forEach(button => button.addEventListener("click", () => {
        button.setAttribute("aria-pressed", button.getAttribute("aria-pressed") === "true" ? "false" : "true");
        invalidate();
    }, options));

    // 菜单使用浏览器顶层弹出层，右键或键盘均可访问，并限制在可见工作区内。
    function position(x, y) {
        menu.style.left = Math.max(6, Math.min(x, innerWidth - menu.offsetWidth - 6)) + "px";
        menu.style.top = Math.max(6, Math.min(y, innerHeight - menu.offsetHeight - 6)) + "px";
    }
    trigger.addEventListener("click", event => {
        event.preventDefault();
        if (menu.matches(":popover-open")) return menu.hidePopover();
        const box = trigger.getBoundingClientRect();
        menu.showPopover({ source: trigger });
        position(box.left, box.bottom);
        menu.firstElementChild.focus();
    }, options);
    plot.addEventListener("contextmenu", event => {
        event.preventDefault();
        menu.showPopover({ source: trigger });
        position(event.clientX, event.clientY);
        menu.firstElementChild.focus();
    }, options);
    menu.addEventListener("click", event => {
        const action = event.target.closest("button")?.dataset.action;
        if (!action) return;
        menu.hidePopover();
        trigger.focus({ preventScroll: true });
        if (action === "series") return buttons[0].focus({ preventScroll: true });
        if (action === "copy" || action === "save") return void exportImage(action === "copy");
        fit = action === "fit";
        if (!fit) span = 0;
        invalidate();
    }, options);
    canvas.addEventListener("wheel", event => {
        if (event.ctrlKey || history.length < 2) return;
        event.preventDefault();
        const available = Math.max(5000, history.at(-1)[0] - history[0][0]);
        span = Math.min(available, Math.max(5000, (span || Math.min(available, 180000)) * (event.deltaY > 0 ? 1.4 : .7)));
        invalidate();
    }, { ...options, passive: false });

    const size = new ResizeObserver(measure);
    size.observe(canvas);
    const attributes = new MutationObserver(measure);
    attributes.observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
    attributes.observe(plot, { attributes: true, attributeFilter: ["data-empty"] });
    window.addEventListener("resize", measure, options);
    watchGraph();
    measure();

    return {
        // 每个批次都带最后序号。丢失确认后重复发送的前缀必须跳过。
        append(points, ram, latest) {
            if (latest <= sequence || lifetime.signal.aborted) return;
            if (latest - sequence > points.length / 4) history.length = 0;
            const offset = Math.max(0, points.length - (latest - sequence) * 4);
            for (let i = offset; i < points.length; i += 4) {
                if (history.length && points[i] < history.at(-1)[0]) history.length = 0;
                history.push(points.slice(i, i + 4));
            }
            if (history.length > capacity) history.splice(0, history.length - capacity);
            sequence = latest;
            totalRam = ram;
            updateLabels();
            invalidate();
        },
        dispose() {
            lifetime.abort();
            size.disconnect();
            attributes.disconnect();
            graph.disconnect();
            cancelAnimationFrame(frame);
            history.length = 0;
        }
    };
}
