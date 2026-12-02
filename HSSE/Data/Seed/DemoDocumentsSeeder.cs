using System.Net;
using System.Text;
using HSSE.Domain;
using HSSE.Services.Documents;
using HSSE.Services.Files;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Data.Seed;

/// <summary>
/// Jeu de démonstration « vivant » : documents dans tous les états, circuits de validation (dont des retards SLA),
/// campagnes de lecture partiellement signées, évidences géolocalisées, commentaires, notifications, e-mails,
/// journal d'audit. Toutes les dates sont relatives au premier démarrage pour que les tableaux de bord vivent.
/// Exécuté une seule fois (aucun document en base).
/// </summary>
internal sealed class DemoDocumentsSeeder(AppDbContext db, IFileStorage files, ILogger<DemoDocumentsSeeder> logger)
{
    private const int SlaLine = 3, SlaHsse = 3, SlaFinal = 2;

    // Terminal à conteneurs du port de Dakar (approximation).
    private const double PortLatitude = 14.6889, PortLongitude = -17.4283;

    private readonly Random _random = new(2026);
    private readonly DateTime _now = DateTime.UtcNow;
    private readonly List<Func<AuditLog>> _audit = [];
    private readonly List<(Document Document, DocumentVersion Version)> _currentVersions = [];
    private readonly Dictionary<(int Department, int Type), int> _sequences = [];

    private Dictionary<string, ApplicationUser> _users = [];
    private Dictionary<string, ApplicationUser> _usersById = [];
    private Dictionary<string, Department> _departments = [];
    private Dictionary<string, DocumentType> _types = [];
    private Dictionary<int, DocumentTemplate> _templates = [];
    private List<HsseChecklistItem> _checklist = [];

    private ApplicationUser U(string number) => _users[number];
    private ApplicationUser Approver => U("DKR0002");

    public async Task SeedAsync(CancellationToken ct)
    {
        if (await db.Documents.IgnoreQueryFilters().AnyAsync(ct)) return;

        _users = await db.Users.Where(u => u.IsActive).ToDictionaryAsync(u => u.EmployeeNumber, ct);
        if (!_users.ContainsKey("DKR0002")) return; // comptes de démonstration absents
        _usersById = _users.Values.ToDictionary(u => u.Id);
        _departments = await db.Departments.ToDictionaryAsync(d => d.Code, ct);
        _types = await db.DocumentTypes.ToDictionaryAsync(t => t.Code, ct);
        _templates = await db.DocumentTemplates.Include(t => t.Sections)
            .GroupBy(t => t.DocumentTypeId).Select(g => g.First()).ToDictionaryAsync(t => t.DocumentTypeId, ct);
        _checklist = await db.HsseChecklistItems.OrderBy(i => i.SortOrder).ToListAsync(ct);

        db.PreserveTimestamps = true; // dates de démonstration conservées telles quelles
        var lists = SeedDistributionLists();
        var docs = BuildDocuments(lists);
        await db.SaveChangesAsync(ct);

        // Lien circulaire document → version courante : renseigné une fois les versions insérées.
        foreach (var (document, version) in _currentVersions) document.CurrentVersionId = version.Id;
        foreach (var ((department, type), last) in _sequences)
        {
            db.CodeSequences.Add(new CodeSequence { DepartmentId = department, DocumentTypeId = type, LastNumber = last });
        }

        await SeedCampaignsAsync(docs);
        await SeedEvidenceAsync(docs);
        SeedDiscussions(docs);
        SeedDelegations();
        SeedAlerts(docs);
        await db.SaveChangesAsync(ct);

        db.AuditLogs.AddRange(_audit.Select(f => f()).OrderBy(a => a.OccurredAt));
        await db.SaveChangesAsync(ct);
        db.PreserveTimestamps = false;
        logger.LogInformation("Seed : {Count} documents de démonstration créés", docs.Count);
    }

    // ------------------------------------------------------------------ Listes de diffusion

    private Dictionary<string, DistributionList> SeedDistributionLists()
    {
        DistributionList List(string name, string description, IEnumerable<string> numbers)
        {
            var list = new DistributionList { Name = name, Description = description };
            foreach (var number in numbers.Distinct())
            {
                list.Members.Add(new DistributionListMember { UserId = U(number).Id });
            }
            db.DistributionLists.Add(list);
            return list;
        }

        return new Dictionary<string, DistributionList>
        {
            ["hsse"] = List("Comité HSSE", "Membres du comité santé, sécurité, sûreté et environnement.",
                ["DKR0002", "DKR0003", "DKR0020", "DKR0021", "DKR0004", "DKR0010", "DKR0013", "DKR0014"]),
            ["managers"] = List("Encadrement du Terminal", "Direction et chefs de département.",
                ["DKR0002", "DKR0003", "DKR0004", "DKR0010", "DKR0013", "DKR0014", "DKR0015", "DKR0016", "DKR0017"]),
            ["quay"] = List("Équipe de quai", "Grutiers, arrimeurs, pointeurs et caristes.",
                ["DKR0005", "DKR0030", "DKR0031", "DKR0032", "DKR0033", "DKR0035", "DKR0036"]),
        };
    }

    // ------------------------------------------------------------------ Documents

    private sealed record DocContent(
        string Purpose, string Scope, string[] References, string[] Definitions, string[] Responsibilities,
        string[] Steps, string[] Risks, string[] Ppe, string[] Records, string? Danger = null);

    private sealed record DemoDoc(string Key, Document Document);

