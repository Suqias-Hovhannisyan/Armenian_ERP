(() => {
    "use strict";

    class SelectSearch extends HTMLElement {
        constructor() {
            super();
            const root = this.attachShadow({ mode: "open" });
            const style = document.createElement("style");
            style.textContent = `
                :host { display: inline-grid; grid-template-columns: minmax(0, 1fr) auto; align-items: center; gap: .3rem;
                    position: relative; width: 100%; vertical-align: middle; }
                ::slotted(select) { min-width: 0; width: 100%; }
                button, input { font: inherit; }
                .trigger { border: 1px solid #cbd5e1; border-radius: 6px; padding: .4rem .55rem; background: #fff;
                    color: #155468; cursor: pointer; line-height: 1.35; }
                .trigger:disabled { opacity: .5; cursor: default; }
                .panel { position: fixed; z-index: 1000; width: min(22rem, calc(100vw - 1rem)); background: #fff;
                    color: #1f2937; border: 1px solid #cbd5e1; border-radius: 6px; box-sizing: border-box;
                    padding: .5rem; box-shadow: 0 6px 18px #0002; }
                input { width: 100%; padding: .45rem; box-sizing: border-box; margin-bottom: .25rem; }
                .options { max-height: min(15rem, 40vh); overflow: auto; }
                .options button { display: block; width: 100%; text-align: start; padding: .4rem; border: 0;
                    background: #fff; color: inherit; cursor: pointer; }
                .options button:hover, .options button:focus-visible { background: #e5eef3; }
                p { margin: .4rem; }
            `;
            this.slot = document.createElement("slot");
            this.trigger = document.createElement("button");
            this.trigger.type = "button";
            this.trigger.className = "trigger";
            this.trigger.textContent = "⌕";
            this.trigger.setAttribute("aria-expanded", "false");
            this.panel = document.createElement("div");
            this.panel.className = "panel";
            this.panel.hidden = true;
            this.input = document.createElement("input");
            this.input.type = "search";
            this.options = document.createElement("div");
            this.options.className = "options";
            this.panel.append(this.input, this.options);
            root.append(style, this.slot, this.trigger, this.panel);

            this.trigger.addEventListener("click", event => {
                event.preventDefault();
                this.panel.hidden ? this.open() : this.close();
            });
            this.input.addEventListener("input", () => this.renderOptions());
            root.addEventListener("keydown", event => {
                if (event.key === "Escape" && !this.panel.hidden) {
                    event.preventDefault();
                    this.close();
                    this.trigger.focus();
                } else if (event.key === "Enter" && event.target === this.input) {
                    event.preventDefault();
                    this.options.querySelector("button")?.click();
                }
            });
            this.outside = event => {
                if (!event.composedPath().includes(this)) this.close();
            };
            this.reposition = () => {
                if (!this.panel.hidden) this.position();
            };
            this.observer = new MutationObserver(() => this.refresh());
            this.slot.addEventListener("slotchange", () => this.refresh());
        }

        get select() {
            return this.querySelector("select");
        }

        connectedCallback() {
            this.observer.observe(this, { subtree: true, childList: true, attributes: true,
                attributeFilter: ["disabled", "hidden", "label", "value"] });
            document.addEventListener("pointerdown", this.outside, true);
            window.addEventListener("scroll", this.reposition, true);
            window.addEventListener("resize", this.reposition);
            this.refresh();
        }

        disconnectedCallback() {
            this.observer.disconnect();
            document.removeEventListener("pointerdown", this.outside, true);
            window.removeEventListener("scroll", this.reposition, true);
            window.removeEventListener("resize", this.reposition);
            this.close();
        }

        refresh() {
            const label = this.getAttribute("search-label") ?? "";
            this.trigger.title = label;
            this.trigger.setAttribute("aria-label", label);
            this.input.placeholder = label;
            this.input.setAttribute("aria-label", label);
            const select = this.select;
            this.trigger.disabled = !select || select.matches(":disabled") || select.multiple;
            if (this.trigger.disabled) this.close();
            else if (!this.panel.hidden) this.renderOptions();
        }

        open() {
            if (this.trigger.disabled) return;
            this.input.value = "";
            this.panel.hidden = false;
            this.trigger.setAttribute("aria-expanded", "true");
            this.renderOptions();
            this.input.focus();
        }

        close() {
            this.panel.hidden = true;
            this.trigger.setAttribute("aria-expanded", "false");
        }

        position() {
            const rect = this.getBoundingClientRect();
            const width = this.panel.offsetWidth;
            const height = this.panel.offsetHeight;
            const below = window.innerHeight - rect.bottom;
            this.panel.style.left = Math.max(8, Math.min(rect.right - width, window.innerWidth - width - 8)) + "px";
            this.panel.style.top = (below < height + 6 && rect.top >= height + 6
                ? rect.top - height - 4 : Math.min(rect.bottom + 4, window.innerHeight - height - 8)) + "px";
        }

        renderOptions() {
            const select = this.select;
            if (!select) return;
            const words = this.input.value.trim().toLocaleLowerCase().split(/\s+/).filter(Boolean);
            this.options.replaceChildren();
            for (const option of select.options) {
                if (option.hidden || option.disabled || option.closest("optgroup[disabled]")) continue;
                const caption = option.label.trim();
                if (!caption) continue;
                const searchable = (caption + " " + (option.closest("optgroup")?.label ?? "")).toLocaleLowerCase();
                if (!words.every(word => searchable.includes(word))) continue;
                const button = document.createElement("button");
                button.type = "button";
                button.textContent = caption;
                button.addEventListener("click", event => {
                    event.preventDefault();
                    if (select.selectedIndex !== option.index) {
                        select.selectedIndex = option.index;
                        select.dispatchEvent(new Event("change", { bubbles: true }));
                    }
                    this.close();
                    this.trigger.focus();
                });
                this.options.append(button);
            }
            if (!this.options.childElementCount) {
                const empty = document.createElement("p");
                empty.textContent = this.getAttribute("empty-label");
                this.options.append(empty);
            }
            this.position();
        }
    }

    if (!customElements.get("retail-select-search")) customElements.define("retail-select-search", SelectSearch);
})();
