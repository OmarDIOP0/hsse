// DocuFlow — graphiques du tableau de pilotage (Chart.js auto-hébergé, compatible CSP).
// Couleurs lues dans les tokens CSS (--chart-*) : le mode sombre a ses propres teintes validées, pas une inversion.
(function () {
  "use strict";

  const charts = [];

  const token = (name) => getComputedStyle(document.documentElement).getPropertyValue(name).trim();
  const read = (id) => {
    const el = document.getElementById(id);
    return el ? JSON.parse(el.textContent) : null;
  };
  const fontFamily = getComputedStyle(document.body).fontFamily;
  const french = new Intl.NumberFormat("fr-FR", { maximumFractionDigits: 1 });

  function common(colors) {
    return {
      responsive: true,
      maintainAspectRatio: false,
      animation: window.matchMedia("(prefers-reduced-motion: reduce)").matches ? false : { duration: 300 },
      plugins: {
        legend: { display: false }, // série unique : le titre de la carte la nomme
        tooltip: {
          backgroundColor: "#1c1825",
          titleColor: "#ffffff",
          bodyColor: "#ececff",
          padding: 10,
          cornerRadius: 10,
          displayColors: false,
        },
      },
      scales: {
        x: { grid: { display: false }, border: { display: false }, ticks: { color: colors.text, font: { family: fontFamily, size: 12 } } },
        y: { grid: { color: colors.grid }, border: { display: false }, ticks: { color: colors.text, font: { family: fontFamily, size: 12 } } },
      },
    };
  }

  function render() {
    if (!window.Chart) return;
    charts.splice(0).forEach((c) => c.destroy());
    const colors = { main: token("--chart-1"), muted: token("--chart-muted"), critical: token("--chart-critical"), grid: token("--chart-grid"), text: token("--chart-text") };

    // Publications par mois : histogramme vertical, barres fines arrondies côté valeur.
    const publications = read("data-publications");
    const pubCanvas = document.getElementById("chart-publications");
    if (publications && pubCanvas) {
      const options = common(colors);
      options.scales.y.ticks.precision = 0;
      options.scales.y.beginAtZero = true;
      options.plugins.tooltip.callbacks = {
        title: (items) => publications[items[0].dataIndex].detail,
        label: (item) => `${item.raw} publication${item.raw > 1 ? "s" : ""}`,
      };
      charts.push(new window.Chart(pubCanvas, {
        type: "bar",
        data: { labels: publications.map((p) => p.label), datasets: [{ data: publications.map((p) => p.value), backgroundColor: publications.map((_, i) => (i === publications.length - 1 ? colors.main : colors.muted)), borderRadius: { topLeft: 4, topRight: 4 }, borderSkipped: "start", maxBarThickness: 28 }] },
        options,
      }));
    }

    // Taux de signature par département : barres horizontales classées, 0–100 %.
    const signatures = read("data-signatures");
    const sigCanvas = document.getElementById("chart-signatures");
    if (signatures && sigCanvas) {
      const options = common(colors);
      options.indexAxis = "y";
      options.scales.x = { min: 0, max: 100, grid: { color: colors.grid }, border: { display: false }, ticks: { color: colors.text, callback: (v) => `${v} %` } };
      options.scales.y = { grid: { display: false }, border: { display: false }, ticks: { color: colors.text, font: { family: fontFamily, size: 12 } } };
      options.plugins.tooltip.callbacks = { label: (item) => `${french.format(item.raw)} % · ${signatures[item.dataIndex].detail}` };
      charts.push(new window.Chart(sigCanvas, {
        type: "bar",
        data: { labels: signatures.map((p) => p.label), datasets: [{ data: signatures.map((p) => p.value), backgroundColor: colors.main, borderRadius: { topRight: 4, bottomRight: 4 }, borderSkipped: "start", maxBarThickness: 18 }] },
        options,
      }));
    }

    // Délai moyen par étape : rouge seulement quand le SLA est dépassé (statut, doublé d'un libellé dans le tableau).
    const delays = read("data-delays");
    const delayCanvas = document.getElementById("chart-delays");
    if (delays && delayCanvas) {
      const options = common(colors);
      options.indexAxis = "y";
      options.scales.x = { beginAtZero: true, grid: { color: colors.grid }, border: { display: false }, ticks: { color: colors.text, callback: (v) => `${v} j` } };
      options.scales.y = { grid: { display: false }, border: { display: false }, ticks: { color: colors.text, font: { family: fontFamily, size: 12 } } };
      options.plugins.tooltip.callbacks = {
        label: (item) => {
          const d = delays[item.dataIndex];
          return [`Moyenne : ${french.format(d.value)} j (SLA ${d.sla} j)`, `${d.count} étape${d.count > 1 ? "s" : ""} terminée${d.count > 1 ? "s" : ""}`];
        },
      };
      charts.push(new window.Chart(delayCanvas, {
        type: "bar",
        data: {
          labels: delays.map((d) => d.label),
          datasets: [{ data: delays.map((d) => d.value), backgroundColor: delays.map((d) => (d.value > d.sla ? colors.critical : colors.main)), borderRadius: { topRight: 4, bottomRight: 4 }, borderSkipped: "start", maxBarThickness: 18 }],
        },
        options,
      }));
    }
  }

  document.addEventListener("DOMContentLoaded", render);
  // Rafraîchissement htmx du tableau de bord, changement de département.
  document.addEventListener("htmx:afterSwap", (e) => { if (e.detail.target?.id === "dashboard") render(); });
  // Changement de thème : nouvelles couleurs.
  new MutationObserver(render).observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
})();
