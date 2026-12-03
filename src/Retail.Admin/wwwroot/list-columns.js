(() => {
    "use strict";

    const eventName = "retail-list-columns-changed";

    class RetailColumns extends HTMLElement {
        static observedAttributes = ["model", "target", "caption", "reset-label"];

        constructor() {
            super();
            const root = this.attachShadow({ mode: "open" });
            const style = document.createElement("style");
            style.textContent = `
                :host { display: block; position: relative; flex: 0 0 auto; }
                details { color: #1f2937; }
                summary { cursor: pointer; border: 1px solid #cbd5e1; border-radius: 6px; padding: 0.45rem 0.65rem; background: #fff; }
                .panel { position: absolute; inset-inline-end: 0; z-index: 20; min-width: 12rem; max-width: min(24rem, 80vw);
                    max-height: 17rem; overflow: auto; background: #fff; border: 1px solid #cbd5e1; border-radius: 6px;
                    box-shadow: 0 6px 18px #0002; padding: 0.55rem; }
                label { display: flex; align-items: center; gap: 0.4rem; padding: 0.18rem 0; cursor: pointer; }
                button { margin-top: 0.45rem; cursor: pointer; }
            `;
            this.details = document.createElement("details");
            this.summary = document.createElement("summary");
            this.panel = document.createElement("div");
            this.panel.className = "panel";
            this.details.append(this.summary, this.panel);
            root.append(style, this.details);

            this.sheet = document.createElement("style");
            this.observer = new MutationObserver(() => this.schedule());
            this.onChange = event => {
                if (event.key === this.storageKey || event.detail?.key === this.storageKey) {
                    this.memoryHidden = event.detail?.hidden ?? null;
                    this.schedule();
                }
            };
            this.onOutsideClick = event => {
                if (!event.composedPath().includes(this)) this.details.open = false;
            };
            this.details.addEventListener("keydown", event => {
                if (event.key === "Escape" && this.details.open) {
                    this.details.open = false;
                    this.summary.focus();
                }
            });
        }

        get storageKey() {
            return "retail-list-columns:" + (this.getAttribute("model") ?? "");
        }

        connectedCallback() {
            document.head.append(this.sheet);
            window.addEventListener("storage", this.onChange);
            window.addEventListener(eventName, this.onChange);
            document.addEventListener("click", this.onOutsideClick);
            this.schedule();
        }

        disconnectedCallback() {
            this.observer.disconnect();
            this.target = null;
            this.sheet.remove();
            window.removeEventListener("storage", this.onChange);
            window.removeEventListener(eventName, this.onChange);
            document.removeEventListener("click", this.onOutsideClick);
        }

        attributeChangedCallback(name, oldValue, newValue) {
            if (oldValue === newValue) return;
            if (name === "model") this.memoryHidden = null;
            this.schedule();
        }

        schedule() {
            if (!this.isConnected || this.scheduled) return;
            this.scheduled = true;
            queueMicrotask(() => {
                this.scheduled = false;
                if (this.isConnected) this.refresh();
            });
        }

        readHidden() {
            if (this.memoryHidden) return new Set(this.memoryHidden);
            try {
                const parsed = JSON.parse(window.localStorage.getItem(this.storageKey) ?? "[]");
                return new Set(Array.isArray(parsed) ? parsed.filter(key => typeof key === "string") : []);
            } catch {
                return new Set();
            }
        }

        saveHidden(hidden) {
            const values = [...hidden];
            this.memoryHidden = values;
            try { window.localStorage.setItem(this.storageKey, JSON.stringify(values)); }
            catch { /* Keep the selection for the current page when storage is unavailable. */ }
            window.dispatchEvent(new CustomEvent(eventName, { detail: { key: this.storageKey, hidden: values } }));
            this.refresh();
        }

        refresh() {
            const target = document.getElementById(this.getAttribute("target") ?? "");
            if (target !== this.target) {
                this.observer.disconnect();
                this.target = target;
                if (target) this.observer.observe(target, { childList: true, subtree: true, characterData: true,
                    attributes: true, attributeFilter: ["data-print-field"] });
            }

            const caption = this.getAttribute("caption") ?? "";
            const resetLabel = this.getAttribute("reset-label") ?? "";
            this.summary.textContent = caption;
            const headers = Array.from(target?.querySelector("table > thead > tr")?.cells ?? []);
            const fields = headers.flatMap((cell, index) => cell.dataset.printField
                ? [{ key: cell.dataset.printField, label: cell.textContent.trim(), column: index + 1 }]
                : []);
            if (!fields.length) {
                target?.querySelectorAll("dl [data-print-field]").forEach(metric => fields.push({
                    key: metric.dataset.printField, label: metric.querySelector("dt")?.textContent.trim() ?? metric.dataset.printField
                }));
            }

            this.details.hidden = fields.length === 0;
            const hidden = this.readHidden();
            if (fields.length && fields.every(field => hidden.has(field.key))) hidden.delete(fields[0].key);
            const visibleCount = fields.filter(field => !hidden.has(field.key)).length;
            const scope = target ? "#" + CSS.escape(target.id) : "";
            const selectors = fields.filter(field => hidden.has(field.key)).map(field => field.column
                ? `${scope} table > :is(thead, tbody, tfoot) > tr > :nth-child(${field.column}):not([colspan])`
                : `${scope} dl [data-print-field="${CSS.escape(field.key)}"]`);
            this.sheet.textContent = selectors.length ? selectors.join(",") + " { display: none; }" : "";

            const signature = JSON.stringify([this.storageKey, resetLabel, fields, [...hidden]]);
            if (signature === this.signature) return;
            this.signature = signature;
            this.panel.replaceChildren();
            for (const field of fields) {
                const label = document.createElement("label");
                const checkbox = document.createElement("input");
                checkbox.type = "checkbox";
                checkbox.checked = !hidden.has(field.key);
                checkbox.disabled = checkbox.checked && visibleCount === 1;
                checkbox.addEventListener("change", () => {
                    if (checkbox.checked) hidden.delete(field.key);
                    else hidden.add(field.key);
                    this.saveHidden(hidden);
                    this.panel.querySelectorAll("input")[fields.indexOf(field)]?.focus();
                });
                label.append(checkbox, document.createTextNode(field.label || field.key));
                this.panel.append(label);
            }
            if (hidden.size > 0) {
                const reset = document.createElement("button");
                reset.type = "button";
                reset.textContent = resetLabel;
                reset.addEventListener("click", () => { this.saveHidden(new Set()); this.summary.focus(); });
                this.panel.append(reset);
            }
        }
    }

    if (!customElements.get("retail-columns")) customElements.define("retail-columns", RetailColumns);
})();
