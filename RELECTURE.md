# Mission 29 — relecture du commit 8404b4e179a5ea159b1e4f886d9e13272300a006
Périmètre : contrôles d’attribution et d’intention de recherche ; chemins relatifs au dépôt.

1. CERTAIN — `tests/TicketResolutionChecks/RelaisAttributionChecks.cs:188` — Entrée : « Dans le ticket #8940, le technicien confirme-t-il avoir remplacé le ventilateur ? ».
   Preuve/effet : enlever « ne … pas » dans `RelaisAttribution.cs:331` conserve un `Unconfirmed` non vide ; `RelaisAnswer.cs:861` le recopie en message. « Je peux confirmer cette action à partir du dossier indiqué. » satisfait `Contains("confirmer")`, avec les mêmes sources vides et la même carte : une confirmation sans preuve passe.
   Correctif minimal : comparer le message à la phrase négative déterministe attendue, en conservant les contrôles des sources et de la carte.

2. CERTAIN — `tests/TicketResolutionChecks/RelaisAttributionChecks.cs:65` — Entrée : « Comparer les tickets #8811 et #8812 », dans les deux ordres de candidats déjà testés.
   Preuve/effet : au retour de `RelaisAttribution.cs:338`, remplacer `available` par `available.Select(_ => available[0]).ToList()` produit `Evidence=[0,0]` ; `Exclusive && Evidence.Count==2` passe dans les deux ordres. Le `ToHashSet` de `RelaisAnswer.cs:767` ne garde ensuite qu’un ticket.
   Correctif minimal : comparer les identifiants sélectionnés, triés, à `["8811","8812"]` avec `SequenceEqual`, qui interdit aussi les doublons.

3. CERTAIN — `tests/TicketResolutionChecks/RelaisAttributionChecks.cs:153` — Entrée : huit solutions « Le connecteur de la station a été nettoyé sur le port 1. » à « … port 8. », puis la cible #8940 ; contrôle de remontée ligne 166.
   Preuve/effet : `TicketLibraryResolutionService.cs:239` élimine les chiffres isolés ; les huit solutions ont la même clé et `RelaisSearch.cs:174-178` les fusionne. La cible est le deuxième cas distinct ; limiter à tort la lecture élargie à trois cas en `RelaisSearch.cs:112` laisse réussir le contrôle annoncé au neuvième rang.
   Correctif minimal : utiliser huit solutions distinctes après normalisation, puis vérifier qu’une lecture ordinaire limitée à trois cas exclut la cible avant de tester sa remontée.

4. CERTAIN — `tests/TicketResolutionChecks/RelaisIncidentIntentChecks.cs:138` et `:256` — Entrée : « Y a-t-il un ticket sur la timbreuse qui abîme les enveloppes ? », ainsi que le scénario avec vecteurs.
   Preuve/effet : tous les faux reclasseurs ignorent la question. Remplacer son argument par `""` aux appels de `RelaisIncidentIntent.cs:277,358` conserve passages, scores et assertions : le contrôle accepte un reclasseur privé du sujet.
   Correctif minimal : capturer la question et compter les appels dans les doubles, puis vérifier ces valeurs après chaque appel testé, sur les parcours lexical et vectoriel ; les exceptions lancées dans le double peuvent être absorbées par le code de production.

5. CERTAIN — `tests/TicketResolutionChecks/RelaisIncidentIntentChecks.cs:229` — Entrée : « Un agent a-t-il constaté une amélioration ? » après une question sur #9404.
   Preuve/effet : le faux `Write` lève dans `RelaisReading.ReadAsync` avant le rattachement effectif de `RelaisAnswer.cs:755` ; le catch ligne 230 transforme cette interruption en « modèle », accepté par `followed!="incidents"`. Supprimer le rattachement à #9404 échappe donc au contrôle.
   Correctif minimal : faire répondre le faux modèle avec un JSON de lecture valide, laisser `AskAsync` terminer et vérifier au minimum que `Thread.Question` conserve la référence #9404.

Validation : chemins et assertions suivis pas à pas ; suite .NET non exécutée ici, SDK absent. Les mutations décrites sont des contre-exemples de lecture, sans modification du code relu.