    private List<DemoDoc> BuildDocuments(Dictionary<string, DistributionList> lists)
    {
        var docs = new List<DemoDoc>();
        DemoDoc Add(string key, Document document)
        {
            var demo = new DemoDoc(key, document);
            docs.Add(demo);
            return demo;
        }

        // 1. Procédure d'arrimage des conteneurs — v4 publiée il y a 4 jours, campagne de lecture en cours.
        var lashing = Content(
            "Définir les règles d'arrimage et de saisissage des conteneurs à bord et sur terre-plein afin de prévenir les chutes et ripages de charges.",
            "Toutes les opérations de chargement et déchargement des navires porte-conteneurs aux postes à quai du terminal, y compris par les prestataires d'arrimage.",
            ["Code IMDG et recommandations CSS de l'OMI", "ISO 45001:2018 § 8.1", "DPW-DKR-OPS-INS-001 Instruction de travail à quai"],
            ["Twistlock : verrou tournant reliant deux conteneurs", "Saisissage : barres et ridoirs de fixation", "Plan de chargement (bay plan)"],
            ["Superviseur d'exploitation : vérifie le plan d'arrimage avant l'opération", "Arrimeurs : posent et contrôlent les twistlocks", "Pointeur : enregistre les anomalies"],
            ["Vérifier le plan de chargement et les poids déclarés.", "Contrôler l'état des twistlocks et des barres de saisissage.", "Verrouiller chaque niveau avant la pose du suivant.", "Signaler toute pièce défectueuse au superviseur et la retirer du service.", "Faire une ronde de contrôle finale avant le départ du navire."],
            ["Chute de charge lors de la manutention", "Écrasement entre conteneurs", "Chute de hauteur sur les piles"],
            ["Casque", "Gilet haute visibilité", "Chaussures de sécurité", "Gants de manutention", "Harnais pour les accès en hauteur"],
            ["Check-list d'arrimage signée", "Registre des pièces d'arrimage retirées du service"],
            "Ne jamais stationner sous une charge suspendue ni entre deux piles en mouvement.");
        var d1 = Add("lashing", NewDocument("Procédure d'arrimage des conteneurs", "PRO", "OPS", "DKR0005", Classification.Internal,
            "arrimage, twistlock, saisissage, quai, navire", 24, audience: [Dept("OPS"), List(lists["hsse"])]));
        Published(d1.Document, 1, _now.AddDays(-720), "Création du document.", lashing, "DKR0005", superseded: true);
        Published(d1.Document, 2, _now.AddDays(-430), "Ajout du contrôle des barres de saisissage.", lashing, "DKR0005", superseded: true);
        Published(d1.Document, 3, _now.AddDays(-205), "Mise à jour des EPI requis.", lashing, "DKR0005", superseded: true);
        Published(d1.Document, 4, _now.AddDays(-4), "Précision du contrôle des twistlocks avant levage et de la ronde finale.", lashing, "DKR0005");

        // 2. Instruction de travail à quai — v1 publiée, v2 en revue HSSE en retard (tâche d'Awa).
        var quay = Content(
            "Préciser les règles de circulation et de travail des équipes au bord à quai pendant les opérations de manutention.",
            "Zones de bord à quai, passerelles et tabliers des portiques STS, pour tout le personnel d'exploitation.",
            ["ISO 45001:2018 § 8.1.2", "Règlement d'exploitation du Port autonome de Dakar"],
            ["STS : portique navire-quai (Ship To Shore)", "Zone d'exclusion : périmètre interdit sous le portique en mouvement"],
            ["Chef de quai : délimite les zones d'exclusion", "Grutier : ne lève aucune charge si une personne est dans la zone"],
            ["Prendre son poste après le briefing sécurité.", "Respecter les cheminements piétons balisés.", "Ne jamais entrer dans la zone d'exclusion d'un portique en mouvement.", "Communiquer par radio sur le canal de l'opération."],
            ["Heurt par engin", "Chute de charge", "Chute à l'eau"],
            ["Casque", "Gilet haute visibilité", "Chaussures de sécurité", "Gilet de sauvetage à moins de 2 m du bord"],
            ["Feuille de présence du briefing"],
            "Gilet de sauvetage obligatoire à moins de 2 mètres du bord à quai.");
        var d2 = Add("quay", NewDocument("Instruction de travail à quai", "INS", "OPS", "DKR0005", Classification.Internal,
            "quai, STS, zone d'exclusion, briefing", 24, audience: [List(lists["quay"]), Dept("OPS")]));
        Published(d2.Document, 1, _now.AddDays(-300), "Création du document.", quay, "DKR0005");
        Working(d2.Document, 2, DocumentStatus.HsseReview, _now.AddDays(-7), "Ajout du port du gilet de sauvetage près du bord.", quay, "DKR0005");

        // 3. Procédure de consignation / LOTO — v3 publiée, campagne close.
        var loto = Content(
            "Garantir la mise en sécurité des équipements avant toute intervention (consignation électrique, mécanique, hydraulique).",
            "Toute intervention de maintenance sur portiques, RTG, cavaliers, reefers et installations électriques du terminal.",
            ["ISO 45001:2018 § 8.1.2", "NF C 18-510 (opérations sur ouvrages électriques)", "DPW-DKR-HSSE-FOR-001 Permis de travail"],
            ["LOTO : Lock Out / Tag Out, consignation par cadenas et étiquette", "VAT : vérification d'absence de tension"],
            ["Chargé de consignation : réalise les 5 étapes", "Intervenant : pose son cadenas personnel", "Superviseur maintenance : autorise la remise en service"],
            ["Identifier toutes les sources d'énergie.", "Séparer l'équipement de ses sources.", "Condamner par cadenas personnel et étiqueter.", "Vérifier l'absence d'énergie (VAT).", "Remettre en service seulement après retrait de tous les cadenas."],
            ["Électrisation, électrocution", "Mise en mouvement intempestive", "Libération d'énergie hydraulique"],
            ["Gants isolants", "Écran facial", "Casque", "Chaussures de sécurité"],
            ["Registre de consignation", "Permis de travail"],
            "Un cadenas par intervenant : personne ne retire le cadenas d'un autre.");
        var d3 = Add("loto", NewDocument("Procédure de consignation / LOTO", "PRO", "MNT", "DKR0040", Classification.Restricted,
            "LOTO, consignation, cadenas, énergie, maintenance", 24, audience: [Dept("MNT"), Dept("ING")]));
        Published(d3.Document, 1, _now.AddDays(-800), "Création du document.", loto, "DKR0040", superseded: true);
        Published(d3.Document, 2, _now.AddDays(-410), "Ajout de la vérification d'absence de tension.", loto, "DKR0040", superseded: true);
        Published(d3.Document, 3, _now.AddDays(-90), "Cadenas personnel obligatoire pour chaque intervenant.", loto, "DKR0040");

        // 4. Circulation des engins — v1 soumise il y a 6 jours, validation hiérarchique en retard (Fatou).
        var traffic = Content(
            "Organiser la circulation des engins et des piétons sur le terminal pour éviter les collisions.",
            "Terre-pleins, voies de circulation, portes d'accès et zones de stockage du terminal.",
            ["ISO 45001:2018 § 8.1.2", "Code de la route sénégalais (voies internes)"],
            ["RTG : portique sur pneus", "Reach stacker : chariot porte-conteneurs"],
            ["Conducteurs d'engins : respectent les limitations", "Superviseur : contrôle le balisage"],
            ["Vitesse limitée à 25 km/h sur le terminal, 10 km/h dans les allées de stockage.", "Priorité absolue aux engins chargés.", "Piétons uniquement sur les cheminements balisés.", "Gyrophare et avertisseur de recul obligatoires."],
            ["Collision engin / piéton", "Renversement d'engin"],
            ["Gilet haute visibilité", "Chaussures de sécurité"],
            ["Registre des incidents de circulation"]);
        var d4 = Add("traffic", NewDocument("Circulation des engins sur le terminal", "PRO", "OPS", "DKR0005", Classification.Internal,
            "circulation, engins, piétons, vitesse, RTG", 24, audience: [Dept("OPS"), Dept("MNT"), Dept("SUR")]));
        Working(d4.Document, 1, DocumentStatus.LineValidation, _now.AddDays(-6), "Création du document.", traffic, "DKR0005");

        // 5. Port des EPI obligatoires — v2 publiée, campagne pour tout le personnel, échéance proche.
        var ppe = Content(
            "Fixer les équipements de protection individuelle obligatoires selon les zones et les postes.",
            "Tout le personnel, les prestataires et les visiteurs présents sur le terminal.",
            ["ISO 45001:2018 § 8.1.2", "Code du travail sénégalais, art. L.171 et suivants"],
            ["EPI : équipement de protection individuelle", "Zone opérationnelle : toute zone hors bâtiments administratifs"],
            ["Chefs de département : fournissent et renouvellent les EPI", "Chaque salarié : porte et entretient ses EPI", "HSSE : contrôle le port des EPI"],
            ["Casque, gilet haute visibilité et chaussures de sécurité en zone opérationnelle.", "Protections auditives près des portiques et groupes froids.", "Lunettes et gants pour toute intervention de maintenance.", "Signaler tout EPI détérioré pour remplacement immédiat."],
            ["Heurt à la tête", "Écrasement des pieds", "Bruit", "Projection"],
            ["Casque", "Gilet haute visibilité", "Chaussures de sécurité", "Bouchons d'oreilles", "Lunettes de protection"],
            ["Registre de remise des EPI"],
            "Accès refusé à toute personne sans les EPI de base en zone opérationnelle.");
        var d5 = Add("ppe", NewDocument("Port des EPI obligatoires", "INS", "HSSE", "DKR0003", Classification.Internal,
            "EPI, casque, gilet, chaussures, sécurité", 24,
            audience: _departments.Values.Select(d => Dept(d.Code)).ToArray(), hsse: "DKR0020"));
        Published(d5.Document, 1, _now.AddDays(-380), "Création du document.", ppe, "DKR0003", superseded: true);
        Published(d5.Document, 2, _now.AddDays(-8), "Ajout des protections auditives près des groupes froids.", ppe, "DKR0003");

        // 6. Plan d'urgence incendie — v5 publiée il y a 2 ans : expire dans ~20 jours.
        var fire = Content(
            "Organiser l'alerte, l'évacuation et l'intervention en cas d'incendie sur le terminal.",
            "Bâtiments, terre-pleins, zones reefers et zones de stockage de marchandises dangereuses.",
            ["ISO 45001:2018 § 8.2", "Code IMDG classe 3", "Plan d'opération interne du Port autonome de Dakar"],
            ["POI : plan d'opération interne", "Point de rassemblement : zone d'évacuation balisée"],
            ["Directeur du Terminal : déclenche le plan", "Équipe de première intervention : attaque le feu naissant", "HSSE : coordonne avec les sapeurs-pompiers"],
            ["Donner l'alerte (radio canal 1 et numéro d'urgence).", "Évacuer vers le point de rassemblement le plus proche.", "Couper l'alimentation des équipements concernés.", "Accueillir et guider les secours.", "Faire l'appel nominatif au point de rassemblement."],
            ["Incendie de conteneur IMDG", "Fumées toxiques", "Explosion"],
            ["Appareil respiratoire isolant (équipe d'intervention)", "Tenue de feu"],
            ["Rapport d'exercice d'évacuation", "Registre de sécurité incendie"],
            "Ne jamais ouvrir un conteneur qui fume : attendre les sapeurs-pompiers.");
        var d6 = Add("fire", NewDocument("Plan d'urgence incendie", "PLN", "HSSE", "DKR0003", Classification.Internal,
            "incendie, urgence, évacuation, POI", 24, audience: _departments.Values.Select(d => Dept(d.Code)).ToArray(), hsse: "DKR0020"));
        Published(d6.Document, 4, _now.AddDays(-1100), "Mise à jour des points de rassemblement.", fire, "DKR0003", superseded: true);
        Published(d6.Document, 5, _now.AddDays(-710), "Intégration des zones reefers.", fire, "DKR0003");

        // 7. Manutention IMDG — v1 en approbation finale, en retard (tâche d'Ibrahima).
        var imdg = Content(
            "Encadrer la réception, le stockage et la manutention des marchandises dangereuses selon le code IMDG.",
            "Tous les conteneurs déclarés IMDG, de l'arrivée au terminal jusqu'au chargement ou à la livraison.",
            ["Code IMDG (OMI)", "Convention SOLAS chapitre VII", "ISO 14001:2015 § 8.2"],
            ["IMDG : International Maritime Dangerous Goods", "Ségrégation : distance minimale entre classes incompatibles"],
            ["Planificateur : affecte l'emplacement selon la ségrégation", "HSSE : contrôle les déclarations", "Pointeur : vérifie les étiquettes"],
            ["Contrôler la déclaration de marchandises dangereuses avant l'arrivée.", "Vérifier l'étiquetage et l'intégrité du conteneur.", "Stocker en zone IMDG en respectant la ségrégation.", "Interdire toute manutention d'un conteneur endommagé sans avis HSSE."],
            ["Fuite de produit dangereux", "Incendie", "Intoxication"],
            ["Casque", "Gilet haute visibilité", "Chaussures de sécurité", "Masque à cartouche en cas de fuite"],
            ["Registre des conteneurs IMDG", "Fiches de données de sécurité"],
            "En cas de fuite : éloigner le personnel, baliser et prévenir immédiatement le HSSE.");
        var d7 = Add("imdg", NewDocument("Manutention des marchandises dangereuses (IMDG)", "PRO", "HSSE", "DKR0003", Classification.Restricted,
            "IMDG, marchandises dangereuses, ségrégation, stockage", 24,
            audience: [Dept("OPS"), Dept("HSSE"), List(lists["hsse"])], hsse: "DKR0020"));
        Working(d7.Document, 1, DocumentStatus.FinalApproval, _now.AddDays(-8), "Création du document.", imdg, "DKR0003");

        // 8. Travaux en hauteur sur portiques — brouillon.
        var height = Content(
            "Définir les conditions de réalisation des travaux en hauteur sur les portiques STS et RTG.",
            "Interventions de maintenance au-delà de 2 m sur portiques, flèches et cabines.",
            ["ISO 45001:2018", "Code du travail sénégalais"], ["Point d'ancrage : élément résistant pour le harnais"],
            ["Superviseur maintenance : délivre le permis", "Intervenants : vérifient leur harnais"],
            ["Obtenir le permis de travail en hauteur.", "Consigner le portique (procédure LOTO).", "S'attacher en permanence à un point d'ancrage."],
            ["Chute de hauteur", "Chute d'objets"], ["Harnais antichute", "Casque avec jugulaire", "Longe double"],
            ["Permis de travail en hauteur"]);
        var d8 = Add("height", NewDocument("Travaux en hauteur sur portiques", "MOP", "MNT", "DKR0040", Classification.Internal,
            "hauteur, harnais, portique, maintenance", 24, audience: [Dept("MNT")]));
        Working(d8.Document, 1, DocumentStatus.Draft, _now.AddDays(-2), "Création du document.", height, "DKR0040");

        // 9. Formulaire de permis de travail — publié, campagne close.
        var permit = Content(
            "Fournir le formulaire unique de permis de travail pour les travaux à risques.",
            "Travaux par point chaud, en hauteur, en espace confiné, électriques et par des entreprises extérieures.",
            ["ISO 45001:2018 § 8.1.4"], ["Point chaud : soudage, meulage, découpe"],
            ["Demandeur : remplit le formulaire", "Émetteur : vérifie les mesures", "HSSE : contresigne les travaux à haut risque"],
            ["Rubrique 1 : description des travaux et localisation.", "Rubrique 2 : risques et mesures de prévention.", "Rubrique 3 : EPI requis.", "Rubrique 4 : signatures et clôture."],
            ["Incendie", "Chute", "Électrisation"], ["Selon la nature des travaux"],
            ["Permis signé archivé 1 an"]);
        var d9 = Add("permit", NewDocument("Formulaire de permis de travail", "FOR", "HSSE", "DKR0020", Classification.Internal,
            "permis de travail, point chaud, entreprise extérieure", 36, audience: [Dept("MNT"), Dept("HSSE"), Dept("ING")]));
        Published(d9.Document, 1, _now.AddDays(-150), "Création du document.", permit, "DKR0020");

        // 10. Rapport d'inspection quai — modifications demandées.
        var inspection = Content(
            "Rendre compte de l'inspection trimestrielle des équipements de bord à quai.",
            "Postes à quai 1 à 4, défenses, bollards, échelles et bouées.",
            ["ISO 9001:2015 § 9.1", "Programme d'inspection annuel"], ["Bollard : point d'amarrage"],
            ["Responsable qualité : réalise l'inspection", "Maintenance : traite les écarts"],
            ["Constat 1 : deux défenses fissurées au poste 2 (gravité moyenne).", "Constat 2 : une échelle de quai corrodée au poste 3 (gravité élevée).", "Recommandation : remplacement sous 30 jours."],
            ["Chute à l'eau"], ["Gilet de sauvetage"], ["Fiches d'inspection"]);
        var d10 = Add("inspection", NewDocument("Rapport d'inspection quai", "RAP", "QUA", "DKR0013", Classification.Internal,
            "inspection, quai, défenses, bollards", 12, audience: [List(lists["managers"])]));
        Working(d10.Document, 1, DocumentStatus.ChangesRequested, _now.AddDays(-3), "Création du document.", inspection, "DKR0013",
            comment: "Merci d'ajouter les photos des défenses du poste 2 et l'échéance de remplacement de l'échelle du poste 3.");

        // 11. Politique HSSE — expirée : à réviser.
        var policy = Content(
            "Affirmer les engagements de la direction du Terminal en matière de santé, sécurité, sûreté et environnement.",
            "Toutes les activités du Terminal à conteneurs de Dakar et ses prestataires.",
            ["ISO 45001:2018 § 5.2", "ISO 14001:2015 § 5.2", "ISO 9001:2015 § 5.2"], ["HSSE : Health, Safety, Security, Environment"],
            ["Direction : fixe et revoit la politique", "Encadrement : la décline en objectifs", "Chaque salarié : l'applique"],
            ["Zéro accident grave : objectif permanent.", "Réduire de 10 % par an la consommation de carburant des engins.", "Former 100 % du personnel opérationnel aux gestes de sécurité.", "Associer les prestataires aux revues HSSE."],
            ["Accidents du travail", "Pollutions"], ["Selon les postes"], ["Revue de direction annuelle"]);
        var d11 = Add("policy", NewDocument("Politique HSSE du Terminal", "POL", "HSSE", "DKR0003", Classification.Internal,
            "politique, engagements, direction, ISO", 24, audience: _departments.Values.Select(d => Dept(d.Code)).ToArray(), hsse: "DKR0020"));
        Published(d11.Document, 3, _now.AddDays(-760), "Révision triennale des engagements.", policy, "DKR0003");

        // 12. Contrôle d'accès — rejeté en revue HSSE.
        var access = Content(
            "Contrôler l'accès des visiteurs et prestataires au terminal (code ISPS).",
            "Portes d'accès du terminal, pour tous les visiteurs, chauffeurs et prestataires.",
            ["Code ISPS", "Plan de sûreté de l'installation portuaire"], ["ISPS : International Ship and Port facility Security"],
            ["Agents de sûreté : contrôlent les badges", "Hôte : accompagne les visiteurs"],
            ["Vérifier l'identité et l'autorisation d'accès.", "Remettre un badge visiteur.", "Accompagner le visiteur pendant toute la visite."],
            ["Intrusion", "Accident d'un visiteur non formé"], ["Gilet haute visibilité visiteur"], ["Registre des visiteurs"]);
        var d12 = Add("access", NewDocument("Contrôle d'accès des visiteurs et prestataires", "PRO", "SUR", "DKR0014", Classification.Confidential,
            "ISPS, sûreté, accès, visiteurs, badge", 24, audience: [Dept("SUR")]));
        Working(d12.Document, 1, DocumentStatus.Rejected, _now.AddDays(-14), "Création du document.", access, "DKR0014",
            comment: "Rejeté : le document doit intégrer l'accueil sécurité obligatoire des visiteurs (EPI, consignes) avant tout accès aux zones opérationnelles. Repartir du modèle PRO à jour.");

        // 13. Remplacement des spreaders — publié, campagne close.
        var spreader = Content(
            "Décrire le remplacement d'un spreader de portique STS.",
            "Atelier maintenance et postes à quai, portiques STS 1 à 6.",
            ["Notice constructeur", "DPW-DKR-MNT-PRO-001 Consignation / LOTO"], ["Spreader : palonnier de préhension des conteneurs"],
            ["Superviseur maintenance : planifie l'intervention", "Électricien : déconnecte et reconnecte"],
            ["Consigner le portique.", "Poser le spreader sur ses chandelles.", "Déconnecter les alimentations électriques et hydrauliques.", "Changer le spreader puis réaliser les essais à vide et en charge."],
            ["Écrasement", "Chute de charge"], ["Casque", "Gants", "Chaussures de sécurité"], ["Fiche d'intervention"]);
        var d13 = Add("spreader", NewDocument("Remplacement des spreaders de portique STS", "MOP", "MNT", "DKR0040", Classification.Internal,
            "spreader, STS, maintenance, portique", 24, audience: [Dept("MNT")]));
        Published(d13.Document, 1, _now.AddDays(-240), "Création du document.", spreader, "DKR0040");

        // 14. Ancienne instruction de pointage — archivée.
        var tally = Content(
            "Décrire le pointage papier des conteneurs (remplacé par la saisie sur terminal portable).",
            "Pointeurs au bord à quai.", ["Procédure interne de pointage"], [], ["Pointeur : remplit la feuille"],
            ["Noter le numéro du conteneur.", "Contrôler les scellés.", "Remettre la feuille au planificateur."], ["Heurt par engin"],
            ["Gilet haute visibilité"], ["Feuilles de pointage"]);
        var d14 = Add("tally", NewDocument("Pointage papier des conteneurs", "INS", "OPS", "DKR0005", Classification.Internal,
            "pointage, papier, archive", 24, audience: [Dept("OPS")]));
        Published(d14.Document, 2, _now.AddDays(-900), "Mise à jour des scellés.", tally, "DKR0005");
        d14.Document.Status = DocumentStatus.Archived;
        d14.Document.ArchivedAt = _now.AddDays(-60);
        d14.Document.Versions[^1].Status = DocumentStatus.Archived;

        // 15. Déchets dangereux — publié, campagne échue avec retardataires.
        var waste = Content(
            "Organiser le tri, le stockage et l'élimination des déchets dangereux du terminal.",
            "Huiles usagées, batteries, chiffons souillés, déchets de peinture et absorbants.",
            ["ISO 14001:2015 § 8.1", "Code de l'environnement du Sénégal"], ["BSD : bordereau de suivi des déchets"],
            ["Maintenance : trie à la source", "HSSE : contrôle et fait enlever par un prestataire agréé"],
            ["Trier les déchets dans les bacs étiquetés.", "Stocker sur rétention dans la zone dédiée.", "Faire enlever par un prestataire agréé avec BSD."],
            ["Pollution des sols", "Incendie"], ["Gants nitrile", "Lunettes"], ["Bordereaux de suivi des déchets"]);
        var d15 = Add("waste", NewDocument("Gestion des déchets dangereux", "PRO", "HSSE", "DKR0020", Classification.Internal,
            "déchets, environnement, huiles, batteries", 24, audience: [Dept("MNT"), Dept("HSSE"), Dept("OPS")]));
        Published(d15.Document, 1, _now.AddDays(-45), "Création du document.", waste, "DKR0020");

        // 16. Plan de maintenance préventive — publié récemment.
        var preventive = Content(
            "Planifier la maintenance préventive des portiques STS pour garantir leur disponibilité.",
            "Portiques STS 1 à 6 et leurs équipements.", ["Recommandations constructeur", "ISO 9001:2015 § 7.1.3"],
            ["MTBF : temps moyen entre pannes"], ["Ingénierie : établit le plan", "Maintenance : le réalise"],
            ["Inspection hebdomadaire des câbles.", "Graissage mensuel des réas.", "Contrôle annuel par organisme agréé."],
            ["Rupture de câble"], ["Harnais", "Casque"], ["Rapports d'inspection"]);
        var d16 = Add("preventive", NewDocument("Plan de maintenance préventive des portiques STS", "PLN", "ING", "DKR0060", Classification.Internal,
            "maintenance préventive, STS, câbles", 24, audience: [Dept("ING"), Dept("MNT")]));
        Published(d16.Document, 1, _now.AddDays(-60), "Création du document.", preventive, "DKR0060");

        // Documents liés
        Link(d1, d2); Link(d5, d9); Link(d3, d9); Link(d6, d15); Link(d13, d3); Link(d8, d3);

        return docs;
    }

