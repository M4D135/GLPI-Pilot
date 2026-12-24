'use strict';
// The copy for colleagues: what the service typed once is listed, counted and chosen; the assistant instructions leave only on purpose.
module.exports=async({page,reset,ok,capture})=>{
 await page.setViewportSize({width:1280,height:1100});await reset();
 await page.evaluate(async()=>{
  const {createDistribution}=await window.importProduction('/web/js/pages/settings-distribution.js');
  const root=document.querySelector('#root');root.replaceChildren();root.className='settings-workspace';
  document.head.append(Object.assign(document.createElement('link'),{rel:'stylesheet',href:'/web/css/settings.css'}));
  const part=(key,label,count,detail,selected=count>0)=>({key,label,count,detail,selected});window.pack={sent:null};
  const state={version:'6.0.0',capabilities:['relais.agent.master'],settings:{},session:{revision:4,profile:{active:'admin'}}};
  const call=async op=>{
   if(op==='deployment.parts')return[part('places','Lieux et communes',38,'Avec leurs adresses, contacts et coordonnées.'),part('boards','Tableaux et règles du service',6,'Sans votre tableau personnel ni vos favoris.'),
    part('queries','Requêtes ajoutées',0,'Celles fournies avec l’application y sont déjà.'),part('folder','Dossier commun',1,'Les postes échangent dès leur premier lancement.'),
    part('updates','Dossier des mises à jour',1,'L’emplacement où chercher les prochaines versions.'),part('instructions','Consignes des chats',1,'Elles partent telles quelles : relisez-les avant de les joindre.',false)];
   if(op==='relais.agent.status')return{available:true,modelId:'essai',models:[{id:'essai',name:'Modèle d’essai',installed:true,downloadBytes:5e9}]};
   return{};};
  const pack=createDistribution({signal:new AbortController().signal,state,root,api:{call,on:()=>()=>{}},navigate(){}},{exportMaster:async options=>{window.pack.sent=options;return{cancelled:true};}});
  root.append(pack.element);await pack.load();
 });
 const box=page.getByRole('group',{name:'Réglages du service à joindre'});await box.waitFor();
 ok(JSON.stringify(await box.locator('input').evaluateAll(nodes=>nodes.map(node=>[node.value,node.checked,node.disabled])))===JSON.stringify([['places',true,false],['boards',true,false],['queries',false,true],['folder',true,false],['updates',true,false],['instructions',false,false]]),
  'Filled settings of the service are ticked, empty ones cannot be, and the instructions wait for a choice');
 ok(await box.getByText('38',{exact:true}).count()===1,'The number of places is shown before the copy');await capture('colleague-pack');
 await box.locator('input[value=updates]').uncheck();await page.getByRole('button',{name:'Préparer le MasterPack…'}).click();
 const dialog=page.getByRole('dialog');await dialog.getByText(/Réglages joints · lieux et communes, tableaux et règles du service, dossier commun\./).waitFor();
 await dialog.getByRole('button',{name:'Choisir le dossier',exact:true}).click();await page.waitForFunction(()=>window.pack.sent);
 ok(JSON.stringify(await page.evaluate(()=>window.pack.sent.parts))==='["places","boards","folder"]','Exactly what is ticked is sent');
};
