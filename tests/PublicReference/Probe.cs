using GlpiPilot.Core;
using System.Text.Json;

string? Browser(string q){
    if(q!=q.Trim())return null;
    try{return RelaisPublicWeb.BrowserUrl(q);}catch(InvalidDataException){return null;}
}
var queries=new[]{
    "VPN Windows 11","Microsoft Teams écran partagé","imprimante Wi-Fi","installer un pilote USB","Dépannage d'une imprimante","A+B & C","Mise à jour de Windows","Écran noir après veille","Excel : filtre par date","Linux — aide","réseau sans fil","Office 365","Imprimante (USB)","100% en ligne","Windows 11?","GLPI agent",
    ""," "," aide","aide ","aide\nDNS","aide\tDNS","intranet","localhost","https://site.example/","site.example","utilisateur@example.invalid","incident #42","ticket 123","demande n° 123","GLPI-2026","pc-73","matricule 900","nom: Exemple","192.0.2.1","12 rue Fictive","Mme Exemple","texte%20exemple","＃１２３",new string('x',301)
};
var links=new[]{"https://learn.microsoft.com/fr-fr/windows/","https://learn.microsoft.com/en-us/windows/guide?q=usb#setup","https://fr.wikipedia.org/wiki/Imprimante","https://fr.wikipedia.org/wiki/%C3%89cran","https://fr.wikipedia.org/wiki/","https://fr.wikipedia.org/wiki/USB?q=1","https://fr.wikipedia.org/wiki/USB#x","http://fr.wikipedia.org/wiki/USB","https://fr.wikipedia.org.evil.example/wiki/A","https://learn.microsoft.com:9999/fr-fr/","https://learn.microsoft.com/de-de/windows/","https://learn.microsoft.com/","https://learn.microsoft.com/fr-fr/../externe","https://site.example/guide","https://www.bing.com/search?q=VPN%20Windows%2011","https://www.bing.com/search?q=VPN+Windows","https://www.bing.com/search?q=incident%20%2342"};
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{
    queries=queries.Select(question=>new{question,url=Browser(question)}),
    links=links.Select(url=>new{url,allowed=RelaisPublicWeb.Allowed(url)})
}));
