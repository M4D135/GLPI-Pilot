from pathlib import Path
import json
import sys
a,b=map(Path,sys.argv[1:3])
read=lambda d, name: json.loads((d/name).read_text())
assert (a/'questions.privees.json').read_bytes()==(b/'questions.privees.json').read_bytes()
old={(r['id'],r['mode']):r for r in read(a,'sorties.privees.json')}
new={(r['id'],r['mode']):r for r in read(b,'sorties.privees.json')}
assert new.keys()==old.keys()
moves={}
for mode in ('litteral','substitution'):
    by_mode=[key for key in old if key[1]==mode]
    moves[mode]={}
    for cutoff in (1,5,10):
        hit=lambda row:0<row['rank']<=cutoff
        gains=sum(hit(new[key]) and not hit(old[key]) for key in by_mode)
        losses=sum(hit(old[key]) and not hit(new[key]) for key in by_mode)
        moves[mode][str(cutoff)]=dict(gains=gains,pertes=losses)
    assert all(new[k]['total']==old[k]['total'] for k in by_mode)
out=dict(avant=read(a,'banc-recherche.json'),apres=read(b,'banc-recherche.json'),changements=moves,totauxDesResultatsIdentiques=True)
(b/'comparaison.json').write_text(json.dumps(out,ensure_ascii=False,indent=2)+'\n')
