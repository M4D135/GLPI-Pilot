using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

internal static partial class RelaisDraftReview
{
    /// <summary>The remedies already told for an incident. After « ça n'a pas suffi », « redémarrage du spouleur sur le poste » of another ticket gives
    /// nothing to who was told « redémarrez le spouleur d'impression ». A remedy is held when each of its gestures was told of the same object. One
    /// more step, one more object or another value makes it another remedy, and in doubt it is told again rather than left out.</summary>
    internal sealed class Remedies
    {
        private sealed record Thing(string Head, HashSet<string> Rest);
        private readonly HashSet<string> _asked, _words;
        private readonly List<(int Family, Thing Thing)> _told = [];

        internal Remedies(string question, IEnumerable<string>? told = null)
        {
            _asked = Carried(question);
            _words = [.. _asked];
            foreach (var text in told ?? []) Add(text);
        }

        private Remedies(Remedies other)
        {
            _asked = other._asked;
            _words = [.. other._words];
            _told.AddRange(other._told);
        }

        internal Remedies Copy() => new(this);

        /// <summary>Adds a remedy that brings something, or false.</summary>
        internal bool Adds(string remedy)
        {
            if (Holds(remedy)) return false;
            Add(remedy);
            return true;
        }

        internal void Add(string text)
        {
            _words.UnionWith(Carried(text));
            foreach (var gesture in Done(text)) _told.AddRange(Things(gesture).Select(thing => (gesture.Family, thing)));
        }

        internal bool Holds(string remedy)
        {
            var done = Done(remedy);
            if (done.Count == 0) return Repeated(remedy);
            // « Suppression » may mean two families: one of them is enough, with everything that it is applied to.
            return _told.Count > 0 && !More(remedy) && done.GroupBy(g => g.At).All(word => word.Any(gesture => Things(gesture)
                .All(thing => _told.Any(t => t.Family == gesture.Family && Same(t.Thing, thing)))));
        }

        // « Softphone autorisé dans le pare-feu », once « autorisation du softphone dans le pare-feu du poste » was told: no family knows this gesture.
        // It is the same when each of its words was told, with at least two that the person did not give.
        private bool Repeated(string remedy)
        {
            var words = Split.Split(Full(Blame.Replace(remedy, "\n"))).SelectMany(sentence => Clause.Split(sentence)).Select(part => DashboardService.Normalize(part))
                .Where(part => !Result.IsMatch(part) && !Looked.IsMatch(part)).SelectMany(part => Told(part)).Where(w => !Common.Contains(w) && !Plain.Contains(w)).ToHashSet(StringComparer.Ordinal);
            return words.Count(w => !_asked.Contains(w)) >= 2 && words.All(Known);
        }

        private bool Known(string word) => _words.Contains(word) || word.Length > 5 && word.All(char.IsLetter)
            && word[..Math.Max(5, (word.Length * 3 + 4) / 5)] is var stem && _words.Any(w => w.StartsWith(stem, StringComparison.Ordinal));

        // What was found to be wrong is no gesture, unless the whole repair is told after it.
        private static List<Gesture> Done(string text)
        {
            var done = Gestures(Blame.Replace(text, "\n"), said: false).Where(g => !g.Refused).ToList();
            return done.Count > 0 ? done : Gestures(text, said: false).Where(g => !g.Refused).ToList();
        }

        // « Passez en TCP 443 », « puis fermeture de la session »: what no family knows is still something to do.
        private bool More(string remedy) => Split.Split(Full(Blame.Replace(remedy, "\n"))).SelectMany(sentence => Clause.Split(sentence))
            .Select(part => DashboardService.Normalize(part)).SelectMany(part => Then.Split(part).Select((step, i) => (Step: step.Trim(), Next: i > 0)))
            .Any(part => part.Step.Length > 0 && !Result.IsMatch(part.Step) && !Looked.IsMatch(part.Step) && !Families.Any(f => f.Held.IsMatch(part.Step))
                && Told(part.Step).Count(w => !_words.Contains(w) && !Common.Contains(w) && !Plain.Contains(w))
                    >= (Step.IsMatch(part.Step) && !Referral.IsMatch(part.Step) ? 1 : part.Next ? 2 : 3));

