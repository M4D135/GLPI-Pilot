//! Grammatical patterns and closed word lists from Assistant/TicketAsked.cs.
use regex::Regex;
use std::collections::HashSet;
use std::sync::LazyLock;
fn regex(expr: &str) -> Regex {
    Regex::new(expr).expect("ticket grammar")
}
const KIND: &str = r"(?:tickets?|incidents?|demandes?|fiches?|interventions?)";
const POLITE: &str = r"(?:(?:bonjour|bonsoir|salut|hello|stp|svp|s il (?:te|vous) plait|ok|et|alors|bon|dis|du coup|maintenant|d abord) )*";
const ASKED: &str = r"(?:(?:est ce que )?(?:peux tu|tu peux|pourrais tu|tu pourrais|pouvez vous|vous pouvez|pourriez vous|vous pourriez|tu sais|sais tu|vous savez|savez vous) |(?:aide|aidez) moi a |merci de |(?:je|on|j) (?:veux|veut|voudrais|voudrait|aimerais|aimerait|dois|doit) |(?:il|ce qu il) (?:me|nous) faut(?:drait)? |j ai besoin (?:de |d )?)?(?:(?:dis|dites|dire|rappelle|rappeler|explique|expliquer|montre|montrer|donne|donner) (?:moi |nous )?|(?:me |nous )?(?:dire |rappeler |expliquer |faire savoir )?|savoir )";
const HOW: &str = r"(?: (?:moi|nous|vite|vite fait|rapidement|brievement|simplement|juste|un peu|stp|svp|en (?:une?|deux|trois|quatre|cinq|quelques|[0-9]+) (?:mots?|lignes?|phrases?|points?)|en (?:bref|gros)))*";
const TELL: &str = r"(?:(?:resume|recap|synthetise)\w*|(?:fais|fait|faire|faites|donne|donner|donnez|sors|ecris|prepare|preparer)(?: (?:moi|nous))?(?: vite| rapidement)? (?:un|une|le|la) (?:\w+ )?(?:resume|recap\w*|synthese|point|topo|bilan)(?: \w+)?|(?:(?:un|une|le) )?(?:\w+ )?(?:resume|recap|recapitulatif|synthese|topo|point|bilan))";
const WHERE: &str = r"(?:ou (?:en (?:est|sont)(?: (?:t )?(?:on|il|elle))?|(?:on|ca|c) en est)|(?:on|ca|c) (?:en )?est ou|quoi de neuf|(?:du nouveau|des nouvelles))";
const LINK: &str = r"(?: (?:de|du|d|des|sur|dans|pour|avec|au|a|concernant|a propos de))*";
const ARTICLE: &str = r"(?: (?:le|la|l|ce|cet|cette|mon|ma|notre))?";

pub(super) static ORDER: LazyLock<Regex> = LazyLock::new(|| {
    let numbered = format!(r"{KIND}(?: ticket)?(?: glpi)?(?: (?:nº?|no|numero|id))? ?([0-9]+)");
    let this = format!(r" (?:ce|cet|cette) {KIND}\b");
    regex(&format!(
        r"^{POLITE}(?:{ASKED}(?:{TELL}|{WHERE}){HOW}{LINK}(?:{ARTICLE} {numbered}|{ARTICLE}(?: (?:nº?|no|numero))? ([0-9]{{3,10}})\b|{this})|(?:explique|raconte)r?{HOW}{LINK}(?:{ARTICLE} {numbered}|{this}))"
    ))
});
pub(super) static BEGINS: LazyLock<Regex> = LazyLock::new(|| {
    regex(&format!(
        r"^{POLITE}{ASKED}(?:resume|recap|synthetise)\w*\b"
    ))
});
pub(super) static COURTESY: LazyLock<Regex> = LazyLock::new(|| regex(&format!("^{POLITE}")));
pub(super) static MEANT: LazyLock<Regex> =
    LazyLock::new(|| regex(&format!(r"\b(?:ce|cet|cette|le|la|l) {KIND}\b")));
pub(super) static REFERENCE: LazyLock<Regex> = LazyLock::new(|| {
    regex(&format!(
        r"(?:\b(?:le|la|l|du|de|d|au|ce|cet|cette|sur|dans|pour|avec|mon|ma|notre) )*\b{KIND}(?: ticket)?(?: glpi)?(?: (?:nº?|no|numero|id))? ?[0-9]+"
    ))
});

