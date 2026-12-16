// DP World DocuFlow — comportements communs (sans dépendance, compatible CSP : aucun eval).
// Les composants Alpine sont déclarés ici (build CSP d'Alpine : x-data="nom" uniquement).
(function () {
  "use strict";

  const DocuFlow = (window.DocuFlow = window.DocuFlow || {});

  /* ---------- Thème clair / sombre / auto ---------- */
  const systemDark = window.matchMedia("(prefers-color-scheme: dark)");

  function resolveTheme(pref) {
    return pref === "dark" || (pref === "auto" && systemDark.matches) ? "dark" : "light";
  }

  DocuFlow.setTheme = function (pref) {
    if (!["light", "dark", "auto"].includes(pref)) pref = "auto";
    const root = document.documentElement;
    root.dataset.themePref = pref;
    root.dataset.theme = resolveTheme(pref);
    try { localStorage.setItem("df-theme", pref); } catch { /* navigation privée */ }
    const meta = document.querySelector('meta[name="theme-color"]');
    if (meta) meta.content = root.dataset.theme === "dark" ? "#0f0d14" : "#3e3c90";
  };

  // Enregistre le thème sur le compte (sinon la préférence du compte reprendrait la main à la page suivante).
  DocuFlow.saveTheme = function (pref) {
    DocuFlow.setTheme(pref);
    const token = document.querySelector('meta[name="csrf-token"]')?.content;
    const body = new URLSearchParams({ theme: pref });
    return fetch("/profil/theme", {
      method: "POST",
      headers: { "X-CSRF-TOKEN": token || "", "HX-Request": "true" },
      body,
      credentials: "same-origin",
    }).catch(() => { /* hors ligne : la préférence locale reste appliquée */ });
  };

  systemDark.addEventListener("change", () => {
    const pref = document.documentElement.dataset.themePref || "auto";
    if (pref === "auto") DocuFlow.setTheme("auto");
  });

  document.addEventListener("change", (event) => {
    const input = event.target;
    if (input instanceof HTMLInputElement && input.closest("[data-theme-picker]")) {
      DocuFlow.setTheme(input.value);
    }
  });

  /* ---------- Toasts ---------- */
  DocuFlow.toast = function (message, options = {}) {
    const region = document.getElementById("toast-region");
    if (!region || !message) return;

    const toast = document.createElement("div");
    toast.className = "toast" + (options.tone === "danger" ? " toast--danger" : "");
    toast.setAttribute("role", options.tone === "danger" ? "alert" : "status");

    const icon = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    icon.setAttribute("class", "icon");
    icon.setAttribute("aria-hidden", "true");
    const use = document.createElementNS("http://www.w3.org/2000/svg", "use");
    use.setAttribute("href", (DocuFlow.sprite || "/icons/sprite.svg") + "#" + (options.tone === "danger" ? "circle-alert" : "circle-check"));
    icon.appendChild(use);
    toast.appendChild(icon);

    const text = document.createElement("span");
    text.textContent = message;
    toast.appendChild(text);

    const dismiss = () => {
      toast.classList.add("is-leaving");
      setTimeout(() => toast.remove(), 220);
    };

    if (options.actionLabel) {
      const button = document.createElement("button");
      button.type = "button";
      button.className = "toast__action";
      button.textContent = options.actionLabel;
      button.addEventListener("click", () => {
        if (typeof options.onAction === "function") options.onAction();
        dismiss();
      });
      toast.appendChild(button);
    }

    region.appendChild(toast);
    if (!options.persistent) {
      // Le délai se met en pause sous le pointeur et quand l'onglet est caché : un message n'expire pas sans avoir été vu.
      let remaining = options.duration || 5000;
      let timer = 0;
      let startedAt = 0;
      const start = () => {
        if (document.hidden || timer) return;
        startedAt = Date.now();
        timer = setTimeout(close, remaining);
      };
      const pause = () => {
        if (!timer) return;
        clearTimeout(timer);
        timer = 0;
        remaining -= Date.now() - startedAt;
      };
      const onVisibility = () => (document.hidden ? pause() : start());
      function close() {
        document.removeEventListener("visibilitychange", onVisibility);
        dismiss();
      }
      toast.addEventListener("pointerenter", pause);
      toast.addEventListener("pointerleave", start);
      document.addEventListener("visibilitychange", onVisibility);
      start();
    }
    return { dismiss };
  };

  /* ---------- Dialogues natifs : modale, bottom sheet, tiroir ---------- */
  document.addEventListener("click", (event) => {
    const opener = event.target.closest("[data-open-dialog]");
    if (opener) {
      const dialog = document.getElementById(opener.dataset.openDialog);
      if (dialog && typeof dialog.showModal === "function" && !dialog.open) {
        event.preventDefault();
        dialog.showModal();
      }
      return;
    }

    const closer = event.target.closest("[data-close-dialog]");
    if (closer) {
      closer.closest("dialog")?.close();
      return;
    }

    // Clic sur le voile (en dehors du panneau) : fermeture.
    if (event.target instanceof HTMLDialogElement) {
      const rect = event.target.firstElementChild?.getBoundingClientRect();
      if (!rect || event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom) {
        event.target.close();
      }
    }

    if (event.target.closest("[data-open-palette]")) {
      event.preventDefault();
      window.dispatchEvent(new CustomEvent("df:palette"));
    }

    const toastDemo = event.target.closest("[data-toast-demo]");
    if (toastDemo) {
      DocuFlow.toast(toastDemo.dataset.toastDemo, {
        actionLabel: toastDemo.dataset.toastAction,
        tone: toastDemo.dataset.toastTone,
      });
    }
  });

  // Bottom sheet : glisser la poignée vers le bas pour fermer.
  // Un geste rapide suffit (vitesse), pas besoin de tirer loin ; vers le haut, la feuille résiste au lieu de bloquer net.
  document.addEventListener("pointerdown", (event) => {
    const handle = event.target.closest(".sheet__handle");
    if (!handle || handle.dataset.dragging) return; // un deuxième doigt ne reprend pas le geste
    const panel = handle.closest(".sheet__panel");
    const dialog = handle.closest("dialog");
    const startY = event.clientY;
    const startTime = performance.now();
    let delta = 0;
    handle.dataset.dragging = "1";
    handle.setPointerCapture(event.pointerId);
    panel.style.transition = "none";

    const move = (e) => {
      if (e.pointerId !== event.pointerId) return;
      const raw = e.clientY - startY;
      delta = raw >= 0 ? raw : -Math.sqrt(-raw) * 2;
      panel.style.transform = `translateY(${delta}px)`;
    };
    const end = () => {
      handle.removeEventListener("pointermove", move);
      delete handle.dataset.dragging;
      panel.style.transition = "";
      const velocity = Math.max(0, delta) / Math.max(1, performance.now() - startTime);
      if (delta > Math.min(140, panel.offsetHeight * 0.3) || (delta > 8 && velocity > 0.11)) {
        panel.style.transform = "translateY(100%)";
        setTimeout(() => { dialog.close(); panel.style.transform = ""; }, 240);
      } else {
        panel.style.transform = "";
      }
    };
    handle.addEventListener("pointermove", move);
    handle.addEventListener("pointerup", end, { once: true });
    handle.addEventListener("pointercancel", end, { once: true });
  });

  // Échap sur un sheet : laisser l'animation native ; rien d'autre à faire.

  // Confirmation simple avant une action irréversible (formulaire marqué data-confirm).
  document.addEventListener("submit", (event) => {
    const form = event.target;
    if (form instanceof HTMLFormElement && form.dataset.confirm && !window.confirm(form.dataset.confirm)) {
      event.preventDefault();
    }
  }, true);

  // Bouton « Copier » : data-copy="#id-du-champ".
  document.addEventListener("click", async (event) => {
    const button = event.target.closest("[data-copy]");
    if (!button) return;
    const source = document.querySelector(button.dataset.copy);
    if (!source) return;
    try {
      await navigator.clipboard.writeText(source.value ?? source.textContent ?? "");
      DocuFlow.toast("Copié dans le presse-papiers.");
    } catch {
      source.select?.();
      DocuFlow.toast("Copie impossible : sélectionnez le texte puis Ctrl C.", { tone: "danger" });
    }
  });

  // « Page précédente » sans URL javascript: (interdite par la CSP).
  document.addEventListener("click", (event) => {
    const back = event.target.closest("[data-history-back]");
    if (back && window.history.length > 1) {
      event.preventDefault();
      window.history.back();
    }
  });

  /* ---------- Validation côté client ----------
     Lit les attributs data-val-* générés par ASP.NET Core (mêmes règles et messages que le serveur),
     sans jQuery. Le serveur revalide toujours. */
  function fieldError(input) {
    const value = input.type === "checkbox" ? (input.checked ? "on" : "") : input.value.trim();
    const d = input.dataset;
    if (d.valRequired !== undefined && !value && input.type !== "checkbox") return d.valRequired;
    if (!value) return "";
    if (d.valLength !== undefined) {
      const min = Number(d.valLengthMin || 0), max = Number(d.valLengthMax || Infinity);
      if (value.length < min || value.length > max) return d.valLength;
    }
    if (d.valEqualto !== undefined) {
      const otherName = (d.valEqualtoOther || "").replace("*.", input.name.replace(/[^.]*$/, ""));
      const other = input.form?.querySelector(`[name="${CSS.escape(otherName)}"]`);
      if (other && other.value !== input.value) return d.valEqualto;
    }
    if (d.valEmail !== undefined && !/^[^@\s]+@[^@\s]+$/.test(value)) return d.valEmail;
    return "";
  }

  function showError(input, message) {
    const holder = input.form?.querySelector(`[data-valmsg-for="${CSS.escape(input.name)}"]`);
    input.setAttribute("aria-invalid", message ? "true" : "false");
    input.classList.toggle("input-validation-error", !!message);
    if (holder) {
      holder.textContent = message;
      holder.classList.toggle("field-validation-error", !!message);
      holder.classList.toggle("field-validation-valid", !message);
    }
  }

  function validateForm(form) {
    let first = null;
    form.querySelectorAll("[data-val='true']").forEach((input) => {
      const message = fieldError(input);
      showError(input, message);
      if (message && !first) first = input;
    });
    if (first) first.focus();
    return !first;
  }

  document.addEventListener("focusout", (event) => {
    const input = event.target;
    if (input instanceof HTMLInputElement && input.dataset.val === "true" && input.getAttribute("aria-invalid") === "true") {
      showError(input, fieldError(input));
    }
  });

  /* ---------- Formulaires : un seul envoi ---------- */
  document.addEventListener("submit", (event) => {
    const form = event.target;
    if (event.defaultPrevented) return; // un script de la page a déjà bloqué l'envoi
    if (!(form instanceof HTMLFormElement) || form.hasAttribute("hx-post") || form.method === "dialog") return;
    if (!validateForm(form)) {
      event.preventDefault();
      return;
    }
    if (form.dataset.submitting === "true") {
      event.preventDefault();
      return;
    }
    form.dataset.submitting = "true";
    const submitter = event.submitter || form.querySelector('[type="submit"]');
    if (submitter) submitter.setAttribute("aria-busy", "true");
  });
  // Retour arrière (bfcache) : réactiver les boutons.
  window.addEventListener("pageshow", () => {
    document.querySelectorAll("form[data-submitting]").forEach((f) => delete f.dataset.submitting);
    document.querySelectorAll('[aria-busy="true"]').forEach((b) => b.removeAttribute("aria-busy"));
  });

  /* ---------- htmx : jeton anti-falsification ---------- */
  document.addEventListener("htmx:configRequest", (event) => {
    const token = document.querySelector('meta[name="csrf-token"]')?.content;
    if (token) event.detail.headers["X-CSRF-TOKEN"] = token;
    // GET : on retire les paramètres vides (URL partageable et lisible : /documents?q=epi).
    if (event.detail.verb === "get" && event.detail.formData) {
      for (const [key, value] of [...event.detail.formData.entries()]) {
        if (value === "") event.detail.formData.delete(key);
      }
    }
  });
  document.addEventListener("htmx:responseError", () => {
    DocuFlow.toast("L'action n'a pas abouti. Réessayez dans un instant.", { tone: "danger" });
  });
  document.addEventListener("htmx:sendError", () => {
    DocuFlow.toast("Connexion impossible. Vérifiez le réseau.", { tone: "danger" });
  });

  /* ---------- Réseau ---------- */
  function updateNetwork() {
    const badge = document.getElementById("net-status");
    if (badge) badge.hidden = navigator.onLine;
  }
  window.addEventListener("online", () => { updateNetwork(); DocuFlow.toast("Connexion rétablie"); });
  window.addEventListener("offline", updateNetwork);

  document.addEventListener("DOMContentLoaded", () => {
    DocuFlow.sprite = document.documentElement.dataset.sprite;
    updateNetwork();
    document.querySelectorAll("[data-flash]").forEach((el) => {
      DocuFlow.toast(el.dataset.flash, { tone: el.dataset.flashTone });
      el.remove();
    });
  });

  /* ---------- Composants Alpine ---------- */
  function normalize(value) {
    return (value || "").normalize("NFD").replace(/[̀-ͯ]/g, "").toLowerCase().trim();
  }

  document.addEventListener("alpine:init", () => {
    const Alpine = window.Alpine;

    // Palette de commandes Ctrl K / ⌘ K.
    Alpine.data("palette", () => ({
      query: "",
      active: 0,
      items: [],
      remote: [],
      searchTimer: null,

      init() {
        const data = document.getElementById("palette-data");
        this.items = data ? JSON.parse(data.textContent) : [];
        window.addEventListener("df:palette", () => this.open());
        document.addEventListener("keydown", (e) => {
          if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
            e.preventDefault();
            this.$refs.dialog.open ? this.close() : this.open();
          }
        });
      },

      get results() {
        const q = normalize(this.query);
        if (!q) return this.items;
        const terms = q.split(/\s+/);
        // Les correspondances sur le libellé passent avant celles sur les mots-clés.
        return this.items
          .map((item) => {
            const label = normalize(item.label);
            const haystack = normalize(item.label + " " + (item.group || "") + " " + (item.keywords || ""));
            if (!terms.every((t) => haystack.includes(t))) return null;
            const score = terms.filter((t) => label.includes(t)).length * 10 + (label.startsWith(terms[0]) ? 5 : 0);
            return { item, score };
          })
          .filter(Boolean)
          .sort((a, b) => b.score - a.score)
          .map((r) => r.item)
          .concat(this.remote);
      },

      get empty() { return this.results.length === 0; },

      open() {
        this.query = "";
        this.remote = [];
        this.active = 0;
        this.$refs.dialog.showModal();
        this.$nextTick(() => this.$refs.input.focus());
      },

      close() { this.$refs.dialog.close(); },

      isActive(index) { return index === this.active; },
      hover(index) { this.active = index; },

      // Documents : recherche serveur (droits d'accès appliqués côté serveur), en plus des pages.
      onInput() {
        this.active = 0;
        window.clearTimeout(this.searchTimer);
        const q = this.query.trim();
        if (q.length < 2) { this.remote = []; return; }
        this.searchTimer = window.setTimeout(() => {
          fetch("/api/recherche?q=" + encodeURIComponent(q), { credentials: "same-origin" })
            .then((r) => (r.ok ? r.json() : []))
            .then((docs) => { if (this.query.trim() === q) this.remote = docs; })
            .catch(() => { this.remote = []; });
        }, 200);
      },

      onKey(e) {
        const count = this.results.length;
        if (e.key === "ArrowDown") { e.preventDefault(); this.active = count ? (this.active + 1) % count : 0; this.scroll(); }
        else if (e.key === "ArrowUp") { e.preventDefault(); this.active = count ? (this.active - 1 + count) % count : 0; this.scroll(); }
        else if (e.key === "Enter") { e.preventDefault(); const item = this.results[this.active]; if (item) this.go(item); }
      },

      scroll() {
        this.$nextTick(() => this.$refs.list.querySelector(".is-active")?.scrollIntoView({ block: "nearest" }));
      },

      go(item) {
        if (item.action === "theme") { DocuFlow.saveTheme(item.value); this.close(); DocuFlow.toast("Thème appliqué"); return; }
        window.location.href = item.url;
      },
    }));

    // Menu déroulant (avatar, actions).
    Alpine.data("menu", () => ({
      open: false,
      toggle() { this.open = !this.open; },
      close() { this.open = false; },
    }));

    // Onglets accessibles (aria-selected).
    Alpine.data("tabs", () => ({
      active: "",
      init() { this.active = this.$el.dataset.initial || ""; },
      select(key) { this.active = key; },
      is(key) { return this.active === key; },
    }));

    // Chips de filtre (démo du catalogue).
    Alpine.data("chipGroup", () => ({
      active: "all",
      init() { this.active = this.$el.dataset.initial || "all"; },
      select(key) { this.active = key; },
      is(key) { return this.active === key; },
    }));

    // Connexion : remplissage des comptes de démonstration, afficher le mot de passe.
    Alpine.data("loginForm", () => ({
      reveal: false,
      toggleReveal() { this.reveal = !this.reveal; },
      get passwordType() { return this.reveal ? "text" : "password"; },
      get revealLabel() { return this.reveal ? "Masquer le mot de passe" : "Afficher le mot de passe"; },
      fill(login, password) {
        this.$refs.login.value = login;
        this.$refs.password.value = password;
        this.$refs.submit.focus();
      },
    }));

    // Sélecteur de date en bande.
    Alpine.data("dateStrip", () => ({
      selected: "",
      init() { this.selected = this.$el.dataset.initial || ""; },
      select(day) { this.selected = day; },
      is(day) { return this.selected === day; },
    }));

    // Uploader glisser-déposer avec aperçus.
    Alpine.data("uploader", () => ({
      files: [],
      over: false,
      onDragOver() { this.over = true; },
      onDragLeave() { this.over = false; },
      onDrop(event) { this.over = false; this.add(event.dataTransfer.files); },
      onChange(event) { this.add(event.target.files); },
      add(list) {
        for (const file of Array.from(list || [])) {
          this.files.push({
            name: file.name,
            image: file.type.startsWith("image/"),
            url: file.type.startsWith("image/") ? URL.createObjectURL(file) : "",
          });
        }
      },
      remove(index) {
        const [file] = this.files.splice(index, 1);
        if (file && file.url) URL.revokeObjectURL(file.url);
      },
      get hasFiles() { return this.files.length > 0; },
    }));

    // Pad de signature manuscrite (canvas). L'image PNG part dans le champ caché nommé par data-input.
    Alpine.data("signaturePad", () => ({
      empty: true,
      drawing: false,
      ctx: null,

      init() {
        const canvas = this.$refs.canvas;
        const resize = () => {
          const ratio = Math.max(window.devicePixelRatio || 1, 1);
          const rect = canvas.getBoundingClientRect();
          canvas.width = rect.width * ratio;
          canvas.height = rect.height * ratio;
          this.ctx = canvas.getContext("2d");
          this.ctx.scale(ratio, ratio);
          this.ctx.lineWidth = 2.4;
          this.ctx.lineCap = "round";
          this.ctx.lineJoin = "round";
          this.ctx.strokeStyle = getComputedStyle(canvas).color;
          this.empty = true;
        };
        resize();
        window.addEventListener("resize", resize);
        // Pad dans un bloc replié ou une feuille fermée : taille recalculée à l'ouverture.
        this.$el.closest("details")?.addEventListener("toggle", resize);

        canvas.addEventListener("pointerdown", (e) => {
          canvas.setPointerCapture(e.pointerId);
          this.drawing = true;
          const p = this.point(e);
          this.ctx.beginPath();
          this.ctx.moveTo(p.x, p.y);
        });
        canvas.addEventListener("pointermove", (e) => {
          if (!this.drawing) return;
          const p = this.point(e);
          this.ctx.lineTo(p.x, p.y);
          this.ctx.stroke();
          this.empty = false;
        });
        const stop = () => {
          if (!this.drawing) return;
          this.drawing = false;
          this.save();
        };
        canvas.addEventListener("pointerup", stop);
        canvas.addEventListener("pointercancel", stop);
      },

      point(e) {
        const rect = this.$refs.canvas.getBoundingClientRect();
        return { x: e.clientX - rect.left, y: e.clientY - rect.top };
      },

      save() {
        const input = this.$refs.output;
        if (input) input.value = this.empty ? "" : this.$refs.canvas.toDataURL("image/png");
      },

      clear() {
        const canvas = this.$refs.canvas;
        this.ctx.clearRect(0, 0, canvas.width, canvas.height);
        this.empty = true;
        this.save();
      },
    }));
  });
})();

// Onglets : garde l'onglet actif visible quand la bande défile (téléphone)
(function () {
  "use strict";
  function reveal() {
    document.querySelectorAll(".tabs").forEach(function (bar) {
      var active = bar.querySelector('.tab[aria-selected="true"]');
      if (!active) return;
      var left = active.offsetLeft - bar.offsetLeft;
      var target = left - (bar.clientWidth - active.offsetWidth) / 2;
      bar.scrollLeft = Math.max(0, target);
    });
  }
  document.addEventListener("DOMContentLoaded", reveal);
  document.addEventListener("htmx:afterSettle", reveal);
})();
