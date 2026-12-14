# R04 — Confidentialité du rapport à transmettre

Les trois premiers cas supposent un journal modifié ou produit par une autre version. Read accepte ces chaînes après contrôle du format (RelaisJournalReview.cs:54-72). Les exemples utilisent texts=false.

- CERTAIN — RelaisJournalReview.cs:161,164,177-180,195,207. Avec modele = « C:\Essai\Zorvex.gguf » et une étape lecture de genre « ouvrir le ticket 78341 », le JSON et le Markdown reproduisent le chemin et la demande. Même copie pour application, mode et avis. Le JSON reprend aussi source, reasoning, commit, debut et fin. Valider les codes sur listes fermées, les versions, empreintes et dates par format strict et remplacer tout modèle inconnu par un libellé neutre.
- CERTAIN — RelaisJournalReview.cs:104,117,165,208. Avec erreur.type = « suivi du ticket 78341 » ou une clé de reponse.components « essai@example.invalid » dont state vaut « fallback », le détail du constat expose le texte ou l’adresse dans les deux rapports. Omettre le détail de question-en-erreur et composant-absent à l’export.
- CERTAIN — RelaisJournalReview.cs:88,99,165,208,337. Une étape dossier avec absents = ["78341 - accès refusé au dossier 92817"] devient « T1 - accès refusé au dossier 92817 » sans autre alias préalable. Seul le préfixe numérique est remplacé dans les deux rapports. Rejeter les éléments qui ne sont pas composés de 1 à 10 chiffres ASCII avant Named.

Avec inclusion explicite des textes, seul le JSON est concerné.

- CERTAIN — RelaisJournalReview.cs:167,316 et RelaisBench.cs:386-392. Avec texts=true, « ticket #78341 de Zorvex, C:\Essai\fiche, 2001:db8::7 » reste intact dans question, answer ou message de repli, et commentaire. Le numéro permet de retrouver le ticket malgré les alias. Réserver ces trois textes au fichier privé et garder le rapport à transmettre sans texte.
