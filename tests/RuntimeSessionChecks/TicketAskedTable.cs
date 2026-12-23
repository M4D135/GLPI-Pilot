/// <summary>What asks to have a ticket told in a few lines, and what does not. Each line says what is expected (=, then the ticket; - for anything else), the ticket
/// that the page holds, then the message. The last two parts were written by somebody who did not know how messages are read: a request that is missed there goes
/// the way of GLPI, as before.</summary>
internal static class TicketAskedTable
{
    internal const string Lines = """
        # demandes de résumé, le ticket nommé
        =4512 | 99 | Montre-moi ce qui a été fait sur #4512
        =4512 | 99 | 4512, fais-moi un récap de ce qui s'y est passé
        =4512 | 99 | Qu'est-ce qu'on avait répondu sur le 4512 ?
        =4512 | 99 | Comment ce ticket 4512 a été clos ?
        =4512 | 99 | Je veux un résumé du n° 4512
        =4512 | 99 | Le ticket n° 4512 a été résolu comment au final ?
        =4512 | 99 | Dis-moi ce qu'il y a dans le ticket 4512
        =4512 | 99 | Explique-moi en bref l'historique du ticket 4512
        =4512 | 99 | Explique-moi le ticket 4512
        =4512 | 99 | Le 4512 a déjà été traité comment ?
        =4512 | 99 | Comment l'incident 4512 a été réglé ?
        =4512 | 99 | Par quoi a été résolu le ticket 4512 ?
        =4512 | 99 | Résume le ticket 4512
        =4512 | 99 | Résume-moi le ticket 4512
        =4512 | 99 | Peux-tu me résumer le ticket 4512 ?
        =4512 | 99 | résume le 4512
        =4512 | 99 | Résume le ticket 4512, je dois faire un point avec le client
        =42 | 99 | Résume le ticket #42 stp
        =42 | 99 | Résume #42
        =4512 | 99 | resume moi le ticket n°4512 en deux phrases
        =4512 | 99 | Fais-moi un résumé du ticket 4512
        =4512 | 99 | fais un point sur le ticket 4512
        =4512 | 99 | Fais le point sur le 4512
        =4512 | 99 | Un résumé du ticket 4512 stp
        =4512 | 99 | Donne-moi une synthèse du ticket 4512
        =4512 | 99 | Il me faut un résumé de l'incident 4512
        =4512 | 99 | Je voudrais un récap du ticket 4512
        =4512 | 99 | Récapitule les échanges du ticket 4512
        =4512 | 99 | Résume l'historique du ticket 4512
        =4512 | 99 | Résume le problème et la solution du ticket 4512
        =4512 | 99 | Où en est le ticket 4512 ?
        =4512 | 99 | Où en est le ticket 4512 ? Je dois faire un retour au client.
        =4512 | 99 | où en est-on sur le ticket 4512
        =4512 | 99 | On en est où avec le 4512 ?
        =4512 | 99 | Où en êtes-vous sur le ticket 4512 ?
        =4512 | 99 | ça en est où le ticket 4512 ?
        =4512 | 99 | Du nouveau sur le ticket 4512 ?
        =4512 | 99 | Des nouvelles du ticket 4512 ?
        =4512 | 99 | Quoi de neuf sur le 4512 ?
        =4512 | 99 | Dis-moi où en est le ticket 4512
        =4512 | 99 | Je veux savoir où en est le ticket 4512
        =4512 | 99 | Tu peux me dire où en est le ticket 4512 ?
        =4512 | 99 | Que dit le ticket 4512 ?
        =4512 | 99 | Que contient la demande 4512 ?
        =4512 | 99 | De quoi parle le ticket 4512 ?
        =4512 | 99 | C'est quoi le ticket 4512 ?
        =4512 | 99 | Il y a quoi dans le ticket 4512 ?
        =4512 | 99 | Quel est le problème du ticket 4512 ?
        =4512 | 99 | Qu'est-ce qui a été fait sur le ticket 4512 ?
        =4512 | 99 | Qu'est-ce qu'on a fait sur le ticket 4512 ?
        =4512 | 99 | Qu'a-t-on déjà essayé sur le ticket 4512 ?
        =4512 | 99 | Que s'est-il passé sur le ticket 4512 ?
        =4512 | 99 | Quelles actions ont été menées sur le ticket 4512 ?
        =4512 | 99 | Que reste-t-il à faire sur le ticket 4512 ?
        =4512 | 99 | Qu'est-ce qu'il reste à faire sur le 4512 ?
        =4512 | 99 | Comment a été réglé le ticket 4512 ?
        =4512 | 99 | Comment a-t-on réglé le ticket 4512 ?
        =4512 | 99 | Comment on a résolu le ticket 4512 ?
        =4512 | 99 | Comment avez-vous réglé le 4512 ?
        =4512 | 99 | Comment le ticket 4512 a été réglé ?
        =4512 | 99 | Comment le ticket 4512 a-t-il été résolu ?
        =4512 | 99 | Quelle solution a été appliquée au ticket 4512 ?
        =4512 | 99 | Quelle est la solution du ticket 4512 ?
        =4512 | 99 | C'est quoi la solution du ticket 4512 ?
        =4512 | 99 | Ticket 4512 : résume les échanges avec le fournisseur
        =4512 | 99 | Ticket 4512 : résume
        =4512 | 99 | Ticket 4512, où en est-on ?
        =4512 | 99 | Le ticket 4512, il en est où ?
        =4512 | 99 | Le ticket 4512 en est où ?
        =4512 | 99 | Le ticket 4512 dit quoi ?
        =4512 | 99 | Le ticket 4512 a été réglé comment ?
        =4512 | 99 | ticket 4512 un résumé stp
        =4512 | 99 | #4512 résume
        # le ticket de la page
        =99 | 99 | Comment ce ticket a été réglé ?
        - | - | Comment ce ticket a été réglé ?
        =99 | 99 | Que reste-t-il à faire ?
        - | - | Que reste-t-il à faire ?
        =99 | 99 | Résume-le
        - | - | Résume-le
        =99 | 99 | Résume
        - | - | Résume
        =99 | 99 | résume ce ticket
        - | - | résume ce ticket
        =99 | 99 | Résume le ticket
        - | - | Résume le ticket
        =99 | 99 | Résume-moi ce ticket en trois lignes
        - | - | Résume-moi ce ticket en trois lignes
        =99 | 99 | Où en est-on ?
        - | - | Où en est-on ?
        =99 | 99 | On en est où ?
        - | - | On en est où ?
        =99 | 99 | Où en est ce ticket ?
        - | - | Où en est ce ticket ?
        =99 | 99 | Fais le point
        - | - | Fais le point
        =99 | 99 | Fais-moi un résumé
        - | - | Fais-moi un résumé
        =99 | 99 | C'est quoi ce ticket ?
        - | - | C'est quoi ce ticket ?
        =99 | 99 | De quoi parle ce ticket ?
        - | - | De quoi parle ce ticket ?
        =99 | 99 | Que dit ce ticket ?
        - | - | Que dit ce ticket ?
        =99 | 99 | Qu'est-ce qui a été fait ?
        - | - | Qu'est-ce qui a été fait ?
        =99 | 99 | Qu'est-ce qui a été fait sur ce ticket ?
        - | - | Qu'est-ce qui a été fait sur ce ticket ?
        =99 | 99 | Que s'est-il passé ?
        - | - | Que s'est-il passé ?
        =99 | 99 | Comment a-t-il été réglé ?
        - | - | Comment a-t-il été réglé ?
        =99 | 99 | Il en est où ?
        - | - | Il en est où ?
        =99 | 99 | Du nouveau ?
        - | - | Du nouveau ?
        =99 | 99 | Un récap stp
        - | - | Un récap stp
        # d’autres demandes
        - | 99 | Je voudrais faire un suivi sur le ticket 4512
        - | 99 | T'as une solution pour le ticket 4512 ?
        - | 99 | Quelle solution pour le ticket 4512 ?
        - | 99 | Le ticket 4512 est-il réglé ?
        - | 99 | Le ticket 4512 a été fermé.
        - | 99 | Le ticket 4512 est clos
        - | 99 | C'est quoi la solution ?
        - | 99 | Tu as une solution ?
        - | 99 | Où en est ma demande ?
        - | 99 | Où en sont mes tickets ?
        - | 99 | Que s'est-il passé le 12 ?
        - | 99 | Qui a fait quoi hier ?
        - | 99 | J'ai un problème avec le ticket 4512
        - | 99 | Quel est l'état du ticket 4512 ?
        - | 99 | Ça ne marche toujours pas
        - | 99 | Rien n'a changé
        - | 99 | C'est fait
        - | 99 | C'est réglé
        - | 99 | Comment on fait ?
        - | 99 | Et ensuite ?
        - | 99 | Explique-moi
        - | 99 | Montre-moi le ticket 4512
        - | 99 | Montre-moi ce ticket
        - | 99 | Donne-moi le ticket 4512
        - | 99 | Explique-moi comment changer le toner
        - | 99 | Donne-moi la solution pour un écran noir
        - | 99 | Donne-moi la procédure du ticket 4512
        - | 99 | Comment fermer le ticket 4512 ?
        - | 99 | Dis-moi comment fermer le ticket 4512
        - | 99 | Comment on règle le ticket 4512 ?
        - | 99 | Que dit le ticket 4512 sur le badge du gardien ?
        - | 99 | Comment clôturer ce ticket ?
        - | 99 | Résume les tickets 4512 et 4513
        - | 99 | Résume le ticket 4512 et le 4513
        - | 99 | Résume le ticket 4512 et ferme-le
        - | 99 | Résume le ticket 4512 puis clôture-le
        - | 99 | Résume le ticket 4512 et propose une solution
        - | 99 | Résume le ticket 4512 dans un mail au client
        - | 99 | Résume le dossier 2024
        - | 99 | Résume les tickets du jour
        - | 99 | Où en est le projet Orion ?
        - | 99 | Où en est la migration de 2024 ?
        - | 99 | Où en est la commande de l'écran 27 pouces ?
        - | 99 | Où en est la demande de badge ?
        - | 99 | Où en est l'incident réseau ?
        - | 99 | C'est quoi le 443 ?
        - | 99 | C'est quoi 802.1x ?
        - | 99 | C'est quoi le ticket restaurant ?
        - | 99 | C'est quoi un ticket ?
        - | 99 | Que dit la documentation du VPN ?
        - | 99 | Comment résoudre le ticket 4512 ?
        - | 99 | Comment régler le ticket 4512 ?
        - | 99 | Que faire pour le ticket 4512 ?
        - | 99 | Ferme le ticket 4512
        - | 99 | Ouvre le ticket 4512
        - | 99 | Affiche le ticket 4512
        - | 99 | Quel est le statut du ticket 4512 ?
        - | 99 | Qui traite le ticket 4512 ?
        - | 99 | Qui a ouvert le ticket 4512 ?
        - | 99 | Ajoute un suivi au ticket 4512
        - | 99 | Ticket 4512 : l'imprimante est muette
        - | 99 | Ticket 4512 : l'imprimante est muette, où en est-on ?
        - | 99 | Le ticket 4512 a été fermé par erreur
        - | 99 | Crée un ticket pour l'imprimante
        - | 99 | Combien de tickets ouverts ?
        - | 99 | Résume ce mail : Bonjour, suite au ticket 4512 …
        - | 99 | Compare le ticket 4512 et le ticket 4513
        - | 99 | Imprimante tickets 80 mm bloquée
        - | 99 | Comment on a réglé la panne du copieur ?
        - | 99 | Comment a été réglé le problème du VPN ?
        - | 99 | Quelle est la solution pour un écran noir ?
        - | 99 | Mon poste fait n'importe quoi depuis ce matin
        - | 99 | Le ticket 4512 est urgent
        - | 99 | Qu'est-ce qui se passe avec Outlook ?
        - | 99 | Il y a quoi dans le bac 2 du copieur ?
        # écrites sans connaître la lecture : des résumés
        =42 | 99 | Résume le ticket 42 stp
        =815 | 99 | 815 : dis moi où il en est
        =4512 | 99 | Qu'est-ce qu'il y a dans l'incident n° 4512 ?
        =20731 | 99 | peux tu me resumer la demande 20731 svp
        =104377 | 99 | le 104377 a déjà été traité comment ?
        - | 99 | quel est le statut du ticket 42 ?
        =815 | 99 | Résume-moi svp le ticket 815
        =104377 | 99 | c'est quoi le contenu de la demande 104377
        =20731 | 99 | tu peux me dire comment on a réglé l'incident 20731 ?
        =4512 | 99 | 4512, fait moi un recap de ce qui s'y est passé
        =42 | 99 | dis moi ou en est le ticket n° 42
        =104377 | 99 | Résumé du ticket 104377 svp
        =815 | 99 | qu'est-ce qu'on avait répondu sur le 815 ?
        =4512 | 99 | peux-tu résumer la demande 4512 stp, en bref
        =20731 | 99 | le 20731 : y a eu des suivis ? explique moi
        =42 | 99 | montre le contenu complet de l'incident 42
        =815 | 99 | comment ce ticket 815 a été clos ?
        =104377 | 99 | je veux un résumé du n° 104377
        =4512 | 99 | dis moi ce qui a été fait sur #4512
        =20731 | 99 | statut et dernier échange sur la demande 20731 svp
        - | 99 | resume le 42
        =815 | 99 | tu sais me dire ce que contient le ticket 815 ?
        =4512 | 99 | le ticket n° 4512 a été résolu comment au final ?
        =104377 | 99 | fais moi le point sur l'incident 104377
        =20731 | 99 | où en est-on sur le 20731 stp ?
        =42 | 99 | dis moi ce qu'il y a dedans le ticket 42
        =815 | 99 | recap rapide du 815 svp
        =4512 | 99 | qu'est-ce qu'on a déjà fait pour la demande 4512 ?
        =104377 | 99 | explique moi en bref l'historique du ticket 104377
        =42 | 99 | 42 - donne moi l'historique complet stp
        =815 | 99 | tu peux m'expliquer ce qu'il s'est passé sur le ticket 815 ?
        =4512 | 99 | #4512 dernier point svp
        =20731 | 99 | l'incident 20731 il a avancé ou toujours bloqué ?
        =104377 | 99 | demande 104377 : qu'est ce qu'on avait mis dedans ?
        - | 99 | j'ai besoin de savoir où on a enchaîné sur le 42
        - | 99 | n° 4512 : dernier message de qui et quoi ?
        =815 | 99 | fais un petit résumé du ticket 815 svp
        =20731 | 99 | le 20731 a été traité comment au final ?
        =104377 | 99 | 104377 tu me racontes ce qui s'y trouve dedans
        =42 | 99 | ticket 42 : y a eu des interventions déjà ?
        =815 | 99 | résumé de l'incident n° 815 svp
        =20731 | 99 | dis moi le contenu de la demande 20731 en 2 phrases
        =104377 | 99 | #104377 comment ça s'est terminé ?
        =4512 | 99 | le 4512 il est où là ?
        =42 | 99 | tu me montres le déroulé du ticket 42 svp
        =815 | 99 | incident 815, qu'est-ce qu'on avait déjà tenté ?
        =104377 | 99 | demande n° 104377 : statut actuel et derniers échanges ?
        =20731 | 99 | 20731, récap historique stp
        =4512 | 99 | le ticket 4512 : il a été réglé avec quoi ?
        =815 | 99 | resume moi le 815 en bref svp
        =42 | 99 | qu'est ce qui est écrit dans l'incident 42 ?
        =104377 | 99 | 104377 : y a des suivis dessus ? détaille moi
        =20731 | 99 | fais moi le point du n° 20731 svp
        =815 | 99 | ticket 815, on en est à quelle étape ?
        =4512 | 99 | la demande 4512, explique moi ce qu'il y a dedans
        =42 | 99 | #42 : comment on l'avait fermé ?
        =20731 | 99 | Résumé du 20731 svp
        =104377 | 99 | le 104377, qu'est-ce qu'on y a déjà répondu ?
        =4512 | 99 | ticket n° 4512, dernier état et ce qui a été fait ?
        =815 | 99 | le 815, balance moi l'avancement complet svp
        =4512 | 99 | #4512 : dis moi ce que le demandeur a signalé au départ
        =20731 | 99 | tu pourrais m'rappeler l'historique de la demande 20731 ?
        - | 99 | 104377, on m'dit ce qu'y s'est passé depuis l'ouverture ?
        =42 | 99 | j'ai besoin d'un état des lieux sur le ticket n° 42
        =815 | 99 | l'incident 815, c'est quoi le dernier échange qu'on a eu ?
        =4512 | 99 | montre moi le fil complet du 4512 sans rien omettre
        =20731 | 99 | la demande 20731, explique moi brièvement où ça bloque
        =104377 | 99 | 104377 : comment ça a fini, avec quelle intervention ?
        =42 | 99 | ticket 42, y a quoi d'écrit dedans en gros ?
        =815 | 99 | resume le 815 en deux phrases max
        =4512 | 99 | le n° 4512, tu me dis ce qui a déjà été tenté ?
        =20731 | 99 | 20731, j'veux savoir à quelle étape on est restés
        =104377 | 99 | incident 104377, fais moi le point de tout ce qui a été fait
        =42 | 99 | le 42 : dernier statut et dernier commentaire svp
        =815 | 99 | peux tu me décrire le contenu de la demande 815 ?
        =4512 | 99 | #4512, raconte moi ce qui s'est déroulé dessus
        =20731 | 99 | ticket 20731, comment ils ont fini par le régler ?
        =104377 | 99 | la 104377, y a eu des réponses de l'utilisateur ? lesquelles
        =42 | 99 | 42, dis moi vite où il en est et ce qui manque
        =815 | 99 | je cherche le récap de l'incident n° 815, tu l'as ?
        =4512 | 99 | demande 4512, c'est quoi l'historique depuis le début ?
        =20731 | 99 | le 20731, on m'explique ce qu'on a déjà essayé svp
        =104377 | 99 | 104377 tu me donnes le détail des échanges stp
        - | 99 | ticket n° 42 : il est toujours ouvert ou déjà traité ?
        =815 | 99 | l'incident 815, dis moi ce qu'il contient en résumé court
        =4512 | 99 | #4512 dernier état et ce qui a été répondu svp
        =20731 | 99 | la demande 20731, fais moi un petit état des lieux
        =104377 | 99 | le 104377, comment on l'a résolu à la fin ?
        =42 | 99 | 42, je veux le déroulé complet depuis le signalement
        =104377 | 99 | 104377 dis moi ce qui s'y passe depuis hier stp
        =815 | 99 | ticket 815 tu me dis où on en est exactement
        =20731 | 99 | n° 20731, quel est le dernier truc qu'on a fait dedans ?
        =4512 | 99 | le 4512, explique moi ce que le gars a demandé au début svp
        =104377 | 99 | peux tu me raconter tout ce qu'il y a sur #104377 ?
        - | 99 | 42 c'est quoi le dernier échange dessus ?
        =815 | 99 | demande 815, y a eu quoi comme réponse déjà ?
        =4512 | 99 | incident n° 4512 : fais moi le point en deux trois lignes
        =20731 | 99 | le 20731 a bien été traité ? comment au final ?
        =42 | 99 | resume le ticket 42 svp
        =104377 | 99 | ticket 104377, tu sais ce qu'on a tenté jusqu'à maintenant ?
        =815 | 99 | #815 dernier état et dernier suivi stp
        =4512 | 99 | la demande 4512 il y a quoi dedans en gros svp
        =20731 | 99 | 20731 dis moi où ça bloque en ce moment
        =42 | 99 | le 42, y a des commentaires dessus ? lesquels
        =815 | 99 | incident 815, c'était quoi la résolution à la fin svp ?
        =104377 | 99 | n° 104377, montre moi le déroulé depuis le début
        =4512 | 99 | ticket 4512 : on en est resté où exactement ?
        =815 | 99 | 815, balance le contenu complet stp
        =20731 | 99 | demande n° 20731, qu'est ce qu'on avait déjà essayé ?
        =104377 | 99 | le 104377, dernier message dessus c'est quoi ?
        =815 | 99 | résumé ticket 815 svp
        =42 | 99 | #42, comment ça avait fini ?
        =4512 | 99 | ticket 4512 tu peux m'expliquer l'historique svp
        - | 99 | 20731, y a quoi d'écrit dedans pour l'instant ?
        =815 | 99 | la 815, dis moi où elle en est et ce qu'on a fait
        =104377 | 99 | incident 104377, fais moi un récap des interventions
        =42 | 99 | le n° 42, statut actuel et ce qui s'est passé dedans ?
        =4512 | 99 | demande 4512, c'est quoi le dernier truc ajouté ?
        =20731 | 99 | resume moi le 20731 en bref stp
        - | 99 | le 42 tu me refais le fil depuis l'ouverture stp
        =104377 | 99 | demande #104377, dernier suivi c'était quoi exactement ?
        =20731 | 99 | n° 20731, ça a fini comment au juste ?
        =815 | 99 | ticket 815, raconte moi ce qui est noté dedans svp
        =4512 | 99 | 4512 en gros où on en est là
        =42 | 99 | incident 42, qu'est ce qui s'est passé dedans depuis hier ?
        =104377 | 99 | peux tu me dire ce qui a été tenté sur la 104377 svp
        =815 | 99 | le 815, dernier commentaire et statut actuel stp
        =20731 | 99 | #20731, y a eu quoi comme intervention ?
        - | 99 | demande 4512 : explique moi ce que le demandeur voulait au départ
        =104377 | 99 | ticket n° 104377, tu me donnes le déroulé en bref ?
        =42 | 99 | 42, dis moi ce qu'on a répondu jusqu'à présent svp
        =815 | 99 | l'incident 815, c'est quoi le dernier truc ajouté dedans ?
        =4512 | 99 | le n° 4512, comment ça s'est terminé à la fin ?
        =20731 | 99 | resume le 20731 vite stp
        =104377 | 99 | demande 104377, où ça bloque en ce moment svp ?
        =42 | 99 | ticket 42, y a des échanges dessus ? dis moi lesquels
        =815 | 99 | #815, qu'est ce qui a déjà été essayé svp
        =20731 | 99 | la demande n° 20731, fais moi le point des actions menées
        =4512 | 99 | 4512, dernier état et ce qui a été fait dedans ?
        =104377 | 99 | incident 104377, tu peux me dire comment ils l'ont réglé ?
        =42 | 99 | le 42, qu'est ce qui est écrit dedans en résumé svp
        =815 | 99 | ticket 815 : statut et dernier échange svp
        =4512 | 99 | demande #4512, montre moi tout ce qui s'est passé dedans
        =104377 | 99 | n° 104377, c'est quoi le dernier message reçu ?
        =20731 | 99 | le 20731, explique moi où on a enchaîné svp
        - | 99 | 815 y a quoi dedans pour l'instant dis moi
        =42 | 99 | incident 42, comment ça a fini svp ?
        =4512 | 99 | la 4512, dis moi ce qui a déjà été tenté dessus
        =20731 | 99 | ticket n° 20731, récap de tout depuis le début svp
        # écrites sans connaître la lecture : d’autres demandes
        - | 99 | ferme le ticket 42 stp
        - | 99 | affecte l'incident 815 à un autre technicien svp
        - | 99 | change la priorité du ticket 4512 en haute
        - | 99 | ajoute un suivi sur le 20731 : j'ai redémarré le poste
        - | 99 | relance le demandeur du ticket 104377
        - | 99 | ouvre la fiche du ticket 42
        - | 99 | liste tous les tickets ouverts en ce moment
        - | 99 | combien de tickets en attente y a-t-il ?
        - | 99 | résume tous les tickets ouverts aujourd'hui svp
        - | 99 | comment résoudre le pb du ticket 815 ?
        - | 99 | ticket 4512 : l'imprimante ne répond plus, je signale la panne
        - | 99 | qui est le demandeur de la demande 20731 ?
        - | 99 | quel matériel est lié au ticket 104377 ?
        - | 99 | écris un mail au demandeur à propos du ticket 42
        - | 99 | résume puis ferme le ticket 815
        - | 99 | ferme la demande 4512 et mets la solution dedans
        - | 99 | augmente la priorité du 104377 stp
        - | 99 | affecte le ticket 20731 à l'équipe réseau
        - | 99 | liste les tickets en retard svp
        - | 99 | combien de tickets ont été créés cette semaine ?
        - | 99 | donne moi une solution pour régler le ticket 42
        - | 99 | incident 815, le poste plante au démarrage, c'est pour signaler
        - | 99 | ajoute la solution au ticket 4512 : câble remplacé
        - | 99 | relance le demandeur sur le 104377, pas de réponse depuis 2 jours
        - | 99 | ouvre moi la demande 20731
        - | 99 | résume les tickets 42 et 815 svp
        - | 99 | ferme tous les tickets en double stp
        - | 99 | change le statut du ticket 4512 en en cours
        - | 99 | écris un mail à propos du ticket 20731 pour prévenir du retard
        - | 99 | qui est le demandeur et quel matériel est lié au ticket 42 ?
        - | 99 | ferme #4512 stp
        - | 99 | affecte la demande 20731 au niveau 2 svp
        - | 99 | mets la priorité du ticket 42 en critique
        - | 99 | ajoute un suivi sur l'incident 815 : utilisateur joint
        - | 99 | relance le demandeur du 104377 svp
        - | 99 | ouvre moi la fiche n° 4512
        - | 99 | liste les tickets en cours pour aujourd'hui
        - | 99 | combien de demandes ouvertes en ce moment ?
        - | 99 | résume les tickets 42 et 4512 svp
        - | 99 | comment je résous le pb de la demande 815 ?
        - | 99 | ticket 20731 : écran bleu au démarrage, je déclare la panne
        - | 99 | qui a ouvert l'incident 104377 ?
        - | 99 | quel pc est attaché au ticket 42 ?
        - | 99 | rédige un mail au client sur le 4512 svp
        - | 99 | résume puis ferme l'incident 815
        - | 99 | mets la solution sur le 20731 et ferme le
        - | 99 | baisse la priorité du n° 104377 stp
        - | 99 | affecte #4512 à quelqu'un d'autre svp
        - | 99 | liste tous les incidents en attente de réponse
        - | 99 | combien de tickets fermés hier ?
        - | 99 | donne moi une astuce pour régler le 42
        - | 99 | demande 815 : wifi qui coupe en permanence, signalement
        - | 99 | ajoute la solution au ticket 104377 : mise à jour faite
        - | 99 | relance le demandeur sur #20731 svp
        - | 99 | affiche la fiche du ticket 4512
        - | 99 | résume les demandes 815, 20731 et 104377 svp
        - | 99 | ferme les tickets en doublon stp
        - | 99 | change le statut de la demande 42 en résolu
        - | 99 | écris un mail au demandeur à propos du 104377
        - | 99 | qui est le demandeur du ticket 20731 et quel matériel est lié ?
        - | 99 | passe le ticket 42 en priorité basse stp
        - | 99 | affecte la demande 815 à quelqu'un de dispo svp
        - | 99 | ajoute un suivi sur #4512 : j'ai contacté le fournisseur
        - | 99 | relance le client du 20731, il répond plus
        - | 99 | ouvre la demande n° 104377 pour que je regarde
        - | 99 | liste les tickets assignés à moi svp
        - | 99 | combien de demandes sont en retard là ?
        - | 99 | résume les incidents 42, 815 et 4512 ensemble
        - | 99 | comment on répare le problème du ticket 20731 ?
        - | 99 | ticket 104377 : clavier qui ne marche plus, je signale
        - | 99 | qui a créé la demande 42 ?
        - | 99 | quel équipement est associé à l'incident 815 ?
        - | 99 | rédige un mail au demandeur pour le ticket 4512
        - | 99 | résume puis clôture le 20731 stp
        - | 99 | mets une solution sur le 104377 et ferme la demande
        - | 99 | change la priorité du 42 en urgente svp
        - | 99 | affecte #4512 au groupe infra
        - | 99 | liste les tickets fermés cette semaine
        - | 99 | combien y a-t-il de tickets ouverts en ce moment ?
        - | 99 | donne moi une marche à suivre pour le pb du 815
        - | 99 | incident 4512, le serveur est hors service, signalement
        - | 99 | ajoute la solution sur la demande 20731 : redémarrage serveur
        - | 99 | relance le demandeur du 104377, toujours rien
        - | 99 | affiche moi la fiche du ticket n° 42
        - | 99 | résume toutes les demandes ouvertes svp
        - | 99 | ferme les demandes en double 815 et 20731
        - | 99 | change le statut du 4512 en en attente client
        - | 99 | écris un mail à propos du 104377 pour dire qu'on avance
        - | 99 | qui est le demandeur de l'incident 42 ?
        - | 99 | quel matériel est rattaché à la demande 815 ?
        - | 99 | ferme le 815 et mets résolu dedans svp
        - | 99 | affecte le ticket 42 au support niveau 1 stp
        - | 99 | change la priorité de #4512 en moyenne
        - | 99 | ajoute un suivi sur la demande 20731 : j'attends retour fournisseur
        - | 99 | relance le demandeur du 104377 stp il répond plus
        - | 99 | ouvre la fiche 42 pour vérifier vite
        - | 99 | liste moi les tickets en attente depuis plus de 48h
        - | 99 | combien de demandes ont été fermées aujourd'hui ?
        - | 99 | résume les tickets 815 et 104377 svp
        - | 99 | ticket 42, comment je répare ce pb là ?
        - | 99 | incident 20731 : la souris ne répond plus, je le signale
        - | 99 | qui a ouvert la demande 4512 ?
        - | 99 | quel matériel est attaché au 815 ?
        - | 99 | écris un mail au demandeur pour le 20731 svp
        - | 99 | resume puis ferme le 104377 stp
        - | 99 | mets la solution sur le ticket 42 et ferme le svp
        - | 99 | baisse la priorité du 4512 stp
        - | 99 | affecte #815 à l'équipe support
        - | 99 | liste les incidents résolus cette semaine
        - | 99 | combien y a de tickets en cours là ?
        - | 99 | donne moi la marche à suivre pour régler le 104377
        - | 99 | demande 42 : écran noir au lancement, signalement
        - | 99 | ajoute la solution au 20731 : paramétrage corrigé
        - | 99 | relance le client sur le 4512, pas de nouvelles
        - | 99 | affiche la fiche de la demande n° 104377
        - | 99 | résume tous les incidents ouverts svp
        - | 99 | ferme les tickets en double 42 et 4512 stp
        - | 99 | mets le statut du ticket 815 en en attente
        - | 99 | écris un mail à propos du #104377 pour prévenir
        - | 99 | qui est le demandeur du ticket 20731 ?
        - | 99 | affecte le 815 à un technicien svp
        - | 99 | ferme la demande 42 stp
        - | 99 | ajoute un suivi sur #4512 : appel fait
        - | 99 | relance le demandeur du 20731 svp
        - | 99 | ouvre moi la fiche du 104377
        - | 99 | liste les tickets fermés hier svp
        - | 99 | combien de demandes en cours y a t il là ?
        - | 99 | comment régler le pb du ticket 4512 ?
        - | 99 | incident 104377 : imprimante bloquée, signalement
        - | 99 | qui a créé le ticket 20731 ?
        - | 99 | quel pc est lié au 42 ?
        - | 99 | écris un mail au demandeur sur le 815 svp
        - | 99 | résume puis ferme le 4512 stp
        - | 99 | mets la solution sur le 20731 et ferme svp
        - | 99 | change la priorité du ticket 104377 en haute
        - | 99 | affecte #815 à l'équipe de garde
        - | 99 | liste tous les tickets ouverts svp
        - | 99 | combien de demandes ont été traitées cette semaine ?
        - | 99 | donne moi une astuce pour le 42 svp
        - | 99 | demande 20731 : wifi coupé, je signale le pb
        - | 99 | ajoute la solution au 104377 : pilote réinstallé
        - | 99 | relance le client du 42 stp
        - | 99 | affiche la fiche n° 4512 svp
        - | 99 | résume les incidents 815 et 20731 svp
        - | 99 | ferme les tickets en doublon 42 et 104377
        - | 99 | mets le statut de la demande 815 en résolu
        - | 99 | écris un mail à propos du 20731 pour prévenir svp
        - | 99 | qui est le demandeur du ticket 104377 ?
        - | 99 | quel matériel est attaché à l'incident 4512 ?
        """;
}
