// DocuFlow — file d'attente hors ligne des évidences (IndexedDB).
// Script classique utilisable dans la page ET dans le service worker (étape PWA : Background Sync).
// Chaque élément garde son identifiant ClientId : un renvoi ne crée jamais de doublon côté serveur.
(function (scope) {
  "use strict";

  const DB_NAME = "docuflow";
  const STORE = "evidence-queue";

  function open() {
    return new Promise((resolve, reject) => {
      const request = indexedDB.open(DB_NAME, 1);
      request.onupgradeneeded = () => {
        if (!request.result.objectStoreNames.contains(STORE)) {
          request.result.createObjectStore(STORE, { keyPath: "clientId" });
        }
      };
      request.onsuccess = () => resolve(request.result);
      request.onerror = () => reject(request.error);
    });
  }

  async function run(mode, action) {
    const db = await open();
    return new Promise((resolve, reject) => {
      const tx = db.transaction(STORE, mode);
      const result = action(tx.objectStore(STORE));
      tx.oncomplete = () => { db.close(); resolve(result && "result" in result ? result.result : undefined); };
      tx.onerror = () => { db.close(); reject(tx.error); };
    });
  }

  const Queue = {
    /** { clientId, fields: { Type, Title, … }, file: Blob, fileName, createdAt, error? } */
    add: (item) => run("readwrite", (s) => s.put(item)),
    all: () => run("readonly", (s) => s.getAll()).then((items) => items || []),
    remove: (clientId) => run("readwrite", (s) => s.delete(clientId)),
    count: () => run("readonly", (s) => s.count()),

    /**
     * Envoie les éléments en attente, dans l'ordre. S'arrête à la première coupure réseau (réessai plus tard).
     * Un refus définitif du serveur (400) est conservé avec son message pour que l'utilisateur le voie.
     */
    async flush(token) {
      const items = (await Queue.all()).sort((a, b) => a.createdAt - b.createdAt);
      let sent = 0;
      let rejected = 0;
      for (const item of items) {
        if (item.error) continue;
        const body = new FormData();
        Object.entries(item.fields).forEach(([key, value]) => { if (value !== null && value !== undefined && value !== "") body.append(key, value); });
        body.append("ClientId", item.clientId);
        body.append("File", item.file, item.fileName);

        let response;
        try {
          response = await fetch("/api/evidences", {
            method: "POST", body, credentials: "same-origin", headers: token ? { "X-CSRF-TOKEN": token } : {},
          });
        } catch {
          break; // toujours hors ligne
        }
        if (response.ok) {
          await Queue.remove(item.clientId);
          sent++;
        } else if (response.status === 400) {
          const payload = await response.json().catch(() => ({}));
          item.error = payload.error || "Refusée par le serveur.";
          await Queue.add(item);
          rejected++;
        } else {
          break; // session expirée, serveur indisponible : on réessaiera
        }
      }
      return { sent, rejected };
    },
  };

  scope.EvidenceQueue = Queue;

  // Dans la page : envoi automatique au chargement et au retour du réseau.
  if (scope.document) {
    let flushing = false;
    const flush = async () => {
      if (flushing || !navigator.onLine || !("indexedDB" in scope)) return;
      flushing = true;
      try {
        if ((await Queue.count()) === 0) return;
        const token = document.querySelector('meta[name="csrf-token"]')?.content;
        const { sent, rejected } = await Queue.flush(token);
        if (sent > 0) scope.DocuFlow?.toast(`${sent} évidence${sent > 1 ? "s" : ""} hors ligne envoyée${sent > 1 ? "s" : ""}.`);
        if (rejected > 0) scope.DocuFlow?.toast(`${rejected} évidence${rejected > 1 ? "s" : ""} refusée${rejected > 1 ? "s" : ""} : voir la page Évidences.`, { tone: "danger" });
        if (sent + rejected > 0) scope.dispatchEvent(new CustomEvent("df:evidence-queue"));
      } catch {
        /* IndexedDB indisponible (navigation privée) : rien à envoyer */
      } finally {
        flushing = false;
      }
    };
    scope.addEventListener("online", flush);
    scope.addEventListener("load", () => setTimeout(flush, 1500));
    Queue.flushNow = flush;
  }
})(self);
