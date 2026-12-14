# Mission 09 — RelaisVectorIndex

Commit relu : `8404b4e179a5ea159b1e4f886d9e13272300a006`.

## PROBABLE — Une erreur d’annulation bloque durablement la reprise

- Emplacement : `src/GlpiPilot/Core/RelaisVectorIndex.cs:46-49`.
- Entrée : poser une question pendant l’envoi d’un lot BGE, avec un échec de `Process.Kill(true)` levant `AggregateException` ; le callback est enregistré dans `src/GlpiPilot/Core/RelaisLlamaWorker.cs:158`, et cette exception échappe au filtre des lignes 357-358.
- Chemin : `_pauses++` → `work.Cancel()` → exception du callback → sortie avant `return new Held(this)` ; aucun objet n’est remis à l’appelant pour décrémenter le compteur.
- Effet : `_pauses` reste positif ; le `finally` de `RunAsync` ne relance rien (ligne 89), et tous les `Wake()` suivants sont refusés (ligne 34). L’index reste incomplet tant que cet objet est utilisé.
- Correctif minimal : créer le `Held` avant `Cancel()` et le libérer dans un `catch` avant de relancer l’exception, pour équilibrer `_pauses` et préserver le réveil éventuel.
- Validation : harnais .NET 10 compilant la classe originale, stockage et fournisseur simulés ; callback fautif → `Pause()` lève, aucun bail retourné, `Paused=true`, `Working=false`, `Wake()` sans effet. Le refus système d’arrêt de BGE n’a pas été reproduit sous Windows, d’où PROBABLE.
- Références : exceptions documentées de [Cancel()](https://learn.microsoft.com/en-us/dotnet/api/system.threading.cancellationtokensource.cancel?view=net-10.0) et [Kill(true)](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.kill?view=net-10.0).