    private Document NewDocument(string title, string type, string department, string owner, Classification classification,
        string keywords, int validityMonths, DocumentAudience[] audience, string? hsse = null)
    {
        var documentType = _types[type];
        var departmentEntity = _departments[department];
        var key = (departmentEntity.Id, documentType.Id);
        var number = _sequences[key] = _sequences.GetValueOrDefault(key) + 1;

        var document = new Document
        {
            Code = CodificationService.Format("DPW-DKR", departmentEntity.Code, documentType.Code, number),
            Title = title,
            DocumentType = documentType,
            Department = departmentEntity,
            Template = _templates[documentType.Id],
            Classification = classification,
            OwnerId = U(owner).Id,
            ApproverId = Approver.Id,
            HsseReviewerId = U(hsse ?? "DKR0003").Id,
            ValidityMonths = validityMonths,
            Keywords = keywords,
        };
        document.Audiences.AddRange(audience);
        db.Documents.Add(document);
        return document;
    }

    private DocumentAudience Dept(string code) =>
        new() { Type = AudienceType.Department, DepartmentId = _departments[code].Id };

    private static DocumentAudience List(DistributionList list) =>
        new() { Type = AudienceType.DistributionList, DistributionList = list };

    private static void Link(DemoDoc a, DemoDoc b) =>
        a.Document.Links.Add(new DocumentLink { LinkedDocument = b.Document });

