import {el,form,formatNumber,formatDate} from './ui.js';

const comparisons=[{value:'gt',label:'Supérieur à'},{value:'gte',label:'Supérieur ou égal à'},{value:'lt',label:'Inférieur à'},{value:'lte',label:'Inférieur ou égal à'}];
const evaluations=[{value:'value',label:'Valeur actuelle'},{value:'delta',label:'Variation absolue'},{value:'percent',label:'Variation en pourcentage'}];
const labelOf=(choices,value)=>choices.find(choice=>choice.value===value)?.label||value;
const measureName=(measures,key)=>measures.find(measure=>measure.key===key)?.label||`Mesure absente de ce relevé (${key})`;

export function ruleSummary(rule,measures){
 const samples=(rule.consecutiveSamples||1)>1?` pendant ${rule.consecutiveSamples} relevés de suite`:'';
 const back=rule.recoveryThreshold==null?'':` · retour à la normale : ${formatNumber(rule.recoveryThreshold)}`;
 return `${measureName(measures,rule.metricKey)} · ${labelOf(evaluations,rule.evaluationMode).toLowerCase()} · ${labelOf(comparisons,rule.operator).toLowerCase()} ${formatNumber(rule.threshold)}${samples}${back}`;
}
// The measure is chosen by its name and today's value: nobody knows the engine's own keys.
export function ruleForm(rule,measures){
 const initial=rule||{id:crypto.randomUUID().replaceAll('-',''),metricKey:measures.some(measure=>measure.key==='overdue')?'overdue':measures[0]?.key||'overdue',operator:'gt',evaluationMode:'value',threshold:0,consecutiveSamples:1,minimumSample:1,requireComplete:true,enabled:true};
 const options=measures.map(measure=>({value:measure.key,label:`${measure.label} · ${measure.value==null?'indisponible aujourd’hui':formatNumber(measure.value)}`}));
 // An older rule can follow a measure this source does not have: keep it instead of changing it silently.
 if(!options.some(option=>option.value===initial.metricKey))options.push({value:initial.metricKey,label:measureName(measures,initial.metricKey)});
 const editor=form([{key:'name',label:'Nom de la règle',required:true,maxLength:120},{key:'metricKey',label:'Mesure',type:'select',options,help:'Le chiffre indiqué est celui du relevé affiché.'},
  {key:'operator',label:'Comparaison',type:'select',options:comparisons},{key:'evaluationMode',label:'Évaluation',type:'select',options:evaluations},
  {key:'threshold',label:'Seuil',type:'number',min:-1e12,max:1e12,step:'any',required:true},
  {key:'recoveryThreshold',label:'Seuil de retour à la normale',type:'number',min:-1e12,max:1e12,step:'any',help:'Facultatif. L’alerte reste ouverte tant que la mesure n’a pas franchi cette valeur dans l’autre sens.'},
  {key:'consecutiveSamples',label:'Relevés consécutifs avant déclenchement',type:'number',min:1,max:20,step:1,required:true},
  {key:'minimumSample',label:'Nombre minimal de tickets mesurés',type:'number',min:0,max:1000000},
  {key:'requireComplete',label:'Exiger un relevé complet',type:'checkbox'},{key:'enabled',label:'Règle active',type:'checkbox'}],initial);
 return {element:editor.element,read:()=>({...initial,...editor.read()})};
}
export function suspendedAnalyses(notices){
 if(!notices?.length)return null;
 return el('details',{class:'home-suspended'},el('summary',{text:'Analyses suspendues par relevé'}),
  el('p',{class:'help',text:'Ces règles n’ont pas pu être évaluées. Les alertes déjà ouvertes gardent leur état jusqu’à une mesure exploitable.'}),
  ...notices.map(notice=>el('div',{},el('strong',{text:[formatDate(notice.at),notice.sourceLabel].filter(Boolean).join(' · ')}),
   ...[...new Set(notice.analyses.map(analysis=>analysis.reason))].map(reason=>el('p',{text:`${reason} ${notice.analyses.filter(analysis=>analysis.reason===reason).map(analysis=>analysis.name).join(' · ')}`})))));
}
