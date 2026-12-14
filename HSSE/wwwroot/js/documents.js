// DocuFlow — écrans documentaires : aperçu du cartouche (Alpine) et éditeur riche (TipTap).
(function () {
  "use strict";

  const csrf = () => document.querySelector('meta[name="csrf-token"]')?.content || "";
  const toast = (message, options) => window.DocuFlow?.toast(message, options);

  /* ------------------------------------------------------------------ Assistant : aperçu du cartouche */
  document.addEventListener("alpine:init", () => {
    window.Alpine.data("docForm", () => ({
      title: "",
      department: "",
      classification: "Internal",
      validity: "24",
      mode: "online",
      code: "DPW-DKR-…",

      init() {
        const form = this.$el;
        this.title = form.querySelector('[name="Form.Title"]')?.value || "";
        this.department = form.querySelector('[name="Form.DepartmentId"]')?.value || "";
        this.classification = form.querySelector('[name="Form.Classification"]:checked')?.value || "Internal";
        this.validity = form.querySelector('[name="Form.ValidityMonths"]')?.value || "24";
        this.mode = form.querySelector('[name="Form.Mode"]:checked')?.value || "online";
        this.code = form.dataset.code || "DPW-DKR-…";
        if (form.dataset.edit !== "true") this.refreshCode();
      },

      get titleText() { return this.title.trim() || "Titre du document"; },
      get validityText() { return (this.validity || "—") + " mois"; },
      get isImport() { return this.mode === "import"; },
      get classificationText() {
        return { Internal: "Public interne", Restricted: "Restreint", Confidential: "Confidentiel" }[this.classification] || "";
      },

      refreshCode() {
        if (!this.department) { this.code = "DPW-DKR-…"; return; }
        const url = `/documents/code?departmentId=${encodeURIComponent(this.department)}&templateId=${encodeURIComponent(this.$el.dataset.templateId)}`;
        fetch(url, { credentials: "same-origin" })
          .then((r) => (r.ok ? r.text() : "DPW-DKR-…"))
          .then((code) => { this.code = code; })
          .catch(() => { /* hors ligne : aperçu inchangé */ });
      },
    }));
  });

  /* ------------------------------------------------------------------ Éditeur */
  function initEditor(root) {
    const documentId = root.dataset.documentId;
    const versionId = Number(root.dataset.versionId);
    let rowVersion = root.dataset.rowVersion;
    const backupKey = `df-draft-${versionId}`;
    const editors = new Map();
    let active = null;
    let dirty = false;
    let saving = null;
    let lastSaved = root.dataset.savedAt ? new Date(root.dataset.savedAt) : null;
    let failed = false;

    const stateEl = document.getElementById("save-state");
    const stateText = stateEl?.querySelector("span");
    const changeSummary = document.getElementById("change-summary");

    function relative(date) {
      const s = Math.round((Date.now() - date.getTime()) / 1000);
      if (s < 5) return "à l'instant";
      if (s < 60) return `il y a ${s} s`;
      const m = Math.round(s / 60);
      return m < 60 ? `il y a ${m} min` : `à ${date.toLocaleTimeString("fr-FR", { hour: "2-digit", minute: "2-digit" })}`;
    }

    function renderState() {
      if (!stateEl) return;
      stateEl.classList.toggle("save-state--error", failed);
      stateEl.classList.toggle("save-state--dirty", dirty && !failed);
      if (failed) stateText.textContent = navigator.onLine ? "Échec de l'enregistrement — nouvel essai…" : "Hors ligne — copie gardée sur cet appareil";
      else if (saving) stateText.textContent = "Enregistrement…";
      else if (dirty) stateText.textContent = "Modifications non enregistrées";
      else if (lastSaved) stateText.textContent = `Enregistré ${relative(lastSaved)}`;
      else stateText.textContent = "Aucune modification";
    }

    function collect() {
      const sections = {};
      editors.forEach((editor, key) => { sections[key] = editor.getHTML(); });
      return { versionId, rowVersion, changeSummary: changeSummary ? changeSummary.value : null, sections };
    }

    function markDirty() {
      dirty = true;
      try { localStorage.setItem(backupKey, JSON.stringify({ at: Date.now(), data: collect() })); } catch { /* quota */ }
      renderState();
    }

    async function save() {
      if (saving) return saving;
      if (!dirty) return true;
      const payload = collect();
      dirty = false;
      renderState();
      saving = fetch(`/documents/${documentId}/brouillon`, {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": csrf() },
        credentials: "same-origin",
        body: JSON.stringify(payload),
      })
        .then(async (response) => {
          if (response.ok) {
            const result = await response.json();
            rowVersion = result.rowVersion;
            lastSaved = new Date(result.savedAt);
            failed = false;
            if (!dirty) localStorage.removeItem(backupKey);
            return true;
          }
          const body = await response.json().catch(() => ({}));
          if (response.status === 409 || response.status === 403) {
            toast(body.error || "Le document ne peut plus être enregistré.", { tone: "danger", persistent: true, actionLabel: "Recharger", onAction: () => location.reload() });
            window.clearInterval(timer);
            failed = true;
            return false;
          }
          throw new Error(body.error || "save failed");
        })
        .catch(() => { dirty = true; failed = true; return false; })
        .finally(() => { saving = null; renderState(); });
      return saving;
    }

    // Sections : un éditeur par section, initialisé avec le HTML enregistré.
    root.querySelectorAll("[data-section]").forEach((host) => {
      const key = host.dataset.section;
      const source = document.getElementById(`content-${key}`);
      const editor = window.DocuFlowEditor.create(host, {
        content: source ? source.innerHTML : "",
        label: host.dataset.label,
        placeholder: host.dataset.placeholder,
        onUpdate: () => { markDirty(); refreshToolbar(); },
        onFocus: (e) => { active = e; refreshToolbar(); },
        onSelection: () => refreshToolbar(),
      });
      editors.set(key, editor);
      if (!active) active = editor;
    });

    changeSummary?.addEventListener("input", markDirty);

    // Copie locale plus récente que le serveur (coupure réseau précédente) : proposer de la restaurer.
    try {
      const backup = JSON.parse(localStorage.getItem(backupKey) || "null");
      if (backup && (!lastSaved || backup.at > lastSaved.getTime())) {
        toast("Une copie non envoyée de ce brouillon existe sur cet appareil.", {
          persistent: true,
          actionLabel: "Restaurer",
          onAction: () => {
            Object.entries(backup.data.sections || {}).forEach(([key, html]) => editors.get(key)?.commands.setContent(html, { emitUpdate: false }));
            if (changeSummary && backup.data.changeSummary != null) changeSummary.value = backup.data.changeSummary;
            markDirty();
            save();
          },
        });
      }
    } catch { /* copie illisible : ignorée */ }

    /* --- Barre d'outils --- */
    const commands = {
      bold: (c) => c.toggleBold(),
      italic: (c) => c.toggleItalic(),
      underline: (c) => c.toggleUnderline(),
      strike: (c) => c.toggleStrike(),
      h3: (c) => c.toggleHeading({ level: 3 }),
      h4: (c) => c.toggleHeading({ level: 4 }),
      bullet: (c) => c.toggleBulletList(),
      ordered: (c) => c.toggleOrderedList(),
      quote: (c) => c.toggleBlockquote(),
      hr: (c) => c.setHorizontalRule(),
      table: (c) => c.insertTable({ rows: 3, cols: 3, withHeaderRow: true }),
      undo: (c) => c.undo(),
      redo: (c) => c.redo(),
    };
    const activeChecks = {
      bold: (e) => e.isActive("bold"), italic: (e) => e.isActive("italic"), underline: (e) => e.isActive("underline"),
      strike: (e) => e.isActive("strike"), h3: (e) => e.isActive("heading", { level: 3 }), h4: (e) => e.isActive("heading", { level: 4 }),
      bullet: (e) => e.isActive("bulletList"), ordered: (e) => e.isActive("orderedList"), quote: (e) => e.isActive("blockquote"),
      "callout-info": (e) => e.isActive("callout", { variant: "info" }),
      "callout-warning": (e) => e.isActive("callout", { variant: "warning" }),
      "callout-danger": (e) => e.isActive("callout", { variant: "danger" }),
      link: (e) => e.isActive("link"),
    };

    function refreshToolbar() {
      if (!active) return;
      document.querySelectorAll("[data-cmd]").forEach((button) => {
        const check = activeChecks[button.dataset.cmd];
        if (check) button.setAttribute("aria-pressed", check(active) ? "true" : "false");
      });
      const undo = document.querySelector('[data-cmd="undo"]');
      const redo = document.querySelector('[data-cmd="redo"]');
      if (undo) undo.disabled = !active.can().undo();
      if (redo) redo.disabled = !active.can().redo();
    }

    document.querySelector(".toolbar")?.addEventListener("mousedown", (e) => {
      if (e.target.closest("[data-cmd]")) e.preventDefault(); // garder la sélection dans l'éditeur
    });
    document.querySelector(".toolbar")?.addEventListener("click", (e) => {
      const button = e.target.closest("[data-cmd]");
      if (!button || !active) return;
      const cmd = button.dataset.cmd;
      if (cmd.startsWith("callout-")) {
        const variant = cmd.slice(8);
        if (active.isActive("callout", { variant })) active.chain().focus().unsetCallout().run();
        else if (active.isActive("callout")) active.chain().focus().updateAttributes("callout", { variant }).run();
        else active.chain().focus().setCallout(variant).run();
      } else if (cmd === "link") {
        if (active.isActive("link")) { active.chain().focus().unsetLink().run(); }
        else {
          const url = window.prompt("Adresse du lien (https://…)", "https://");
          if (url && /^(https?:\/\/|mailto:)/i.test(url)) active.chain().focus().extendMarkRange("link").setLink({ href: url }).run();
        }
      } else if (cmd === "image") {
        document.getElementById("image-input")?.click();
        return;
      } else if (commands[cmd]) {
        commands[cmd](active.chain().focus()).run();
      }
      refreshToolbar();
    });

    /* --- Images : compression côté client (1920 px, qualité 0,8) puis envoi --- */
    async function compress(file) {
      if (!file.type.startsWith("image/")) return file;
      const bitmap = await createImageBitmap(file).catch(() => null);
      if (!bitmap) return file;
      const scale = Math.min(1, 1920 / Math.max(bitmap.width, bitmap.height));
      const canvas = document.createElement("canvas");
      canvas.width = Math.round(bitmap.width * scale);
      canvas.height = Math.round(bitmap.height * scale);
      canvas.getContext("2d").drawImage(bitmap, 0, 0, canvas.width, canvas.height);
      const blob = await new Promise((resolve) => canvas.toBlob(resolve, "image/jpeg", 0.8));
      return blob && blob.size < file.size ? new File([blob], file.name.replace(/\.\w+$/, ".jpg"), { type: "image/jpeg" }) : file;
    }

    document.getElementById("image-input")?.addEventListener("change", async (e) => {
      const file = e.target.files?.[0];
      e.target.value = "";
      if (!file || !active) return;
      const target = active;
      const body = new FormData();
      body.append("file", await compress(file));
      toast("Envoi de l'image…");
      const response = await fetch(`/documents/${documentId}/images`, {
        method: "POST", headers: { "X-CSRF-TOKEN": csrf() }, body, credentials: "same-origin",
      }).catch(() => null);
      if (!response || !response.ok) {
        const error = response ? (await response.json().catch(() => ({}))).error : null;
        toast(error || "L'image n'a pas pu être envoyée.", { tone: "danger" });
        return;
      }
      const { url } = await response.json();
      target.chain().focus().setImage({ src: url, alt: file.name.replace(/\.\w+$/, "") }).run();
    });

    /* --- Navigation entre sections --- */
    // Deux sommaires : barre latérale (desktop) et menu repliable (mobile).
    const links = [...document.querySelectorAll(".editor-nav__link")].filter((a) => a.getAttribute("href").startsWith("#"));
    const observer = new IntersectionObserver((entries) => {
      entries.forEach((entry) => {
        if (!entry.isIntersecting) return;
        links.forEach((a) => a.classList.toggle("is-active", a.getAttribute("href") === `#${entry.target.id}`));
      });
    }, { rootMargin: "-140px 0px -60% 0px" });
    // Mobile : le sommaire se referme après le choix d'une section.
    document.querySelectorAll(".editor-toc a").forEach((a) => a.addEventListener("click", () => a.closest("details")?.removeAttribute("open")));
    document.querySelectorAll(".editor-section").forEach((s) => observer.observe(s));

    /* --- Enregistrement automatique toutes les 10 s, et avant de partir --- */
    const timer = window.setInterval(() => { if (dirty || failed) save(); }, 10000);
    window.setInterval(renderState, 1000);
    window.addEventListener("online", () => save());
    document.addEventListener("keydown", (e) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "s") { e.preventDefault(); save(); }
    });
    window.addEventListener("beforeunload", (e) => {
      if (dirty || saving) { e.preventDefault(); e.returnValue = ""; }
    });
    document.getElementById("save-now")?.addEventListener("click", () => save());

    // Soumission : on enregistre d'abord, puis on envoie le formulaire.
    document.getElementById("submit-form")?.addEventListener("submit", async (e) => {
      if (e.target.dataset.saved === "true") return;
      e.preventDefault();
      const ok = (await save()) !== false && !dirty;
      if (!ok) {
        toast("Enregistrez le brouillon avant de soumettre (connexion requise).", { tone: "danger" });
        e.target.querySelectorAll('[aria-busy="true"]').forEach((b) => b.removeAttribute("aria-busy"));
        delete e.target.dataset.submitting;
        return;
      }
      e.target.dataset.saved = "true";
      window.removeEventListener("beforeunload", () => {});
      dirty = false;
      e.target.submit();
    });

    renderState();
    refreshToolbar();
  }

  /* ------------------------------------------------------------------ Écran de validation */
  function initDecision(form) {
    const comment = form.querySelector("#decision-comment");
    const error = form.querySelector("#comment-error");
    const approve = form.querySelector("[data-approve]");
    const required = [...form.querySelectorAll('input[name="Checked"][data-required="true"]')];

    // « Valider » reste grisé tant que la checklist HSSE obligatoire n'est pas complète.
    const refresh = () => {
      if (!approve || required.length === 0) return;
      const missing = required.filter((c) => !c.checked).length;
      approve.disabled = missing > 0;
      approve.title = missing > 0 ? `${missing} point(s) de checklist à cocher` : "";
    };
    required.forEach((c) => c.addEventListener("change", refresh));
    refresh();

    form.addEventListener("submit", (e) => {
      const submitter = e.submitter;
      if (submitter?.hasAttribute("data-needs-comment") && comment.value.trim().length < 5) {
        e.preventDefault();
        submitter.closest("dialog")?.close();
        error.hidden = false;
        comment.setAttribute("aria-invalid", "true");
        comment.focus();
      }
    });
    comment.addEventListener("input", () => {
      if (comment.value.trim().length >= 5) { error.hidden = true; comment.removeAttribute("aria-invalid"); }
    });
  }

  /* ------------------------------------------------------------------ Lecture obligatoire avant signature */
  function initReader(reader) {
    if (reader.dataset.signed === "true") return;
    const min = Number(reader.dataset.minSeconds || 0);
    let elapsed = Number(reader.dataset.elapsed || 0);
    const key = `df-read-end-${location.pathname}`;
    let reachedEnd = sessionStorage.getItem(key) === "1";
    const bar = document.getElementById("read-bar");
    const status = document.getElementById("read-status");
    const button = document.getElementById("open-sign");
    const scrolled = document.getElementById("scrolled-to-end");

    function update() {
      const rect = reader.getBoundingClientRect();
      let progress = reachedEnd ? 1 : Math.min(1, Math.max(0, (window.innerHeight - rect.top) / rect.height));
      // Second critère (si l'observateur ne s'est pas déclenché) : le bas du document est à l'écran.
      if (!reachedEnd && progress >= 0.98) {
        reachedEnd = true;
        sessionStorage.setItem(key, "1");
        progress = 1;
      }
      if (bar) bar.style.width = `${Math.round(progress * 100)}%`;
      const left = Math.max(0, min - elapsed);
      const ready = reachedEnd && left === 0;
      button.disabled = !ready;
      scrolled.value = reachedEnd ? "true" : "false";
      status.textContent = ready ? "Lecture terminée : vous pouvez signer."
        : !reachedEnd ? `Lecture : ${Math.round(progress * 100)} % — faites défiler jusqu'à la fin.`
        : `Encore ${left} s de lecture minimum.`;
    }

    new IntersectionObserver((entries) => {
      if (entries.some((e) => e.isIntersecting)) {
        reachedEnd = true;
        sessionStorage.setItem(key, "1");
        update();
      }
    }).observe(document.getElementById("read-end"));

    window.setInterval(() => { elapsed++; update(); }, 1000);
    window.addEventListener("scroll", update, { passive: true });

    // Mode de confirmation : clavier numérique pour le PIN.
    const secret = document.getElementById("sign-secret");
    document.querySelectorAll('#sign-form input[name="Method"]').forEach((radio) => radio.addEventListener("change", () => {
      const pin = radio.value === "pin" && radio.checked;
      secret.inputMode = pin ? "numeric" : "text";
      secret.placeholder = pin ? "Votre code PIN" : "Votre mot de passe";
      secret.value = "";
      secret.focus();
    }));
    update();

    // Retour après une erreur de signature : on rouvre directement la feuille.
    if (location.hash === "#signer" && !button.disabled) document.getElementById("sign-sheet")?.showModal();
  }

  document.addEventListener("DOMContentLoaded", () => {
    const reader = document.getElementById("reader");
    if (reader && reader.dataset.minSeconds) initReader(reader);
    const root = document.getElementById("doc-editor");
    if (root && window.DocuFlowEditor) initEditor(root);
    const decision = document.querySelector("[data-decision-form]");
    if (decision) initDecision(decision);
  });
})();