    private static DocContent Content(string purpose, string scope, string[] references, string[] definitions,
        string[] responsibilities, string[] steps, string[] risks, string[] ppe, string[] records, string? danger = null) =>
        new(purpose, scope, references, definitions, responsibilities, steps, risks, ppe, records, danger);

    // ------------------------------------------------------------------ Versions et circuit

    private DocumentVersion NewVersion(Document document, int number, string change, DocContent content, string author, DateTime createdAt)
    {
        var version = new DocumentVersion
        {
            Document = document,
            Number = number,
            ChangeSummary = change,
            AuthorId = U(author).Id,
            CreatedAt = createdAt,
        };
        version.Sections.AddRange(BuildSections(document, content, number));
        version.ContentHash = ContentHash.Compute(version.Sections);
        document.Versions.Add(version);
        if (document.CreatedAt == default || createdAt < document.CreatedAt) document.CreatedAt = createdAt;

        Audit(createdAt, author, number == 1 ? AuditActions.DocumentCreated : AuditActions.VersionCreated, document,
            number == 1 ? $"Création de « {document.Title} »" : $"Nouvelle révision v{number} de « {document.Title} »");
        return version;
    }

    private string LineValidatorFor(string author)
    {
        var managerId = U(author).ManagerId;
        return managerId is not null && _usersById.TryGetValue(managerId, out var manager) ? manager.EmployeeNumber : "DKR0002";
    }

