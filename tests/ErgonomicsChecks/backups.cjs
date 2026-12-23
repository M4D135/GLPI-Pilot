'use strict';
// The way back from a backup: what will return is shown first, nothing is ticked that would replace later work.
module.exports=async({page,reset,ok,capture})=>{
 await page.setViewportSize({width:1280,height:900});await reset();
 await page.evaluate(async()=>{
  const {mountBackups}=await window.importProduction('/web/js/pages/backups.js');
  window.backup={calls:[],messages:[]};
  const rows=(count,label)=>Array.from({length:Math.min(count,50)},(_,index)=>({id:String(index),title:`${label} ${index+1}`,kind:'calendar-intervention'}));
  const state={maximum:12,upToDate:false,requested:'',refused:'before-5.0.0-b.zip',copies:[{name:'before-6.0.0-a.zip',createdAt:'2026-12-20T08:00:00Z',previousVersion:'5.9.21',beforeVersion:'6.0.0',files:9,bytes:240000,hasWorkspace:true,readable:true},{name:'before-5.0.0-b.zip',createdAt:'2026-11-02T08:00:00Z',previousVersion:'',beforeVersion:'',files:0,bytes:12,hasWorkspace:false,readable:false}]};
  const call=async(op,args={})=>{backup.calls.push({op,args});
   if(op==='backup.list')return structuredClone(state);
   if(op==='backup.create')return{message:'Travail et préférences sauvegardés.',state:{...structuredClone(state),upToDate:true}};
   if(op==='backup.preview')return{hasWorkspace:true,hasSettings:true,missing:2,deleted:1,changed:3,same:14,unknown:1,newer:1,missingRows:rows(2,'Visite'),deletedRows:rows(1,'Réunion'),changedRows:rows(3,'Tournée')};
   if(op==='backup.restore')return{restored:2,left:1};
   if(op==='backup.settings')return{...structuredClone(state),requested:args.name,refused:''};
   throw Error('Unexpected backup operation '+op);};
  document.querySelector('#root').replaceChildren();document.head.append(Object.assign(document.createElement('link'),{rel:'stylesheet',href:'/web/css/library.css'}));
  await mountBackups(document.querySelector('#root'),{call,notify:text=>backup.messages.push(text)});
 });
 await page.getByText('La copie faite avant cette version est incomplète. Lancez une sauvegarde.',{exact:true}).waitFor();
 ok(await page.getByRole('button',{name:'Reprendre…'}).count()===1&&await page.getByText('Illisible',{exact:true}).count()===1,'An unreadable copy is shown but cannot be chosen');
 await page.getByRole('button',{name:'Reprendre…'}).click();
 const dialog=page.getByRole('dialog');await dialog.waitFor();
 ok(await page.getByText('La dernière reprise des réglages n’a pas abouti. Choisissez une autre sauvegarde.',{exact:true}).count()===1&&await dialog.getByText('Un élément a été modifié par une version plus récente : il reste comme il est.',{exact:true}).count()===1,'What did not come back, and what cannot, are both told');
 ok(JSON.stringify(await dialog.locator('input').evaluateAll(nodes=>nodes.map(node=>node.checked)))==='[true,false,false,false]','Only what is missing is ticked: later work is never replaced by default');
 await capture('backup-restore');
 await dialog.locator('input').nth(3).check();await dialog.getByRole('button',{name:'Reprendre',exact:true}).click();
 await page.getByText('Les réglages choisis seront repris à la prochaine ouverture de l’application.',{exact:true}).waitFor();
 const calls=await page.evaluate(()=>backup.calls);
 ok(await page.evaluate(()=>backup.messages.at(-1))==='2 éléments repris · 1 élément modifié entre-temps, laissé tel quel · réglages repris à la prochaine ouverture.'&&await page.getByText('La dernière reprise des réglages n’a pas abouti. Choisissez une autre sauvegarde.',{exact:true}).count()===0,'What was left as it is is counted, and a new request clears the refused one');
 ok(calls.some(call=>call.op==='backup.restore'&&call.args.confirmed&&call.args.missing&&!call.args.changed&&!call.args.deleted)&&calls.some(call=>call.op==='backup.settings'&&call.args.confirmed),'The choice is sent exactly as confirmed');
 await page.getByRole('button',{name:'Sauvegarder maintenant'}).click();await page.getByText('La copie faite avant cette version est incomplète. Lancez une sauvegarde.',{exact:true}).waitFor({state:'detached'});
 ok(true,'A complete backup clears the warning');
};
