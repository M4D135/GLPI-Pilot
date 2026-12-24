'use strict';

module.exports = async ({page,reset,ok}) => {
  await reset();
  await page.evaluate(async () => {
    const {renderOperations} = await window.importProduction('/web/js/pages/foundation.js');
    window.componentRequests = []; window.componentRefreshes = 0; window.componentNotices = [];
    await renderOperations({root:document.querySelector('#root'),signal:controller.signal,
      api:{call:async (operation,args) => {
        if(operation === 'operations.list') return {entries:[],log:[]};
        if(operation === 'components.list') return {known:[
          {label:'Pilote Playwright et son nœud',available:true,status:'Fourni avec le pack',message:'Aucune installation supplémentaire nécessaire.'},
          {label:'Runtime WebView2 à version fixe',available:false,optional:true,status:'Facultatif',message:'Facultatif avec Evergreen.'}
        ]};
        if(operation === 'components.install') {
          componentRequests.push(args);
          return new Promise((resolve,reject)=>{window.finishComponentInstall={resolve,reject};});
        }
        throw new Error('Unexpected operation: '+operation);
      }},notify:message=>componentNotices.push(message),refresh:async()=>{componentRefreshes++;}});
  });
  const path = page.getByLabel('Chemin du ZIP de composant',{exact:true});
  const sum = page.getByLabel('Empreinte SHA-256 publiée',{exact:true});
  const install = page.getByRole('button',{name:'Installer le composant',exact:true});
  ok(await path.inputValue()==='' && await sum.inputValue()==='' && await install.isDisabled(),
    'Component inputs start empty and an absent ZIP cannot launch an installation');
  ok((await path.getAttribute('placeholder')).includes('Chemin du ZIP') && !(await page.locator('#root').innerText()).includes('[object Object]'),
    'Component form renders readable labels and placeholders instead of object strings');
  ok(await page.getByText('Fourni avec le pack',{exact:true}).isVisible() && await page.getByText('Facultatif',{exact:true}).isVisible(),
    'Component diagnostics distinguish the provided driver from optional complementary ZIPs');
  await path.fill('   ');
  ok(await install.isDisabled(),'Whitespace in the component path does not enable installation');
  await path.fill('  C:\\Fictif\\composant.zip  '); await install.click();
  await page.getByRole('alert').filter({hasText:'Saisir l’empreinte'}).waitFor();
  ok(await page.evaluate(()=>componentRequests.length)===0,'No component is installed without its published checksum');
  // The next message takes the place of this one.
  await page.getByRole('alert').evaluate(node=>{node.dataset.previous='';});
  await sum.fill('invalid');
  await install.click(); await page.locator('[role=alert]:not([data-previous])').waitFor();
  ok(await page.evaluate(()=>componentRequests.length)===0 && await install.isEnabled() && await page.getByRole('alert').count()===1,
    'A malformed checksum is rejected before any component operation');
  await sum.fill('a'.repeat(64)); await install.click();
  await page.waitForFunction(()=>componentRequests.length===1);
  ok(await path.isDisabled() && await sum.isDisabled() && await install.isDisabled(),
    'An in-flight component installation cannot be edited or submitted twice');
  await page.evaluate(()=>finishComponentInstall.reject(new Error('ZIP de contrôle introuvable.')));
  await page.waitForFunction(()=>!document.querySelector('button[aria-busy=true]'));
  ok(await path.inputValue()==='  C:\\Fictif\\composant.zip  ' && await install.isEnabled(),
    'A refused component installation preserves the entered path and allows correction');
  await install.click(); await page.waitForFunction(()=>componentRequests.length===2);
  await page.evaluate(()=>finishComponentInstall.resolve({message:'Installation de contrôle terminée.'}));
  await page.waitForFunction(()=>componentRefreshes===1 && !document.querySelector('button[aria-busy=true]'));
  ok(await page.evaluate(()=>componentRequests.every(value=>value.archive==='C:\\Fictif\\composant.zip' && value.sha256==='a'.repeat(64)))
    && await page.evaluate(()=>componentNotices.length)===1,
    'The component form sends the actual trimmed path and checksum and refreshes after success');

  await reset();
  const selection = await page.evaluate(async () => {
    const {assistantComponents,selectedAssistantModel} = await window.importProduction('/web/js/pages/relais-components.js');
    const model = {id:'qwen3.5-2b',name:'Qwen3.5-2B · Q4_K_M',installed:true};
    const current = [
      {id:'qwen3.8-4b-distill',name:'Qwen3.8-4B distillé',installed:false},
      {id:'qwen3.8-9b-distill',name:'Qwen3.8-9B distillé',installed:false},
      {id:'qwen4-35b-a3b',name:'Qwen4-35B-A3B',installed:false}
    ];
    const agent = {modelId:model.id,selectedId:model.id,selectedModel:model,models:current};
    const components = assistantComponents();
    document.querySelector('#root').append(components.node);
    components.update({agent:{...agent,ranking:{installed:true},meaning:{installed:true}},harness:{available:true,installed:true,enabled:true,engineInstalled:true,modelReady:true},kbza:{available:true}});
    const tile = components.node.querySelector('[data-component="model"]');
    const legacy = {text:tile.innerText,tone:tile.dataset.tone,selected:selectedAssistantModel(agent)?.id};
    components.update({agent:{...agent,selectedModel:{...model,installed:false},models:[model,...current]}});
    const uninstalled = {text:tile.innerText,tone:tile.dataset.tone};
    const mismatch = selectedAssistantModel({...agent,modelId:current[0].id});
    const absent = selectedAssistantModel({modelId:'missing',models:current});
    const oldHost = selectedAssistantModel({selectedId:current[0].id,models:[{...current[0],installed:true},...current.slice(1)]});
    return {legacy,uninstalled,mismatch,absent,oldHost:oldHost?.id,count:agent.models.length};
  });
  ok(selection.legacy.selected==='qwen3.5-2b' && selection.legacy.text.includes('Qwen3.5-2B') && selection.legacy.tone==='ready' && selection.count===3,
    'An installed legacy selection appears ready without joining the three current catalogue choices');
  ok(selection.uninstalled.text.includes('À installer') && selection.uninstalled.tone==='muted' && selection.mismatch===null && selection.absent===null,
    'Explicit missing weights, mismatched snapshots and absent model IDs never become an installed selection');
  ok(selection.oldHost==='qwen3.8-4b-distill',
    'Hosts without the selected-model field still resolve an installed current catalogue row');
};