    private string HsseReviewerFor(Document document) => _usersById[document.HsseReviewerId!].EmployeeNumber;

    /// <summary>Version passée par tout le circuit et publiée à <paramref name="publishedAt"/>.</summary>
    private void Published(Document document, int number, DateTime publishedAt, string change, DocContent content, string author,
        bool superseded = false)
    {
        var submitted = publishedAt.AddDays(-6).AddHours(-3);
        var version = NewVersion(document, number, change, content, author, submitted.AddDays(-4));
        var line = LineValidatorFor(author);
        var hsse = HsseReviewerFor(document);

        version.SubmittedAt = submitted;
        Step(document, version, WorkflowStage.Submission, author, author, submitted, submitted, WorkflowDecision.Submitted);
        var lineDone = submitted.AddDays(1).AddHours(4);
        Step(document, version, WorkflowStage.LineValidation, line, line, submitted, lineDone, WorkflowDecision.Approved, SlaLine);
        var hsseDone = lineDone.AddDays(2).AddHours(2);
        var hsseStep = Step(document, version, WorkflowStage.HsseReview, hsse, hsse, lineDone, hsseDone, WorkflowDecision.Approved, SlaHsse);
        CheckAll(hsseStep);
        Step(document, version, WorkflowStage.FinalApproval, Approver.EmployeeNumber, Approver.EmployeeNumber, hsseDone, publishedAt,
            WorkflowDecision.Approved, SlaFinal);
        Step(document, version, WorkflowStage.Publication, null, Approver.EmployeeNumber, publishedAt, publishedAt, WorkflowDecision.Published);

        version.VerifiedById = U(line).Id;
        version.ApprovedById = Approver.Id;
        version.ApprovedAt = publishedAt;
        version.PublishedAt = publishedAt;
        version.EffectiveDate = publishedAt.Date.AddDays(1);
        version.Status = DocumentStatus.Published;
        Audit(publishedAt, Approver.EmployeeNumber, AuditActions.Published, document, $"Publication de « {document.Title} » v{number}");

        // La version précédente devient obsolète.
        foreach (var previous in document.Versions.Where(v => v != version && v.Status == DocumentStatus.Published))
        {
            previous.Status = DocumentStatus.Obsolete;
            previous.ObsoletedAt = publishedAt;
        }

        if (!superseded)
        {
            _currentVersions.RemoveAll(c => c.Document == document);
            _currentVersions.Add((document, version));
            document.Status = DocumentStatus.Published;
            document.ExpiresAt = publishedAt.AddMonths(document.ValidityMonths);
            document.NextReviewAt = document.ExpiresAt.Value.AddMonths(-2);
            document.UpdatedAt = publishedAt;
        }
    }

    /// <summary>Version de travail arrêtée dans un état du circuit (étape ouverte, retour ou refus).</summary>
    private void Working(Document document, int number, DocumentStatus status, DateTime submitted, string change, DocContent content,
        string author, string? comment = null)
    {
        var version = NewVersion(document, number, change, content, author, submitted.AddDays(-3));
        version.Status = status;
        document.Status = status;
        document.UpdatedAt = submitted;
        if (status == DocumentStatus.Draft)
        {
            version.CreatedAt = submitted;
            document.CreatedAt = document.Versions.Min(v => v.CreatedAt);
            return;
        }

        var line = LineValidatorFor(author);
        var hsse = HsseReviewerFor(document);
        version.SubmittedAt = submitted;
        Step(document, version, WorkflowStage.Submission, author, author, submitted, submitted, WorkflowDecision.Submitted);

        switch (status)
        {
            case DocumentStatus.Submitted or DocumentStatus.LineValidation:
                Step(document, version, WorkflowStage.LineValidation, line, null, submitted, null, null, SlaLine);
                break;

            case DocumentStatus.ChangesRequested:
            {
                var at = submitted.AddDays(1).AddHours(3);
                Step(document, version, WorkflowStage.LineValidation, line, line, submitted, at, WorkflowDecision.ChangesRequested, SlaLine, comment);
                ReviewNote(document, version, line, comment!, at, "deroulement");
                break;
            }

            case DocumentStatus.HsseReview:
            {
                var lineDone = submitted.AddDays(1).AddHours(2);
                Step(document, version, WorkflowStage.LineValidation, line, line, submitted, lineDone, WorkflowDecision.Approved, SlaLine,
                    "Validé pour mon équipe, RAS sur le fond.");
                version.VerifiedById = U(line).Id;
                Step(document, version, WorkflowStage.HsseReview, hsse, null, lineDone, null, null, SlaHsse);
                break;
            }

            case DocumentStatus.FinalApproval:
            {
                var lineDone = submitted.AddDays(1).AddHours(5);
                Step(document, version, WorkflowStage.LineValidation, line, line, submitted, lineDone, WorkflowDecision.Approved, SlaLine);
                version.VerifiedById = U(line).Id;
                var hsseDone = lineDone.AddDays(2);
                var hsseStep = Step(document, version, WorkflowStage.HsseReview, hsse, hsse, lineDone, hsseDone, WorkflowDecision.Approved, SlaHsse,
                    "Conforme. Ségrégation IMDG vérifiée avec le tableau 7.2.4.");
                CheckAll(hsseStep);
                Step(document, version, WorkflowStage.FinalApproval, Approver.EmployeeNumber, null, hsseDone, null, null, SlaFinal);
                break;
            }

            case DocumentStatus.Rejected:
            {
                var lineDone = submitted.AddDays(1);
                Step(document, version, WorkflowStage.LineValidation, line, line, submitted, lineDone, WorkflowDecision.Approved, SlaLine);
                var at = lineDone.AddDays(2).AddHours(1);
                var hsseStep = Step(document, version, WorkflowStage.HsseReview, hsse, hsse, lineDone, at, WorkflowDecision.Rejected, SlaHsse, comment);
                CheckAll(hsseStep, failing: 1);
                ReviewNote(document, version, hsse, comment!, at, null);
                break;
            }
        }
    }

