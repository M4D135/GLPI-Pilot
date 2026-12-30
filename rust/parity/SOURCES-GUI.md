# Sources et filtres dans la fenêtre d’origine

Le client Windows utilise le pont de l’interface d’origine. Les tests de fenêtre passent par ce pont dans un profil de vérification isolé. Le code C# sert uniquement à produire les références de comparaison.

## Sélection de tableau de bord

Les commandes `dashboard.selection.get` et `dashboard.selection.remember` portent sur la dernière sélection générale, personnelle ou métier. Elles fonctionnent aussi avant l’ouverture d’une liste. Les identifiants sont dédupliqués. Réordonner la même sélection n’écrase pas l’ordre enregistré. Une modification effective déclenche la notification des paramètres sans changer la révision des tickets. Cette distinction empêche le rejet injustifié de la prochaine requête.

Le profil Windows enregistre ces préférences chiffrées. La simulation et le fichier de test gardent leurs propres valeurs en mémoire. Le test Windows relit les paramètres depuis le disque, vérifie l’isolement du fichier de test et contrôle le retour aux préférences précédentes. Les filtres enregistrés par nom et la copie des identifiants font l’objet de comparaisons séparées.

## Import, colonnes et cache

Le choix d’un fichier et son ouverture sont deux étapes. La seconde vérifie de nouveau le profil, la révision, le délai et les octets du fichier. La limite de lecture est de 16 Mio. Les formats pris en charge sont CSV, TSV, TXT, XLSX et XLSM. Le lecteur n’exécute ni macro ni formule. L’import privé peut lire les résultats déjà enregistrés dans le classeur. Les valeurs absentes et les exclusions de lignes ou colonnes masquées sont signalées.

La grille, les cellules et les indicateurs lisent les colonnes identifiées dans la liste ouverte. La dernière liste privée peut être rouverte sans le fichier initial depuis le cache local chiffré du profil. Les essais et la démonstration n’alimentent pas ce cache. Son effacement confirmé conserve les lignes et le panier en cours. Les documents et les conversations GLPI ne sont pas inclus dans une liste importée.

## Reproduire sur des données fictives

Le flux [rust-parite.yml](../../.github/workflows/rust-parite.yml) vérifie les sources 6.4.0 et exécute les comparaisons sur Windows. Les sorties de référence sont indépendantes de la matrice.

| Générateur | Référence | Ce que le test compare |
| --- | --- | --- |
| WeatherReference, Check-Saved | selection-saved.json | 36 lectures, écritures et erreurs de sélection |
| SourceSessionReference | selection-session.json | État, changement de révision et notification dans la session d’origine |
| WeatherReference, Check-Selection | weather-selection.json | Seuils, suppression et copie d’identifiants |
| RecordReference, Check-Access | source-access.json | Droits des 537 commandes selon la source et 18 cas de panier |
| RecordReference, Check-Cells | cells-640.json | Coordonnées, rôles de colonnes, valeurs et états de cache |

Exécuter les tests du paquet `pilot-portal` puis `rust/portal/Check.ps1` avec `-Original` et ensuite avec `-Original -WithAssistant`, dans deux répertoires de rapports distincts. Le vérificateur de `tests/WindowsPortalReport` exige les marqueurs de réouverture et les résultats des contrôles. Ces scénarios ciblés ne certifient pas les autres parcours ni une identité visuelle sur chaque écran.

## Colonnes et vues nommées

Le mode `--views` de SourceSessionReference produit `views-session.json`. Les 33 appels de la version 6.4 couvrent la lecture, les colonnes manquantes ou en double, le classement, le remplacement, les limites des filtres et tris, les identifiants invalides et le retrait. Le stockage Rust conserve séparément les préférences et la présentation calculée. L’écriture est verrouillée et recontrôle le profil avant le remplacement. Une erreur de déchiffrement ne déclenche pas la réinitialisation du fichier.

Les deux parcours du GUI enregistrent une vue et une largeur de 444 sur une liste, vérifient l’isolement d’un fichier de test, rouvrent cette vue à partir du cache, appliquent ses filtres puis la retirent. Les fichiers chiffrés appartiennent à ce client Rust. La reprise automatique d’anciens fichiers de préférences C# et la comparaison pixel par pixel avec le client C# restent à qualifier.

## Relevé de tickets et panier

Le bouton d’actualisation de tout l’historique exige une demande explicite et une confirmation. La fenêtre privée vérifie les permissions, le site, le profil GLPI, l’entité, les critères, le total et l’ordre des identifiants. Les champs affichés doivent être identiques sur les deux passages entourant la lecture des conversations. La grille accepte au plus 100 000 lignes, 256 colonnes, un million de cellules et 64 Mio de valeurs. Aucun relevé partiel n’est installé si la vérification échoue. Cette commande ne remplace jamais une recherche affichée par la lecture de toute l’installation. Le relevé du navigateur reste lié à la session privée. Seules les préférences, les clés du panier et la structure de colonnes sont conservées.

Le test Windows `-Live` utilise le navigateur et intercepte les requêtes vers un site fictif. Il vérifie la publication de deux lignes et six colonnes, la relecture d’une cellule, le refus d’une révision périmée, l’effacement en mémoire et la sélection du passage cité sans écriture sur le serveur. Il ne valide pas une authentification sur une installation réelle.

`history-session.json` est produit par SourceSessionReference avec `--history`. Les 36 appels C# concernent six observations et deux installations. Les tests comparent les colonnes, les clés, la position des numéros, la sélection après réorganisation, le refus d’une révision obsolète, la non-sélection des doublons et l’acceptation du schéma. Cinq comparaisons supplémentaires couvrent les doublons d’en-têtes, les réordonnancements et les suggestions de renommage.

## Classeur et CSV du relevé

Le moteur Rust prépare le fichier depuis les valeurs complètes et propose sa destination dans le dialogue Windows. La projection de la vue conserve l’ordre et la visibilité des colonnes et applique les critères de la grille sans pagination. Le moteur vérifie une nouvelle fois la révision, le profil et, pour une lecture du navigateur, la session avant de publier le fichier. Il ne remplace aucun fichier existant.

La référence `exports-session.json` provient de la commande `--exports` de SourceSessionReference. Elle compare dix parcours de la version 6.4 sur données fictives, dont la vue complète, le panier trié, la vue vide, l’annulation du dialogue et la révision périmée. Le test vérifie les octets CSV et, dans le classeur, les parties Open XML, la feuille de données, les types, les zéros en tête, la protection des formules et les filtres. En recette du GUI, le client prépare les octets puis annule avant l’écriture sur le disque. Les classeurs préparent au maximum 64 Mio de données. Un test exporte 603 lignes malgré une pagination limitée à une ligne. Une cellule de 3 200 unités UTF-16 est conservée intégralement.