        // « Redémarrage du spouleur », « relancer le spouleur »: the object follows. « Spouleur relancé », « MTU fixée à 1350 »: it comes before, and
        // the value after. « Nouveau mot de passe » holds its own. « Du cache et des cookies du navigateur » are two objects.
        private List<Thing> Things(Gesture gesture)
        {
            var after = Until.Split(Linking.Replace(gesture.After, ""))[0];
            var things = Taking.IsMatch(after) ? Named(after) : [];
            if (things.Count > 0) return things;
            things = Named(gesture.Before);
            if (things.Count == 0) things = Named(gesture.Word);
            foreach (var thing in things) thing.Rest.UnionWith(Told(after).Where(w => w.Any(char.IsAsciiDigit) && !Passing(w) && !_asked.Contains(w)));
            return things.Count > 0 ? things : [new("", [])];
        }

        private List<Thing> Named(string text)
        {
            var things = new List<Thing>();
            foreach (var part in Joined.Split(text))
            {
                var words = Told(part);
                var head = words.FirstOrDefault(w => w.Any(char.IsLetter) && !Plain.Contains(w)) ?? (words.Any(Machine.Contains) ? Machine.First() : "");
                if (head.Length > 0)
                    things.Add(new(head, words.Where(w => w != head && !Plain.Contains(w) && !Common.Contains(w) && !_asked.Contains(w) && !Passing(w)).ToHashSet(StringComparer.Ordinal)));
            }
            return things;
        }

        // « Le 12/03 à 14 h »: the day says nothing of what was done, « port 443 » does.
        private static bool Passing(string word) => word.All(char.IsAsciiDigit) && (word.Length < 3 || word.Length == 4 && word[0] is '1' or '2' && word[1] is '9' or '0');

        // « Câble » and « câble de l'imprimante sur la prise murale » are one, « câble vidéo » and « câble réseau » two, « profil local » and « profil
        // de messagerie » two: the word alone names no profile.
        private static bool Same(Thing told, Thing thing) => told.Head == thing.Head
            && (!Kinds.Contains(thing.Head) || told.Rest.Count > 0 == thing.Rest.Count > 0)
            && (told.Rest.IsSubsetOf(thing.Rest) || thing.Rest.IsSubsetOf(told.Rest));

        internal static readonly Regex Blame = new(@"(?:^|(?<=[.;!?\n]))[ \t]*(?:causes?|origine|diagnostic|constat)(?:[ \t]+\w+){0,2}[ \t]*:[^.;!?\n]*(?:[.;!?\n]|$)", Options | RegexOptions.IgnoreCase);
        private static readonly Regex Then = new(@"\b(?:puis|ensuite|enfin)\b", Options);
        private static readonly Regex Looked = new(@"\b(?:test|essa[iy]|verif|control|valid)\w*", Options);
        private static readonly Regex Joined = new(@"\b(?:et|ou|ainsi que) (?=(?:de|du|des|d|le|la|les|l|un|une|votre|vos|son|sa|ses|leurs?) )", Options);
        private static readonly Regex Taking = new(@"^ (?:(?!(?:sur|dans|par|avec|en|a|au|aux|depuis|pour|et|sans|via|chez|vers|selon) )\w+ ){0,2}?(?:de|du|des|d|le|la|les|l|un|une|votre|vos|son|sa|ses|leurs?|ce|cet|cette|ces|tous|toutes)\b", Options);
        // The words that only qualify an object, the machine of the person, and the kinds that a name has to complete.
        private static readonly HashSet<string> Machine = Words("poste ordinateur pc portable machine");
        private static readonly HashSet<string> Kinds = Words("fichier fichiers carte cartes client service services réseau bloc cartouche programme programmes paramètre paramètres serveur profil profils compte comptes pilote pilotes groupe");
        private static readonly HashSet<string> Plain = Qualifying.Where(w => !Kinds.Contains(w)).Concat(Words("vigueur enregistré enregistrée local locale")).ToHashSet(StringComparer.Ordinal);
    }
}