    private WorkflowStep Step(Document document, DocumentVersion version, WorkflowStage stage, string? assignee, string? actor,
        DateTime started, DateTime? completed, WorkflowDecision? decision, int slaDays = 0, string? comment = null)
    {
        var step = new WorkflowStep
        {
            Document = document,
            Version = version,
            Stage = stage,
            AssigneeId = assignee is null ? null : U(assignee).Id,
            ActorId = actor is null ? null : U(actor).Id,
            StartedAt = started,
            DueAt = slaDays > 0 ? BusinessDays.Add(started, slaDays) : null,
            CompletedAt = completed,
            Decision = decision,
            Comment = comment,
        };
        db.WorkflowSteps.Add(step);

        if (completed is { } at && decision is { } d && actor is not null)
        {
            Audit(at, actor, AuditActions.WorkflowTransition, document,
                $"{Labels.Stage(stage)} : {Labels.Decision(d).ToLowerInvariant()} — « {document.Title} » v{version.Number}");
        }
        return step;
    }

    private void CheckAll(WorkflowStep step, int failing = 0)
    {
        for (var i = 0; i < _checklist.Count; i++)
        {
            step.ChecklistResults.Add(new HsseChecklistResult
            {
                ItemId = _checklist[i].Id,
                Checked = i >= failing,
                Note = i < failing ? "Accueil sécurité des visiteurs absent." : null,
            });
        }
    }

    private void ReviewNote(Document document, DocumentVersion version, string author, string body, DateTime at, string? section) =>
        db.ReviewComments.Add(new ReviewComment
        {
            Document = document,
            Version = version,
            Kind = CommentKind.Review,
            SectionKey = section,
            AuthorId = U(author).Id,
            Body = body,
            CreatedAt = at,
        });

    private List<DocumentVersionSection> BuildSections(Document document, DocContent c, int versionNumber)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        static string Ul(IEnumerable<string> items) =>
            "<ul>" + string.Concat(items.Select(i => $"<li>{E(i)}</li>")) + "</ul>";
        static string Ol(IEnumerable<string> items) =>
            "<ol>" + string.Concat(items.Select(i => $"<li>{E(i)}</li>")) + "</ol>";
        static string Labeled(IEnumerable<string> items) =>
            "<ul>" + string.Concat(items.Select(i =>
            {
                var parts = i.Split(" : ", 2);
                return parts.Length == 2 ? $"<li><strong>{E(parts[0])}</strong> : {E(parts[1])}</li>" : $"<li>{E(i)}</li>";
            })) + "</ul>";