pub(super) static BARE: LazyLock<Regex> = LazyLock::new(|| {
    regex(
        r"(?:^(?:(?:le|la|du|sur le|pour le) )?|\b(?:le|la|du|au|sur|n|no|numero) )([0-9]{3,10})\b",
    )
});
pub(super) static LABEL: LazyLock<Regex> = LazyLock::new(|| {
    regex(r"(?i)^\W*(?:(?:le|la|sur le)\s+)?(?:n\s*[°oº]?\s*)?([0-9]{1,10})\s*[:,–—-]\s")
});
pub(super) static SENTENCES: LazyLock<Regex> = LazyLock::new(|| regex(r"[.?!;\n]+"));
pub(super) static OTHER: LazyLock<Regex> = LazyLock::new(|| {
    regex(
        r"\b(?:un|une|quel|quelle|mon|ma) (?:tickets?|incidents?|demandes?|fiches?)\b|\bsolutions? pour\b|\b(?:une|des|d autres?|aucune) (?:\w+ )?solutions?\b",
    )
});
pub(super) static TOSOMEBODY: LazyLock<Regex> = LazyLock::new(|| {
    regex(
        r"\b(?:dis|dites|dire|explique|expliquer|montre|montrer|donne|donner|rappelle|rappeler|indique|indiquer|precise|reponds|ecris) (?:(?:le|la|les|ca) )?(?:au|aux|a l|a la|a [a-z]{4,}|lui|leur)\b|\b(?:un|une) (?:\w+ )?(?:suivi|commentaire|reponse|tache|solution|note)\b",
    )
});
pub(super) static ALSO: LazyLock<Regex> = LazyLock::new(|| {
    regex(
        r"(?i)(?:^|[,;.:!?]\s*|\b(?:et|puis|ensuite|apr[èe]s)\s+)(?:(?:le|la|les|lui|leur|me|nous|tu peux|peux-tu)\s+){0,2}(?:ferm|cl[ôo]tur|r[ée]sou|ajout|affect|assign|attribu|met[st]|relanc|r[ée]pon[ds]|transf[èeé]r|escalad|rouvr|envo[iy]|pr[ée]vien|pr[ée]ven|supprim|chang|modifi|compar|list|cherch|trouv|tradui|valid|imprim|propos|conseil|r[ée]dig|cr[ée]e)\w*|\b(?:et|puis|ensuite|ainsi que)\s+(?:le|du|au|celui|ceux|les\s+autres)\s+(?:#\s*)?(?:ticket\s*)?[0-9]|\b(?:quoi|que)\s+faire\b|\bcomment\s+(?:le\s+|la\s+)?(?:r[ée]soudre|r[ée]gler|d[ée]panner|faire|proc[ée]der)\b|\b(?:en\s+pdf|e-?mail|mail|courriel|sms|lettre)\b|\b(?:un|par)\s+(?:\w+\s+)?message\b",
    )
});
pub(super) static ITWAS: LazyLock<Regex> =
    LazyLock::new(|| regex(r"\bt (?:il|elle)\b|\b(?:il|elle) (?:a|est) "));
pub(super) static TURNS: LazyLock<Vec<(Regex, &str)>> = LazyLock::new(|| {
    vec![
        (regex(r"\bs il (?:te|vous) plait\b"), "stp"),
        (
            regex(
                r"\b(?:fais|fait|faire|faites|refais)(?: moi| nous)? ((?:un|une|le|la) (?:\w+ ){0,2}(?:resume|recap\w*|synthese|point|topo|bilan|historique|deroule|fil|chronologie)\b)",
            ),
            "$1",
        ),
        (
            regex(
                r"\b(?:qu est ce qu il|ce qu il|que|il|qu est ce qui|ce qui) reste(?: t il)?(?: quoi)? a faire\b",
            ),
            "avancement",
        ),
        (
            regex(r"\breste t il (?:\w+ )?(?:chose )?a faire\b"),
            "avancement",
        ),
        (
            regex(
                r"\bou (?:(?:on|tu|vous|nous|il|elle|ca|c|t) )*en (?:est|sont|etes|es|sommes)\b|\ben (?:est|sont|etes) (?:(?:on|vous|il|elle|la|reste|restes) )*ou\b|\best ou\b",
            ),
            "avancement",
        ),
        (regex(r"\bqu est ce qu[ie]?\b|\bce qu[ie]?\b"), "quoi"),
        (
            regex(r"\betats? des lieux\b|\bvue d ensemble\b|\bcomptes? rendus?\b"),
            "bilan",
        ),
        (
            regex(
                r"\b(?:fini|finit|finir|finissent) par (?:le |la |l )?(?:regler|resoudre|corriger|reparer|depanner|debloquer|fermer|cloturer)\b",
            ),
            "fini",
        ),
        (
            regex(r"\bdu nouveau\b|\bquoi de neuf\b|\bdes nouvelles\b"),
            "avancement",
        ),
        (regex(r"\bderniers? messages?\b"), "echanges"),
        (
            regex(
                r"\ben (?:(?:une?|deux|trois|quatre|cinq|quelques|[0-9]+) )+(?:mots?|lignes?|phrases?|points?)\b",
            ),
            "bref",
        ),
        (regex(r"\bquoi (?:s y|se|s) passe\b"), "avancement"),
        (
            regex(r"\b(a|avait|ont)( deja| bien)? demande\b"),
            "a signale",
        ),
        (
            regex(
                r"\b(?:c est|c etait|il y a|y a|y a t il) quoi\b|\bquoi (?:il |on |s |se )*(?:y a|y trouve|trouve|a|contient|dit)(?: t il)?( (?:dans|dedans|dessus|sur|le|la)\b|$)|\bque (?:dit|contient|raconte)\b|\b(?:dit|contient|raconte) quoi\b|\bde quoi (?:ca |il |elle )?(?:parle|s agit|traite)\b|\bparle de quoi\b|\bquel est le probleme\b",
            ),
            "contenance$1",
        ),
        (regex(r"^(?:que|qu) "), "quoi "),
    ]
});
pub(super) static SUMMARY: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "avancee avancees avancement bilan chronologie deroule deroulement fil historique parcours point
    progression recap recapitulatif recapitule recapituler resume resumer resumes synthese synthetise
    synthetiser topo".split_whitespace().collect()
});
pub(super) static EVENTS: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "commentaire commentaires echange echanges etape etapes evenement evenements notes nouveautes reponse
    reponses retour retours suivi suivis".split_whitespace().collect()
});
pub(super) static CONTENT: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "action actions cause causes conclusion conclusions contenu contexte decision decisions denouement
    descriptif description diagnostic element elements essai essais geste gestes info information
    informations infos intervention interventions issue journal manip manips manipulation manipulations motif
    objet parle raconte raconter racontes raison resolution resultat resultats solution solutions sujet tache
    taches test tests trace traces".split_whitespace().collect()
});
pub(super) static MOVED: LazyLock<HashSet<&str>> =
    LazyLock::new(|| "avance bouge evolue progresse".split_whitespace().collect());
