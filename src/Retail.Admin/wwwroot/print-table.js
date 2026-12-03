(() => {
    "use strict";

    const controlSelector = "input, select, textarea";
    const omitSelector = "button, script, style, svg, img, iframe, dialog, [hidden], .visually-hidden";

    function printableContent(source) {
        const copy = source.cloneNode(true);
        const controls = copy.querySelectorAll(controlSelector);
        source.querySelectorAll(controlSelector).forEach((input, index) => {
            let value = "";
            if (input.type === "checkbox") {
                value = input.checked ? "✓" : "—";
            } else if (input.type === "radio") {
                value = input.checked ? input.value : "";
            } else if (input instanceof HTMLSelectElement) {
                value = Array.from(input.selectedOptions, option => option.textContent.trim()).join(", ");
            } else if (!["hidden", "password", "file", "submit", "reset", "button"].includes(input.type)) {
                value = input.value;
            }
            controls[index].replaceWith(document.createTextNode(value));
        });

        copy.querySelectorAll("table").forEach(table => {
            const headers = Array.from(table.tHead?.rows[0]?.cells ?? []);
            if (headers.length === 0 || headers.some(header => header.colSpan !== 1)) return;
            const omitted = new Set();
            headers.forEach((header, index) => {
                const originalCheckbox = source.querySelector("table")?.tHead?.rows[0]?.cells[index]
                    ?.querySelector('input[type="checkbox"]');
                if (header.hasAttribute("data-print-omit-column") || originalCheckbox) omitted.add(index);
            });
            if (omitted.size === 0) return;
            Array.from(table.rows).forEach(row => {
                let column = 0;
                Array.from(row.cells).forEach(cell => {
                    const span = cell.colSpan;
                    const visible = Array.from({ length: span }, (_, offset) => column + offset)
                        .filter(index => !omitted.has(index)).length;
                    column += span;
                    if (visible === 0) cell.remove();
                    else if (visible !== span) cell.colSpan = visible;
                });
            });
        });

        copy.querySelectorAll(omitSelector).forEach(node => node.remove());
        copy.querySelectorAll("details").forEach(details => { details.open = true; });
        copy.querySelectorAll("label, a").forEach(node => {
            node.replaceWith(document.createTextNode(node.textContent));
        });
        copy.querySelectorAll("form").forEach(form => form.replaceWith(...form.childNodes));
        copy.querySelectorAll("*").forEach(node => {
            for (const attribute of Array.from(node.attributes)) {
                if (!["colspan", "rowspan", "scope", "open", "dir", "lang"].includes(attribute.name))
                    node.removeAttribute(attribute.name);
            }
        });
        return copy;
    }

    async function openPrint(button, output) {
        const content = printableContent(output);
        const wide = Array.from(content.querySelectorAll("table"))
            .some(table => (table.tHead?.rows[0]?.cells.length ?? 0) > 6);
        const frame = document.createElement("iframe");
        frame.title = button.textContent.trim();
        frame.setAttribute("aria-hidden", "true");
        Object.assign(frame.style, { position: "fixed", width: "1px", height: "1px", opacity: "0", pointerEvents: "none", border: "0" });
        document.body.append(frame);

        try {
            const doc = frame.contentDocument;
            const view = frame.contentWindow;
            if (!doc || !view) throw new Error("Print document not available");
            doc.documentElement.lang = document.documentElement.lang;
            doc.title = button.dataset.printTitle;
            const style = doc.createElement("style");
            style.textContent = `
                @page { size: A4 ${wide ? "landscape" : "portrait"}; margin: 12mm; }
                body { font: 10pt "Noto Sans Armenian", "Segoe UI", Arial, sans-serif; color: #111; margin: 0; }
                h1 { font-size: 17pt; margin: 0 0 8pt; }
                p { margin: 0 0 10pt; }
                table { width: 100%; border-collapse: collapse; table-layout: auto; }
                thead { display: table-header-group; }
                th, td { border: 1px solid #aaa; padding: 4pt; text-align: start; vertical-align: top; overflow-wrap: anywhere; }
                th { font-weight: 700; }
                tr { break-inside: avoid; }
                dt { font-weight: 700; }
                dd { margin: 0 0 8pt; }
                details, summary { display: block; }
                code { font: inherit; }
            `;
            doc.head.append(style);

            const title = doc.createElement("h1");
            title.textContent = button.dataset.printTitle;
            doc.body.append(title);
            if (button.dataset.printSubtitle) {
                const subtitle = doc.createElement("p");
                subtitle.textContent = button.dataset.printSubtitle;
                doc.body.append(subtitle);
            }
            doc.body.append(doc.importNode(content, true));

            await doc.fonts.ready;
            await new Promise(resolve => requestAnimationFrame(resolve));
            view.addEventListener("afterprint", () => frame.remove(), { once: true });
            view.focus();
            view.print();
        } catch (error) {
            frame.remove();
            throw error;
        }
    }

    document.addEventListener("click", async event => {
        const button = event.target.closest?.("button[data-print-table]");
        if (!button || button.disabled) return;
        const scope = button.closest(".printable-table");
        const status = scope?.querySelector("[data-print-status]");
        const content = scope?.querySelector("[data-print-content]");
        if (!status || !content) return;

        status.hidden = true;
        button.disabled = true;
        try {
            await openPrint(button, content);
        } catch {
            status.textContent = button.dataset.printError;
            status.hidden = false;
        } finally {
            button.disabled = false;
        }
    });
})();