        var template = _templates[document.DocumentType!.Id];
        var sections = new List<DocumentVersionSection>();
        foreach (var section in template.Sections.OrderBy(s => s.SortOrder))
        {
            var html = section.Key switch
            {
                "objet" => $"<p>{E(c.Purpose)}</p>",
                "domaine" => $"<p>{E(c.Scope)}</p>",
                "references" => Ul(c.References),
                "definitions" => c.Definitions.Length == 0 ? "<p>Sans objet.</p>" : Labeled(c.Definitions),
                "responsabilites" => Labeled(c.Responsibilities),
                "deroulement" => Ol(c.Steps) + (versionNumber > 1
                    ? $"<p><em>Révision {versionNumber} : contrôles renforcés conformément au retour d'expérience.</em></p>"
                    : ""),
                "risques" => (c.Danger is null ? "" :
                        $"<div class=\"doc-callout doc-callout--danger\"><p><strong>Danger</strong> — {E(c.Danger)}</p></div>")
                    + "<p><strong>Risques identifiés :</strong></p>" + Ul(c.Risks)
                    + "<p><strong>EPI requis :</strong></p>" + Ul(c.Ppe),
                "enregistrements" => Ul(c.Records),
                "annexes" => "<p>Aucune annexe.</p>",
                _ => section.DefaultHtml,
            };
            sections.Add(new DocumentVersionSection { Key = section.Key, Title = section.Title, Html = html, SortOrder = section.SortOrder });
        }
        return sections;
    }

    // ------------------------------------------------------------------ Campagnes de lecture

    private async Task SeedCampaignsAsync(List<DemoDoc> docs)
    {
        var members = await db.Users.Where(u => u.IsActive && u.DepartmentId != null)
            .Select(u => new { u.Id, u.DepartmentId }).ToListAsync();
        var listMembers = db.ChangeTracker.Entries<DistributionList>().ToDictionary(e => e.Entity, e => e.Entity.Members.Select(m => m.UserId).ToList());

        List<string> AudienceOf(Document document) => document.Audiences.SelectMany(a => a.Type switch
        {
            AudienceType.Department => members.Where(m => m.DepartmentId == a.DepartmentId).Select(m => m.Id),
            AudienceType.DistributionList => listMembers[a.DistributionList!],
            AudienceType.User => [a.UserId!],
            _ => [],
        }).Distinct().ToList();

        DemoDoc Doc(string key) => docs.First(d => d.Key == key);

        // (document, ancienneté de la publication, échéance en jours, part signée, comptes qui n'ont pas signé)
        Campaign(Doc("lashing").Document, AudienceOf(Doc("lashing").Document), 10, 0.55, never: ["DKR0005"]);
        Campaign(Doc("ppe").Document, AudienceOf(Doc("ppe").Document), 10, 0.42, never: ["DKR0006", "DKR0005", "DKR0007"]);
        Campaign(Doc("loto").Document, AudienceOf(Doc("loto").Document), 15, 0.92);
        Campaign(Doc("fire").Document, AudienceOf(Doc("fire").Document), 15, 0.97);
        Campaign(Doc("permit").Document, AudienceOf(Doc("permit").Document), 15, 0.86);
        Campaign(Doc("policy").Document, AudienceOf(Doc("policy").Document), 20, 1.0);
        Campaign(Doc("spreader").Document, AudienceOf(Doc("spreader").Document), 10, 1.0);
        Campaign(Doc("waste").Document, AudienceOf(Doc("waste").Document), 30, 0.7, never: ["DKR0006"]);
        Campaign(Doc("preventive").Document, AudienceOf(Doc("preventive").Document), 15, 0.8);
        Campaign(Doc("quay").Document, AudienceOf(Doc("quay").Document), 15, 0.88);
    }

    private void Campaign(Document document, List<string> audience, int dueDays, double signedShare, string[]? never = null)
    {
        var version = _currentVersions.First(c => c.Document == document).Version;
        var launched = version.PublishedAt!.Value;
        var due = launched.AddDays(dueDays);
        var closed = due < _now && signedShare >= 0.85;
        var campaign = new ReadingCampaign
        {
            Document = document,
            Version = version,
            LaunchedAt = launched,
            DueAt = due,
            LaunchedById = Approver.Id,
            Status = closed ? CampaignStatus.Closed : CampaignStatus.Active,
            ClosedAt = closed ? due : null,
            CreatedAt = launched,
        };
        db.ReadingCampaigns.Add(campaign);

        var excluded = (never ?? []).Select(n => U(n).Id).ToHashSet();
        var candidates = audience.Where(id => !excluded.Contains(id)).OrderBy(_ => _random.Next()).ToList();
        var signers = candidates.Take((int)Math.Round(audience.Count * signedShare)).ToHashSet();
        var signingEnd = due < _now ? due : _now;

        foreach (var userId in audience)
        {
            var signature = new ReadSignature { UserId = userId };
            if (signers.Contains(userId))
            {
                var signedAt = launched.AddMinutes(_random.Next(30, Math.Max(31, (int)(signingEnd - launched).TotalMinutes)));
                var pin = _random.Next(3) > 0;
                signature.Status = SignatureStatus.Signed;
                signature.OpenedAt = signedAt.AddMinutes(-_random.Next(2, 15));
                signature.SignedAt = signedAt;
                signature.Method = pin ? SignatureMethod.Pin : SignatureMethod.Password;
                signature.VersionHash = version.ContentHash;
                signature.IpAddress = $"10.20.{_random.Next(1, 40)}.{_random.Next(2, 250)}";
                signature.UserAgent = pin
                    ? "Mozilla/5.0 (Linux; Android 14; SM-A156B) AppleWebKit/537.36 Chrome/131.0 Mobile Safari/537.36"
                    : "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0 Safari/537.36";
                signature.ReadSeconds = _random.Next(45, 600);
                signature.ScrolledToEnd = true;
                var number = _usersById[userId].EmployeeNumber;
                Audit(signedAt, number, AuditActions.Signed, document, $"Signature de lecture de « {document.Title} » v{version.Number}");
            }
            else if (due < _now)
            {
                // Échue : rappels envoyés puis escalade au manager.
                signature.ReminderCount = 3;
                signature.LastReminderAt = _now.AddDays(-1);
                signature.EscalatedAt = due.AddDays(1);
            }
            else if ((due - _now).TotalDays <= 3)
            {
                signature.ReminderCount = 1;
                signature.LastReminderAt = due.AddDays(-3) < _now ? due.AddDays(-3) : null;
            }
            campaign.Signatures.Add(signature);
        }

        // Notifications pour les lectures en attente des campagnes actives.
        if (campaign.Status == CampaignStatus.Active)
        {
            foreach (var pending in campaign.Signatures.Where(s => s.Status == SignatureStatus.Pending))
            {
                Notify(pending.UserId, NotificationType.SignatureRequest, NotificationSeverity.Warning,
                    $"À lire et signer : {document.Title}",
                    $"Version {version.Number} publiée. Échéance le {due:dd/MM/yyyy}.",
                    "/documents/{id}", launched, read: false, document);
            }
        }
    }

    // ------------------------------------------------------------------ Évidences

    private async Task SeedEvidenceAsync(List<DemoDoc> docs)
    {
        Document Doc(string key) => docs.First(d => d.Key == key).Document;

        await Photo(Doc("lashing"), "Contrôle des twistlocks — poste 2", "Twistlocks vérifiés avant levage, deux pièces retirées du service.", "DKR0031", -3, 11);
        await Photo(Doc("lashing"), "Saisissage baie 34 — MSC Dakar", "Barres de saisissage posées et ridoirs serrés.", "DKR0005", -2, 12);
        await Photo(Doc("loto"), "Consignation portique STS 4", "Trois cadenas posés sur le sectionneur principal.", "DKR0041", -20, 13);
        await Photo(Doc("ppe"), "Contrôle EPI — porte principale", "Contrôle inopiné : 46 personnes contrôlées, 2 gilets remplacés.", "DKR0021", -1, 14);
        await Photo(null, "Flaque d'huile sous RTG 12", "Absorbant posé, maintenance prévenue.", "DKR0033", -1, 15);
        await Photo(Doc("waste"), "Zone de stockage des huiles usagées", "Bacs sur rétention, étiquetage conforme.", "DKR0020", -12, 16);

        await Pdf(Doc("fire"), EvidenceType.MeetingMinutes, "Compte-rendu — exercice d'évacuation incendie",
            "Exercice du trimestre : évacuation complète en 7 min 40.", "DKR0003", -35,
            ["Date : exercice trimestriel", "Participants : 212 personnes", "Durée d'évacuation : 7 min 40 s",
             "Écart : point de rassemblement B mal balisé", "Action : nouveau panneau (Maintenance, 15 jours)"]);
        await Pdf(Doc("permit"), EvidenceType.InterventionReport, "Rapport d'intervention — soudure passerelle STS 2",
            "Permis de travail point chaud n° 2026-118, intervention clôturée sans incident.", "DKR0042", -9,
            ["Permis point chaud n° 2026-118", "Surveillance incendie : 1 h après la fin des travaux",
             "Extincteur à proximité : oui", "Clôture : sans incident"]);
        await Pdf(Doc("inspection"), EvidenceType.SupportingDocument, "Fiches d'inspection quai — trimestre",
            "Fiches signées de l'inspection des postes 1 à 4.", "DKR0013", -4,
            ["Poste 1 : conforme", "Poste 2 : deux défenses fissurées", "Poste 3 : échelle corrodée", "Poste 4 : conforme"]);
    }

    private async Task Photo(Document? document, string title, string description, string author, int daysAgo, int seed)
    {
        var file = await files.SaveAsync(DemoAssets.Photo(seed), $"photo-{seed}.png", "image/png", U(author).Id);
        var captured = _now.AddDays(daysAgo).AddHours(-_random.Next(1, 8));
        db.Evidences.Add(new Evidence
        {
            Document = document,
            Type = EvidenceType.Photo,
            Title = title,
            Description = description,
            FileId = file.Id,
            Latitude = PortLatitude + (_random.NextDouble() - .5) * .006,
            Longitude = PortLongitude + (_random.NextDouble() - .5) * .006,
            Accuracy = _random.Next(4, 18),
            CapturedAt = captured,
            AuthorId = U(author).Id,
            DepartmentId = U(author).DepartmentId,
            CreatedAt = captured.AddMinutes(_random.Next(1, 90)),
        });
        Audit(captured, author, AuditActions.EvidenceAdded, document, $"Évidence photo « {title} »");
    }

    private async Task Pdf(Document document, EvidenceType type, string title, string description, string author, int daysAgo,
        string[] lines)
    {
        var slug = DataSeeder.Slug(title);
        var file = await files.SaveAsync(DemoAssets.Pdf(title, lines), $"{slug[..Math.Min(40, slug.Length)]}.pdf",
            "application/pdf", U(author).Id);
        var at = _now.AddDays(daysAgo);
        db.Evidences.Add(new Evidence
        {
            Document = document,
            Type = type,
            Title = title,
            Description = description,
            FileId = file.Id,
            CapturedAt = at,
            AuthorId = U(author).Id,
            DepartmentId = U(author).DepartmentId,
            CreatedAt = at,
        });
        Audit(at, author, AuditActions.EvidenceAdded, document, $"Évidence « {title} »");
    }

    // ------------------------------------------------------------------ Communications

    private void SeedDiscussions(List<DemoDoc> docs)
    {
        Document Doc(string key) => docs.First(d => d.Key == key).Document;
        void Say(Document document, string author, string body, double daysAgo) =>
            db.ReviewComments.Add(new ReviewComment
            {
                Document = document, Kind = CommentKind.Discussion, AuthorId = U(author).Id, Body = body,
                CreatedAt = _now.AddDays(-daysAgo),
            });

        Say(Doc("lashing"), "DKR0031", "Deux twistlocks semi-automatiques retirés ce matin au poste 2, photo ajoutée en évidence.", 3);
        Say(Doc("lashing"), "DKR0005", "Merci. @Fatou Sarr on commande un lot de remplacement pour la semaine prochaine ?", 2.8);
        Say(Doc("lashing"), "DKR0004", "Oui, commande passée. @Awa Ndiaye à intégrer dans la revue des pièces d'arrimage.", 2.5);
        Say(Doc("ppe"), "DKR0021", "Contrôle inopiné porte principale : très bon taux de port, deux gilets usés remplacés.", 1);
        Say(Doc("fire"), "DKR0003", "Le plan arrive à échéance : révision à lancer avec le nouveau point de rassemblement B.", 6);
        Say(Doc("inspection"), "DKR0013", "Photos des défenses du poste 2 ajoutées, je complète l'échéancier.", 1);
    }

    private void SeedDelegations()
    {
        db.Delegations.Add(new Delegation
        {
            FromUserId = Approver.Id, ToUserId = U("DKR0003").Id, Stage = WorkflowStage.FinalApproval,
            StartsAt = _now.AddDays(-40), EndsAt = _now.AddDays(-30), Reason = "Mission à Dubaï (siège DP World).",
            CreatedAt = _now.AddDays(-42),
        });
        db.Delegations.Add(new Delegation
        {
            FromUserId = U("DKR0004").Id, ToUserId = U("DKR0010").Id, Stage = WorkflowStage.LineValidation,
            StartsAt = _now.AddDays(10), EndsAt = _now.AddDays(24), Reason = "Congés annuels.",
            CreatedAt = _now.AddDays(-1),
        });
    }

    private void SeedAlerts(List<DemoDoc> docs)
    {
        Document Doc(string key) => docs.First(d => d.Key == key).Document;

        Notify(U("DKR0004").Id, NotificationType.SlaOverdue, NotificationSeverity.Danger,
            "Validation en retard : Circulation des engins sur le terminal", "Soumis par Moussa Fall il y a 6 jours.",
            "/documents/{id}", _now.AddDays(-2), read: false, Doc("traffic"));
        Notify(U("DKR0003").Id, NotificationType.WorkflowTask, NotificationSeverity.Warning,
            "Revue HSSE à faire : Instruction de travail à quai v2", "Validée par Fatou Sarr, en attente de votre revue.",
            "/documents/{id}", _now.AddDays(-6), read: true, Doc("quay"));
        Notify(U("DKR0003").Id, NotificationType.SlaOverdue, NotificationSeverity.Danger,
            "Revue HSSE en retard : Instruction de travail à quai v2", "Le délai de 3 jours ouvrés est dépassé.",
            "/documents/{id}", _now.AddDays(-1), read: false, Doc("quay"));
        Notify(U("DKR0003").Id, NotificationType.ExpiryAlert, NotificationSeverity.Warning,
            "Plan d'urgence incendie expire dans moins de 30 jours", "Lancez la révision pour garder un document valide.",
            "/documents/{id}", _now.AddDays(-3), read: false, Doc("fire"));
        Notify(U("DKR0003").Id, NotificationType.ExpiryAlert, NotificationSeverity.Danger,
            "Politique HSSE du Terminal expirée", "Le document est à réviser.",
            "/documents/{id}", _now.AddDays(-30), read: true, Doc("policy"));
        Notify(Approver.Id, NotificationType.WorkflowTask, NotificationSeverity.Warning,
            "Approbation finale : Manutention des marchandises dangereuses (IMDG)", "Revue HSSE validée par Ndeye Fatou Diagne.",
            "/documents/{id}", _now.AddDays(-4), read: false, Doc("imdg"));
        Notify(U("DKR0013").Id, NotificationType.WorkflowDecision, NotificationSeverity.Warning,
            "Modifications demandées : Rapport d'inspection quai", "Ibrahima Sow a laissé un commentaire.",
            "/documents/{id}", _now.AddDays(-2), read: false, Doc("inspection"));
        Notify(U("DKR0014").Id, NotificationType.WorkflowDecision, NotificationSeverity.Danger,
            "Document rejeté : Contrôle d'accès des visiteurs et prestataires", "Rejeté en revue HSSE par Awa Ndiaye.",
            "/documents/{id}", _now.AddDays(-11), read: true, Doc("access"));
        Notify(U("DKR0005").Id, NotificationType.Mention, NotificationSeverity.Info,
            "Fatou Sarr vous a répondu", "« Oui, commande passée. »",
            "/documents/{id}", _now.AddDays(-2.5), read: false, Doc("lashing"));

        // E-mails de publication (boîte d'envoi)
        foreach (var key in new[] { "lashing", "ppe" })
        {
            var document = Doc(key);
            var version = _currentVersions.First(c => c.Document == document).Version;
            foreach (var to in new[] { "operations@docuflow.demo", "hsse@docuflow.demo" })
            {
                db.EmailOutbox.Add(new EmailOutbox
                {
                    To = to,
                    Subject = $"[DocuFlow] Publication : {document.Title} (v{version.Number})",
                    HtmlBody = $"<p>Bonjour,</p><p>La version {version.Number} de <strong>{WebUtility.HtmlEncode(document.Title)}</strong> " +
                               $"({document.Code}) est publiée.</p><p>Nature des changements : {WebUtility.HtmlEncode(version.ChangeSummary)}</p>" +
                               "<p>Merci de la lire et de la signer dans DocuFlow.</p>",
                    TextBody = $"La version {version.Number} de {document.Title} ({document.Code}) est publiée.",
                    Status = EmailStatus.Sent,
                    Attempts = 1,
                    CreatedAt = version.PublishedAt!.Value,
                    SentAt = version.PublishedAt.Value.AddSeconds(40),
                });
            }
        }
        db.EmailOutbox.Add(new EmailOutbox
        {
            To = U("DKR0006").Email!,
            Subject = "[DocuFlow] Rappel : Port des EPI obligatoires à lire et signer",
            HtmlBody = "<p>Bonjour Aminata,</p><p>Il vous reste moins de 3 jours pour lire et signer <strong>Port des EPI obligatoires</strong>.</p>",
            Status = EmailStatus.Pending,
            CreatedAt = _now.AddMinutes(-20),
        });

        // Quelques connexions pour le journal.
        foreach (var (number, hours) in new[] { ("DKR0003", 2), ("DKR0004", 5), ("DKR0002", 26), ("DKR0006", 30), ("DKR0007", 50) })
        {
            var user = U(number);
            _audit.Add(() => new AuditLog
            {
                OccurredAt = _now.AddHours(-hours), UserId = user.Id, UserName = user.FullName, Action = AuditActions.SignIn,
                Summary = "Connexion", IpAddress = "10.20.1.15", UserAgent = "Mozilla/5.0",
            });
        }
    }

    private void Notify(string userId, NotificationType type, NotificationSeverity severity, string title, string body,
        string url, DateTime createdAt, bool read, Document document) =>
        db.Notifications.Add(new Notification
        {
            UserId = userId, Type = type, Severity = severity, Title = title, Body = body,
            // Les notifications sont créées après l'insertion des documents : l'identifiant est connu.
            Url = url.Replace("{id}", document.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
            CreatedAt = createdAt, ReadAt = read ? createdAt.AddHours(2) : null,
        });

    private void Audit(DateTime at, string actor, string action, Document? document, string summary)
    {
        var user = U(actor);
        _audit.Add(() => new AuditLog
        {
            OccurredAt = at,
            UserId = user.Id,
            UserName = user.FullName,
            Action = action,
            EntityType = document is null ? null : nameof(Document),
            EntityId = document?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Summary = summary,
            IpAddress = $"10.20.{_random.Next(1, 40)}.{_random.Next(2, 250)}",
        });
    }
}