pub(super) static PERFORMED: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "ajoute arrete commence conclu constate convenu decide discute ecrit ecrite ecrits effectue effectuee
    effectuees enchaine entrepris essaye essayes fait faite faites faits lance mis mise note notee observe
    passe prevu prevue propose proposee realise realisee realisees remarque repondu signale signalee tente
    tentee tentes teste testes verifie".split_whitespace().collect()
});
pub(super) static SETTLED: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "clos close cloture cloturee corrige corrigee debloque debloquee depanne depannee ferme fermee fini finie
    regle reglee repare reparee resolu resolue solutionne termine terminee traite traitee".split_whitespace().collect()
});
pub(super) static STUCK: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "attend attendent bloque bloquent cloche coince coincent manque manquent"
        .split_whitespace()
        .collect()
});
pub(super) static AUXILIARY: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "a as avaient avait avez aviez avons contenance est etait ete eu ont"
        .split_whitespace()
        .collect()
});
pub(super) static ASKING: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "comment laquelle lequel lesquelles lesquels ou quel quelle quelles quelque quels quoi"
        .split_whitespace()
        .collect()
});
pub(super) static PEOPLE: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "agent agents client collegue collegues dame demandeur equipe fournisseur gars gens mec monsieur personne
    prestataire salarie support technicien techniciens usager user utilisateur".split_whitespace().collect()
});
pub(super) static NEUTRAL: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "a actuel actuelle actuellement affaire ai aimerais alors an annee apparemment appliquee appliquees apres
    as au aujourd autre autres aux avaient avait avant avec avez aviez avis avons bah balance ben besoin bien
    bon bonjour bonsoir bref breve brievement c ca cas ce cela ces cet cette chaque cherche chose choses
    clair comme comment complet complete comprendre concernant connaitre courant court courte creation d dans
    de debut decrire decris dedans deja demande depart depuis dernier derniere dernierement dernieres
    derniers des dessus detail detaille detailler details dimanche dire direct directement dis dit dites dois
    doit donc donne donner donnes donnez dossier du elle elles en encore ensuite entier entiere entre es
    essentiel est et etaient etait etat ete etes eu eues euh exactement explique expliquer expliques faudrait
    faut fiche file fin final finalement general generale genre global globale globalement gros grosso hein
    hello hier hui ici il ils important importante importantes importants incident indique indiquer instant j
    je jeudi jour jours jusqu jusque juste l la laquelle le lequel les lesquelles lesquels leur ligne lire
    longtemps lu lui lundi m ma machin maintenant mais mardi matin me meme menee menees merci mercredi mes
    modo moi moins mois moment mon montre montrer montres nos notamment notre nous nouveau ok on ont origine
    ou oublie ouvert ouverte ouverture par perdu petit petite peu peut peux plait plus pour pourrais pourriez
    pouvez precis precise preciser present presente presenter principal principale principalement principales
    principaux probleme propos qu quand que quel quelle quelles quelque quels quoi rapide rapidement rappeler
    rappelle rappelles recemment recent recente recentes recents recu recue recus remets remettre resitue
    resituer reste restes retrouver rien s sa sais sait salut samedi sans savez savoir se semaine ses si
    signalement simplement situer sommes son sont sors sortez stade statut stp sur surtout svp t te telephone
    temps ticket tiens titre toi toujours tous tout toute toutes tres trop trouver truc trucs tu un une
    vendredi veut veux visiblement vite voila voir vos votre voudrais voudrait vous vraiment vu y".split_whitespace().collect()
});
