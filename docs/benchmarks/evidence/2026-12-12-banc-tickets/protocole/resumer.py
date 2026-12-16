"""N'exporte que des mesures agrégées. Les réponses et identifiants restent sur place."""
from collections import Counter
import json
import math
from pathlib import Path
import statistics
import sys

bench = Path(sys.argv[1])
def load(name):
    return json.loads((bench/name).read_text())
rows = load('sorties.privees.json')
cases = load('questions.privees.json')
population = load('population.json')
assert len({r['id'] for r in cases}) == len(cases) == population['eligibility']
assert len({(r['id'],r['mode']) for r in rows}) == len(rows) == sum(1+bool(q['variant']) for q in cases)
assert all(0 <= r['rank'] <= 10 for r in rows)
def metrics(rows):
    if not rows:
        return {'n':0}
    queries = {r['query']:r['ms'] for r in rows}
    times = sorted(queries.values())
    return dict(n=len(rows), distinctQueries=len(queries), hit1=sum(r['rank']==1 for r in rows),
        hit5=sum(0 < r['rank'] <= 5 for r in rows), hit10=sum(r['rank']>0 for r in rows),
        mrr10=round(statistics.mean(1/r['rank'] if r['rank'] else 0 for r in rows),4),
        latencyMsMedian=round(statistics.median(times),2),latencyMsP95=round(times[math.ceil(0.95*len(times))-1],2))

eligible_for_pair = {r['id'] for r in cases if r['variant']}
all_rows = {mode: [r for r in rows if r['mode']==mode] for mode in ('litteral','substitution')}
groups = {'attributs_litteraux':metrics(all_rows['litteral']),
    'cas_apparies_litteraux':metrics([r for r in all_rows['litteral'] if r['id'] in eligible_for_pair]),
    'cas_apparies_un_terme_remplace':metrics(all_rows['substitution'])}
for status in range(2,7):
    groups['statut_'+str(status)] = metrics([r for r in all_rows['litteral'] if r['status']==status])
out=dict(revision=sys.argv[2], population=population, metrics=groups, warnings=['Les requêtes littérales ont été construites à partir de la description cible.', 'La présence du ticket connu est jugée ; les autres résultats peuvent également convenir.', 'Seuls les dix premiers rangs sont observés.'])
(bench/'banc-recherche.json').write_text(json.dumps(out,ensure_ascii=False,indent=2)+'\n')
