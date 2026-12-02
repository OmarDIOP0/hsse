using HSSE.Domain;

namespace HSSE.Data.Seed;

/// <summary>
/// Types documentaires et modèles standardisés (procédure de maîtrise documentaire).
/// Le cartouche (1) et l'historique des révisions (11) sont générés automatiquement ; les sections 2 à 10 sont rédigées.
/// </summary>
public static class TemplateCatalog
{
    public sealed record TypeDefinition(string Code, string Name, string Description, string Icon, int ValidityMonths,
        string ProcessTitle, string ProcessGuidance);

    public static readonly IReadOnlyList<TypeDefinition> Types =
    [
        new("POL", "Politique", "Engagements de la direction (HSSE, qualité, sûreté).", "shield", 36,
            "Engagements", "Listez les engagements de la direction, mesurables et datés."),
        new("PRO", "Procédure", "Qui fait quoi, quand et comment pour un processus.", "list-checks", 24,
            "Déroulement", "Décrivez les étapes dans l'ordre : acteur, action, enregistrement produit."),
        new("INS", "Instruction de travail", "Consignes précises pour un poste ou une tâche.", "clipboard-check", 24,
            "Mode opératoire", "Une action par ligne, à l'impératif. Ajoutez les points d'arrêt sécurité en encadré « Danger »."),
        new("MOP", "Mode opératoire", "Séquence technique détaillée d'une opération.", "wrench", 24,
            "Mode opératoire", "Séquence technique détaillée, avec outillage, réglages et contrôles."),
        new("FOR", "Formulaire", "Modèle d'enregistrement à remplir.", "file-text", 36,
            "Champs du formulaire", "Listez les rubriques du formulaire et la façon de les remplir."),
        new("RAP", "Rapport", "Constats, analyses et recommandations.", "scroll-text", 12,
            "Constats et recommandations", "Présentez les constats factuels, leur gravité et les actions recommandées."),
        new("PLN", "Plan", "Organisation prévue face à une situation (urgence, maintenance…).", "calendar-days", 24,
            "Organisation et scénarios", "Décrivez l'organisation, les scénarios couverts, les moyens et les contacts."),
    ];

    public sealed record SectionDefinition(string Key, string Title, string Guidance, string DefaultHtml, bool Required);

    public static IReadOnlyList<SectionDefinition> SectionsFor(TypeDefinition type) =>
    [
        new("objet", "Objet",
            "En une ou deux phrases : à quoi sert ce document.",
            "<p>Le présent document a pour objet de …</p>", true),
        new("domaine", "Domaine d'application",
            "Activités, zones du terminal, populations et prestataires concernés.",
            "<p>Ce document s'applique à …</p>", true),
        new("references", "Références",
            "Normes (ISO 45001, 14001, 9001), réglementation (Code du travail sénégalais, Code de la marine marchande, IMDG), documents internes.",
            "<ul><li>ISO 45001:2018 — Systèmes de management de la santé et de la sécurité au travail</li></ul>", true),
        new("definitions", "Définitions et abréviations",
            "Termes techniques et sigles utilisés dans le document.",
            "<ul><li><strong>EPI</strong> : équipement de protection individuelle</li></ul>", false),
        new("responsabilites", "Responsabilités",
            "Qui rédige, applique, contrôle, met à jour.",
            "<ul><li><strong>Chef de département</strong> : …</li></ul>", true),
        new("deroulement", type.ProcessTitle, type.ProcessGuidance, "<ol><li>…</li></ol>", true),
        new("risques", "Risques et mesures HSSE",
            "Dangers identifiés, mesures de prévention et EPI requis.",
            "<div class=\"doc-callout doc-callout--warning\"><p><strong>Attention</strong> — …</p></div><p><strong>EPI requis :</strong> casque, gilet haute visibilité, chaussures de sécurité.</p>", true),
        new("enregistrements", "Enregistrements associés",
            "Formulaires, registres et preuves produits par l'application du document.",
            "<ul><li>…</li></ul>", false),
        new("annexes", "Annexes",
            "Schémas, tableaux, photos de référence.",
            "<p>Aucune annexe.</p>", false),
    ];

    public static readonly IReadOnlyList<(string Label, string Description)> ChecklistItems =
    [
        ("EPI requis mentionnés", "Les équipements de protection sont listés pour chaque tâche à risque."),
        ("Analyse de risques jointe ou référencée", "Une analyse des risques du poste ou de l'opération existe et est citée."),
        ("Conformité réglementaire vérifiée", "Code du travail, Code de la marine marchande, code IMDG, exigences ISO 45001/14001."),
        ("Consignes d'urgence indiquées", "Conduite à tenir, numéros d'urgence, point de rassemblement."),
        ("Responsabilités clairement définies", "Chaque action a un responsable identifié."),
        ("Cohérence avec les documents liés", "Pas de contradiction avec les procédures et instructions en vigueur."),
    ];
}
