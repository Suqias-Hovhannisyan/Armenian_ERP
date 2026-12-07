(() => {
    "use strict";

    const previewLimit = 6;

    class SelectSearch extends HTMLElement {
        constructor() {
            super();
            const root = this.attachShadow({ mode: "open" });
            const style = document.createElement("style");
            style.textContent = `
                :host { display: block; position: relative; width: 100%; min-width: 0; }
                ::slotted(select) { position: absolute !important; width: 1px !important; height: 1px !important;
                    padding: 0 !important; min-height: 0 !important; opacity: 0; pointer-events: none; }
                .field { position: relative; }
                .field::after { content: "▾"; position: absolute; right: .65rem; top: 50%;
                    transform: translateY(-50%); pointer-events: none; color: var(--brand, #2063bf); }
                input { box-sizing: border-box; width: 100%; min-height: 2.35rem; border: 1px solid var(--control-line, #9baabd);
                    border-radius: var(--radius, .45rem); padding: .4rem 1.65rem .4rem .55rem; background: #fff; color: inherit; font: inherit; }
                input:disabled { background: #f1f5f9; }
                input:focus-visible { outline: 2px solid var(--brand, #2063bf); outline-offset: 1px; }
                .panel { position: fixed; z-index: 1000; min-width: 10rem; max-width: calc(100vw - 1rem);
                    background: #fff; color: #1f2937; border: 1px solid #cbd5e1; border-radius: var(--radius, .45rem); box-sizing: border-box;
                    padding: .25rem; box-shadow: 0 6px 18px #0002; max-height: min(22rem, 52vh); overflow-y: auto; }
                .option { padding: .32rem .55rem; border-radius: 4px; cursor: pointer; overflow-wrap: anywhere; }
                .more { border-top: 1px solid #cbd5e1; margin-top: .2rem; color: var(--brand, #2063bf); font-weight: 600; }
                .option:hover, .active { background: var(--brand-soft, #eaf2ff); }
                p { margin: .4rem; }
            `;
            const selectSlot = document.createElement("slot");
            this.input = document.createElement("input");
            this.input.type = "text";
            this.input.autocomplete = "off";
            this.input.setAttribute("role", "combobox");
            this.input.setAttribute("aria-autocomplete", "list");
            this.input.setAttribute("aria-controls", "option-list");
            this.input.setAttribute("aria-expanded", "false");
            const field = document.createElement("div");
            field.className = "field";
            field.append(this.input);
            this.panel = document.createElement("div");
            this.panel.id = "option-list";
            this.panel.className = "panel";
            this.panel.hidden = true;
            this.panel.setAttribute("role", "listbox");
            root.append(style, selectSlot, field, this.panel);

            this.input.addEventListener("focus", () => {
                this.restoreSelection();
                this.open(null);
                this.input.select();
            });
            this.input.addEventListener("click", () => {
                if (this.panel.hidden) {
                    this.open(null);
                    this.input.select();
                }
            });
            this.input.addEventListener("input", () => this.open(this.input.value));
            this.input.addEventListener("keydown", event => this.onKey(event));
            this.input.addEventListener("blur", () => this.close());
            this.panel.addEventListener("pointerdown", event => event.preventDefault());
            this.reposition = () => { if (!this.panel.hidden) this.position(); };
            this.changed = () => this.refresh();
            this.forwardFocus = () => this.input.focus();
            this.invalid = event => {
                event.preventDefault();
                this.input.focus();
                this.input.setAttribute("aria-invalid", "true");
            };
            this.observer = new MutationObserver(() => this.refresh());
            selectSlot.addEventListener("slotchange", this.changed);
        }

        connectedCallback() {
            this.observer.observe(this, { subtree: true, childList: true, characterData: true, attributes: true,
                attributeFilter: ["disabled", "hidden", "label", "value", "selected", "required"] });
            window.addEventListener("scroll", this.reposition, true);
            window.addEventListener("resize", this.reposition);
            this.refresh();
        }

        disconnectedCallback() {
            this.observer.disconnect();
            this.native?.removeEventListener("change", this.changed);
            this.native?.removeEventListener("focus", this.forwardFocus);
            this.native?.removeEventListener("invalid", this.invalid);
            this.native = null;
            window.removeEventListener("scroll", this.reposition, true);
            window.removeEventListener("resize", this.reposition);
        }

        refresh() {
            const select = this.querySelector("select");
            if (select !== this.native) {
                this.native?.removeEventListener("change", this.changed);
                this.native?.removeEventListener("focus", this.forwardFocus);
                this.native?.removeEventListener("invalid", this.invalid);
                this.native = select;
                if (select) {
                    select.tabIndex = -1;
                    select.setAttribute("aria-hidden", "true");
                    select.addEventListener("change", this.changed);
                    select.addEventListener("focus", this.forwardFocus);
                    select.addEventListener("invalid", this.invalid);
                }
            }

            const searchLabel = this.getAttribute("search-label") ?? "";
            this.input.placeholder = searchLabel;
            const labelText = Array.from(select?.labels?.[0]?.childNodes ?? [])
                .filter(node => node !== this && node !== select)
                .map(node => node.textContent.trim()).filter(Boolean).join(" ");
            const label = select?.getAttribute("aria-label") || labelText || searchLabel;
            this.input.setAttribute("aria-label", label);
            this.panel.setAttribute("aria-label", label);
            this.input.disabled = !select || select.matches(":disabled");
            this.input.setAttribute("aria-required", select?.required ? "true" : "false");
            if (select?.validity.valid) this.input.removeAttribute("aria-invalid");
            if (this.input.disabled || this.panel.hidden) this.close();
            else this.renderOptions();
        }

        restoreSelection() {
            this.input.value = this.native?.selectedOptions[0]?.label.trim() ?? "";
        }

        open(query) {
            if (!this.native || this.input.disabled) return;
            this.query = query;
            this.expanded = false;
            this.panel.hidden = false;
            this.input.setAttribute("aria-expanded", "true");
            this.renderOptions();
        }

        close() {
            this.panel.hidden = true;
            this.input.setAttribute("aria-expanded", "false");
            this.input.removeAttribute("aria-activedescendant");
            this.restoreSelection();
        }

        position() {
            const rect = this.input.getBoundingClientRect();
            this.panel.style.width = Math.max(rect.width, 160) + "px";
            const width = this.panel.offsetWidth;
            const height = this.panel.offsetHeight;
            const below = window.innerHeight - rect.bottom;
            this.panel.style.left = Math.max(8, Math.min(rect.left, window.innerWidth - width - 8)) + "px";
            this.panel.style.top = (below < height + 6 && rect.top >= height + 6
                ? rect.top - height - 4 : Math.max(8, Math.min(rect.bottom + 4, window.innerHeight - height - 8))) + "px";
        }

        renderOptions() {
            const select = this.native;
            if (!select) return;
            const words = (this.query ?? "").trim().toLocaleLowerCase().split(/\s+/).filter(Boolean);
            this.matches = [];
            this.actions = [];
            this.panel.replaceChildren();
            for (const option of select.options) {
                if (option.hidden || option.disabled || option.closest("optgroup[disabled]")) continue;
                const caption = option.label.trim() || "—";
                const searchable = (caption + " " + (option.closest("optgroup")?.label ?? "")).toLocaleLowerCase();
                if (!words.every(word => searchable.includes(word))) continue;
                this.matches.push(option);
            }
            const shown = this.expanded ? this.matches : this.matches.slice(0, previewLimit);
            for (const option of shown) {
                const row = document.createElement("div");
                row.id = "option-" + this.actions.length;
                row.className = "option";
                row.setAttribute("role", "option");
                row.setAttribute("aria-selected", String(option.selected));
                row.textContent = option.label.trim() || "—";
                const choose = () => this.selectOption(option);
                this.actions.push(choose);
                row.addEventListener("click", choose);
                this.panel.append(row);
            }
            if (shown.length < this.matches.length) {
                const more = document.createElement("div");
                more.id = "option-more";
                more.className = "option more";
                more.setAttribute("role", "option");
                more.setAttribute("aria-selected", "false");
                more.textContent = this.getAttribute("more-label");
                const expand = () => {
                    this.expanded = true;
                    this.renderOptions();
                    this.highlight(previewLimit, true);
                };
                this.actions.push(expand);
                more.addEventListener("click", expand);
                this.panel.append(more);
            }
            const current = words.length ? -1 : shown.indexOf(select.selectedOptions[0]);
            this.panel.scrollTop = 0;
            this.highlight(shown.length ? Math.max(0, current) : -1, false);
            if (!this.matches.length) {
                const empty = document.createElement("p");
                empty.setAttribute("role", "status");
                empty.textContent = this.getAttribute("empty-label");
                this.panel.append(empty);
            }
            this.position();
        }

        highlight(index, scroll) {
            this.active = index;
            this.panel.querySelector(".active")?.classList.remove("active");
            const row = index >= 0 ? this.panel.children[index] : null;
            if (!row) { this.input.removeAttribute("aria-activedescendant"); return; }
            row.classList.add("active");
            this.input.setAttribute("aria-activedescendant", row.id);
            if (scroll) row.scrollIntoView({ block: "nearest" });
        }

        onKey(event) {
            if (event.key === "Escape" && !this.panel.hidden) {
                event.preventDefault();
                this.close();
            } else if (event.key === "ArrowDown" || event.key === "ArrowUp") {
                event.preventDefault();
                if (this.panel.hidden) this.open(null);
                else if (this.actions.length)
                    this.highlight(Math.max(0, Math.min(this.actions.length - 1,
                        this.active + (event.key === "ArrowDown" ? 1 : -1))), true);
            } else if (event.key === "Enter" && !this.panel.hidden) {
                event.preventDefault();
                this.actions[this.active]?.();
            }
        }

        selectOption(option) {
            const changed = this.native.selectedIndex !== option.index;
            this.native.selectedIndex = option.index;
            this.close();
            if (changed) this.native.dispatchEvent(new Event("change", { bubbles: true }));
        }
    }

    if (!customElements.get("retail-select-search")) customElements.define("retail-select-search", SelectSearch);
})();
