// DocuFlow — évidences : formulaire mobile (caméra, GPS, compression) et file hors ligne de la galerie.
(function () {
  "use strict";

  const toast = (message, options) => window.DocuFlow?.toast(message, options);
  const csrf = () => document.querySelector('meta[name="csrf-token"]')?.content || "";
  const uuid = () => (crypto.randomUUID ? crypto.randomUUID()
    : "xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx".replace(/[xy]/g, (c) => {
        const r = (crypto.getRandomValues(new Uint8Array(1))[0] & 15);
        return (c === "x" ? r : (r & 3) | 8).toString(16);
      }));

  /** Compression côté client : 1920 px maximum, JPEG qualité 0,8 (les métadonnées EXIF disparaissent). */
  async function compress(file) {
    if (!file.type.startsWith("image/")) return { blob: file, name: file.name };
    const bitmap = await createImageBitmap(file).catch(() => null);
    if (!bitmap) return { blob: file, name: file.name };
    const scale = Math.min(1, 1920 / Math.max(bitmap.width, bitmap.height));
    const canvas = document.createElement("canvas");
    canvas.width = Math.round(bitmap.width * scale);
    canvas.height = Math.round(bitmap.height * scale);
    canvas.getContext("2d").drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    const blob = await new Promise((resolve) => canvas.toBlob(resolve, "image/jpeg", 0.8));
    return blob && blob.size < file.size
      ? { blob, name: file.name.replace(/\.\w+$/, "") + ".jpg" }
      : { blob: file, name: file.name };
  }

  /* ------------------------------------------------------------------ Formulaire */
  function initForm(form) {
    const $ = (id) => document.getElementById(id);
    const fileInput = $("ev-file");
    const preview = $("ev-preview");
    const fileError = $("ev-file-error");
    let prepared = null;
    let previewUrl = null;

    const types = {
      Photo: { accept: "image/*", capture: "environment", title: "Prendre une photo", hint: "ou choisir une image · compressée avant l'envoi" },
      InterventionReport: { accept: ".pdf,.docx,image/*", title: "Joindre le rapport", hint: "PDF, Word ou photo · 20 Mo max" },
      MeetingMinutes: { accept: ".pdf,.docx", title: "Joindre le compte-rendu", hint: "PDF ou Word · 20 Mo max" },
      SupportingDocument: { accept: ".pdf,.docx,.xlsx,image/*", title: "Joindre le justificatif", hint: "PDF, image, Word, Excel · 20 Mo max" },
    };
    const currentType = () => form.querySelector('input[name="Type"]:checked')?.value || "Photo";

    function applyType() {
      const t = types[currentType()];
      fileInput.accept = t.accept;
      if (t.capture) fileInput.setAttribute("capture", t.capture); else fileInput.removeAttribute("capture");
      $("ev-drop-title").textContent = t.title;
      $("ev-drop-hint").textContent = t.hint;
    }
    form.querySelectorAll('input[name="Type"]').forEach((r) => r.addEventListener("change", () => { applyType(); clearFile(); }));
    applyType();

    function clearFile() {
      prepared = null;
      fileInput.value = "";
      preview.hidden = true;
      preview.innerHTML = "";
      if (previewUrl) URL.revokeObjectURL(previewUrl);
    }

    function showPreview(name, blob) {
      preview.innerHTML = "";
      const box = document.createElement("div");
      box.className = "preview";
      if (blob.type.startsWith("image/")) {
        previewUrl = URL.createObjectURL(blob);
        const img = document.createElement("img");
        img.src = previewUrl;
        img.alt = "";
        box.appendChild(img);
      }
      const label = document.createElement("span");
      label.className = "preview__name";
      label.textContent = `${name} · ${Math.round(blob.size / 1024)} Ko`;
      box.appendChild(label);
      preview.appendChild(box);
      preview.hidden = false;
    }

    async function onFile(file) {
      fileError.hidden = true;
      if (!file) return;
      if (file.size > 20 * 1024 * 1024) {
        fileError.textContent = "Fichier trop volumineux : 20 Mo maximum.";
        fileError.hidden = false;
        return;
      }
      prepared = await compress(file);
      showPreview(prepared.name, prepared.blob);
      $("ev-captured").value = new Date().toISOString();
      if (!$("ev-title").value && currentType() !== "Photo") $("ev-title").value = file.name.replace(/\.\w+$/, "").replace(/[-_]+/g, " ");
      if (currentType() === "Photo" && !$("ev-lat").value) locate();
    }
    fileInput.addEventListener("change", () => onFile(fileInput.files?.[0]));

    const drop = $("ev-drop");
    drop.addEventListener("dragover", (e) => { e.preventDefault(); drop.classList.add("is-over"); });
    drop.addEventListener("dragleave", () => drop.classList.remove("is-over"));
    drop.addEventListener("drop", (e) => { e.preventDefault(); drop.classList.remove("is-over"); onFile(e.dataTransfer.files?.[0]); });

    /* --- Géolocalisation --- */
    function locate() {
      const badge = $("gps-badge");
      const text = $("gps-text");
      if (!("geolocation" in navigator)) { text.textContent = "Cet appareil ne fournit pas de position."; return; }
      badge.textContent = "Recherche…";
      navigator.geolocation.getCurrentPosition((position) => {
        const { latitude, longitude, accuracy } = position.coords;
        $("ev-lat").value = latitude.toFixed(6);
        $("ev-lon").value = longitude.toFixed(6);
        $("ev-acc").value = Math.round(accuracy);
        if (!$("ev-captured").value) $("ev-captured").value = new Date(position.timestamp).toISOString();
        badge.textContent = `± ${Math.round(accuracy)} m`;
        badge.className = "badge " + (accuracy <= 30 ? "badge--published" : "badge--sign");
        text.textContent = `${latitude.toFixed(5)}, ${longitude.toFixed(5)} — relevé à ${new Date(position.timestamp).toLocaleTimeString("fr-FR", { hour: "2-digit", minute: "2-digit" })}.`;
        $("gps-map").hidden = false;
        $("gps-accuracy").setAttribute("r", String(Math.max(8, Math.min(50, accuracy))));
      }, (error) => {
        badge.textContent = "Indisponible";
        badge.className = "badge badge--plain";
        text.textContent = error.code === error.PERMISSION_DENIED
          ? "Accès à la position refusé : l'évidence sera envoyée sans coordonnées."
          : "Position introuvable pour l'instant (à l'intérieur ?). Réessayez près d'une fenêtre ou à l'extérieur.";
      }, { enableHighAccuracy: true, timeout: 15000, maximumAge: 30000 });
    }
    $("gps-button").addEventListener("click", locate);

    /* --- Réseau --- */
    const netHint = $("net-hint");
    const updateNet = () => { netHint.hidden = navigator.onLine; };
    window.addEventListener("online", updateNet);
    window.addEventListener("offline", updateNet);
    updateNet();

    /* --- Envoi : en direct, sinon file hors ligne --- */
    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      const title = $("ev-title").value.trim();
      $("ev-title-error").hidden = title.length >= 3;
      if (!prepared) { fileError.textContent = "Ajoutez une photo ou un fichier."; fileError.hidden = false; }
      if (title.length < 3 || !prepared) return;

      const button = $("ev-submit");
      button.setAttribute("aria-busy", "true");
      const clientId = uuid();
      $("ev-client-id").value = clientId;
      const fields = {};
      new FormData(form).forEach((value, key) => {
        if (key !== "__RequestVerificationToken" && key !== "ClientId" && typeof value === "string") fields[key] = value;
      });

      const queue = async (reason) => {
        await window.EvidenceQueue.add({ clientId, fields, file: prepared.blob, fileName: prepared.name, createdAt: Date.now() });
        // Background Sync (si le service worker est installé) ; sinon, envoi au retour de l'événement « online ».
        navigator.serviceWorker?.ready.then((reg) => reg.sync?.register("evidence-sync")).catch(() => {});
        toast(reason, { duration: 7000 });
        setTimeout(() => { window.location.href = "/evidences"; }, 900);
      };

      if (!navigator.onLine) {
        await queue("Hors ligne : évidence gardée sur cet appareil. Elle partira toute seule au retour du réseau.");
        return;
      }

      const body = new FormData(form);
      body.set("ClientId", clientId);
      body.append("File", prepared.blob, prepared.name);
      try {
        const response = await fetch(form.action, { method: "POST", body, credentials: "same-origin", headers: { "X-CSRF-TOKEN": csrf() } });
        if (response.ok) {
          const result = await response.json();
          window.location.href = result.url;
          return;
        }
        if (response.status === 400) {
          const payload = await response.json().catch(() => ({}));
          toast(payload.error || "L'évidence a été refusée.", { tone: "danger" });
          button.removeAttribute("aria-busy");
          return;
        }
        await queue("Le serveur ne répond pas : évidence gardée sur cet appareil, nouvel essai automatique.");
      } catch {
        await queue("Connexion perdue : évidence gardée sur cet appareil, envoi automatique au retour du réseau.");
      }
    });
  }

  /* ------------------------------------------------------------------ Galerie : file en attente */
  async function renderQueue() {
    const panel = document.getElementById("queue-panel");
    if (!panel || !window.EvidenceQueue) return;
    const items = await window.EvidenceQueue.all().catch(() => []);
    panel.hidden = items.length === 0;
    const list = document.getElementById("queue-list");
    list.innerHTML = "";
    for (const item of items) {
      const li = document.createElement("li");
      li.className = "list__item";
      const main = document.createElement("span");
      main.className = "list__main";
      const title = document.createElement("span");
      title.className = "list__title";
      title.textContent = item.fields.Title;
      const meta = document.createElement("span");
      meta.className = "list__meta";
      meta.textContent = item.error ? `Refusée : ${item.error}` : `Créée le ${new Date(item.createdAt).toLocaleString("fr-FR")} · ${Math.round(item.file.size / 1024)} Ko`;
      if (item.error) meta.classList.add("text-danger");
      main.append(title, meta);
      li.appendChild(main);
      if (item.error) {
        const remove = document.createElement("button");
        remove.type = "button";
        remove.className = "btn btn--ghost btn--sm";
        remove.textContent = "Retirer";
        remove.addEventListener("click", async () => { await window.EvidenceQueue.remove(item.clientId); renderQueue(); });
        li.appendChild(remove);
      }
      list.appendChild(li);
    }
  }

  document.addEventListener("DOMContentLoaded", () => {
    const form = document.getElementById("evidence-form");
    if (form) initForm(form);

    if (document.getElementById("queue-panel")) {
      renderQueue();
      window.addEventListener("df:evidence-queue", () => { renderQueue(); window.htmx?.ajax("GET", location.pathname + location.search, { target: "#gallery" }); });
      document.getElementById("queue-retry")?.addEventListener("click", async () => {
        if (!navigator.onLine) { toast("Toujours hors ligne : l'envoi se fera au retour du réseau.", { tone: "danger" }); return; }
        await window.EvidenceQueue.flushNow?.();
        renderQueue();
      });

      // Lien « ?ouvrir=12 » (après un ajout) : on ouvre directement la fiche.
      const open = new URLSearchParams(location.search).get("ouvrir");
      if (open && /^\d+$/.test(open)) {
        document.getElementById("evidence-dialog")?.showModal();
        window.htmx?.ajax("GET", `/evidences/${open}`, { target: "#evidence-dialog-body" });
      }
    }
  });
})();
