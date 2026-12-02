'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const web = path.resolve(__dirname, '../../web');

module.exports = async function checkProfiles(browser) {
  const page = await browser.newPage();
  const calls = [], errors = [];
  let active = 'user', assigned = 'user', canConfigure = false, token = '', seq = 0;
  const profile = () => ({ active, assigned, canConfigure, choices: assigned === 'admin' ? ['admin','tech','user'] : ['user'] });
  const session = () => ({profile:profile(), loaded:false, revision:1, administration:active==='admin'});
  let connected=false;
  const askCount = op => calls.filter(c => c.op===op).length;
  page.on('pageerror', e => errors.push(e.message));
  await page.route('https://profile.test/**', async r => {
    const name=decodeURIComponent(new URL(r.request().url()).pathname);
    if (!/^\/[\w./-]*$/.test(name) || name.includes('..')) return r.abort();
    const file=path.join(web,name==='/'?'index.html':name);
    try { await r.fulfill({contentType:({'.html':'text/html','.js':'text/javascript','.css':'text/css','.png':'image/png'})[path.extname(file)] || 'application/octet-stream',body:await fs.readFile(file)}); }
    catch { await r.abort(); }
  });
  await page.exposeFunction('profileBridge', async (op,args) => {
    calls.push({op,args});
    if(op==='app.bootstrap') return { version:'5.0.0', session:session(), settings: active==='user' ? {theme:'light'} :
      {theme:'light',interface:{},interfaceZoomPercent:100, dashboard:{personalTechnician:'',columnMappings:{}},automation:{},sources:[],history:{},cities:{cities:[],sites:[]}}, capabilities:[] };
    if (op==='relais.agent.connect'){connected=true;return {available:true,session:session()};}
    if (op==='relais.agent.status') return {profile:profile(),available:active!=='user'||connected,canConnect:true,installation:active==='user'?'opaque-fixture-key':'https://synthetic.invalid/',models:[{id:'m',name:'Modèle fictif',installed:true}],modelId:'m'};
    if (op==='relais.agent.ask') return {conversationId:'conv1', answer:'Aucune solution vérifiée.', sources:[{key:'safe',label:'Source de test',text:'Notice de test'}],
      ticketDraft:{ title:'Incident fictif',description:'Détails du scénario fictif.' }, workspace:{page:'settings',label:'Espace technique'} };
    if (op==='relais.ticket.create.prepare') {
      token='preview-'+(++seq);
      return {token, title:args.title,description:args.description,fields:[{label:'Entité',value:'Service fictif'}],
        formUrl:active==='user'?'':'https://synthetic.invalid/front/ticket.form.php',expiresAt:new Date(Date.now()+60000).toISOString()};
    }
    if(op==='relais.ticket.create.cancel'){if(args.token===token)token='';return {};}
    if(op==='relais.ticket.create.confirm'){
      assert.ok(token && token===args.token && args.confirmed===true);token='';
      return {state:'created',ticketId:'998',message:'Création fictive vérifiée.'};
    }
    if(op==='profile.select'){assert.ok(profile().choices.includes(args.audience));active=args.audience;return {profile:profile(),session:session()};}
    if(op==='profile.configure'){assert.ok(canConfigure);assigned=args.assigned;active=assigned;return {profile:profile(),session:session()};}
    if(op==='library.relais.action.prepare')return {state:'search'};
    if(op==='app.ready')return {};
    if(active==='user')throw Error('Unexpected restricted call: '+op);
    return {};
  });
  await page.addInitScript(() => {
    const listeners = [];
    globalThis.chrome ??= {};
    globalThis.chrome.webview = {
      addEventListener(name,fn){if(name==='message')listeners.push(fn);},
      async postMessage(m){
        if(!m.op)return;
        try{
          const reply=await window.profileBridge(m.op,m.args);
          if(m.op==='profile.select'||m.op==='profile.configure') window.hostEvent('session.changed',reply.session);
          for(const fn of listeners)fn({data:{id:m.id,ok:true,result:reply}});
        }catch(e){for(const fn of listeners)fn({data:{id:m.id,ok:false,error:{message:e.message}}});}
      }
    };
    window.hostEvent=(name,data)=>listeners.forEach(fn=>fn({data:{type:'event',name,data}}));
  });
  try {
    await page.goto('https://profile.test/');
    await page.locator('body[data-ready=true]').waitFor();
    await page.getByRole('heading',{name:'Assistance informatique'}).waitFor();
    assert.equal(await page.locator('nav,aside,.statusbar,.search-command').count(),0);
    assert.equal(await page.getByLabel('Source de la conversation').count(),0);
    assert.equal(await page.getByRole('button',{name:'Profil du poste'}).count(),0);
    assert.equal(await page.getByLabel('Vue de travail').count(),0);
    await page.keyboard.press('Control+k');
    await page.evaluate(()=>window.hostEvent('app.navigate',{page:'data',params:{panel:'library'}}));
    assert.equal(await page.getByRole('dialog').count(),0);
    const question=page.getByLabel('Votre demande'), send=page.getByRole('button',{name:'Envoyer à Relais'});
    assert.equal(await question.count(),0);
    await page.getByRole('button',{name:'Se connecter à GLPI'}).click();await question.waitFor();
    assert.equal(askCount('relais.agent.connect'),1);
    await question.fill('Besoin d’aide sur le matériel fictif'); await send.click();
    await page.getByText('Aucune solution vérifiée.').waitFor();
    const request=calls.find(c=>c.op==='relais.agent.ask').args;
    assert.equal(request.audience,'user');
    assert.deepEqual(Object.keys(request).sort(),['audience','question','conversationId','requestId'].sort());
    assert.equal(askCount('library.relais.action.prepare'),0);
    assert.equal(await page.getByRole('button',{name:'Ouvrir dans GLPI'}).count(),0);
    assert.equal(await page.getByRole('button',{name:'Espace technique'}).count(),0);
    assert.equal(await page.getByRole('button',{name:'Importer le pack LLM…'}).count(),0);
    await page.getByRole('button',{name:'Rédiger un ticket'}).click();
    assert.equal(await page.getByLabel('Titre du ticket').inputValue(),'Incident fictif');
    await page.getByLabel('Titre du ticket').fill('Titre relu');
    await page.getByLabel('Description du ticket').fill('Description relue et modifiée');
    const review=page.getByRole('button',{name:'Préparer l’aperçu GLPI'}), commit=page.getByRole('button',{name:'Confirmer la création dans GLPI'});
    assert.equal(askCount('relais.ticket.create.prepare'),0);
    await review.click(); await commit.waitFor(); assert.equal(askCount('relais.ticket.create.confirm'),0);
    assert.doesNotMatch(await page.locator('.relais-draft').innerText(),/opaque-fixture-key|Formulaire ·/);
    assert.deepEqual(calls.find(c=>c.op==='relais.ticket.create.prepare').args,{title:'Titre relu',description:'Description relue et modifiée',installation:'opaque-fixture-key',conversationId:'conv1'});
    await page.getByLabel('Titre du ticket').fill('Dernière relecture');
    await page.waitForFunction(()=>!document.body.innerText.includes('Confirmer la création dans GLPI'));
    await review.click(); await commit.waitFor(); assert.equal(askCount('relais.ticket.create.cancel'),1);
    await commit.evaluate(node=>{node.click();node.click();});
    await page.getByText('Ticket créé dans GLPI · nº 998').waitFor();
    assert.equal(askCount('relais.ticket.create.confirm'),1);
    assert.deepEqual([...new Set(calls.map(c=>c.op))].sort(),['app.bootstrap','app.ready','relais.agent.status','relais.agent.connect','relais.agent.ask','relais.ticket.create.prepare','relais.ticket.create.cancel','relais.ticket.create.confirm'].sort());

    // A technician can preview the assigned views. The host persists the choice
    // and the production shell mounts a fresh bootstrap when that choice changes.
    assigned='admin';canConfigure=true;await page.reload();await page.locator('body[data-ready=true]').waitFor();
    const picker=page.getByLabel('Vue de travail');assert.deepEqual(await picker.locator('option').allTextContents(),['Administrateur','Technicien','Utilisateur']);
    await picker.selectOption('tech');
    await page.getByRole('navigation',{name:'Navigation principale'}).waitFor();
    assert.equal(active,'tech');
    await page.reload();await page.getByRole('navigation',{name:'Navigation principale'}).waitFor();
    // Open the same production chat view in isolation to exercise both extended
    // audiences without mocking the full configuration/editor backend.
    for(const audience of ['admin','tech']){
      active=audience;
      await page.goto('https://profile.test/');
      await page.getByRole('navigation',{name:'Navigation principale'}).waitFor();
      await page.evaluate(async () => {
        const {renderRelais}=await import('/js/pages/relais.js');
        const {api}=await import('/js/bridge.js');
        const host=document.createElement('section');host.id='fixture-chat';document.body.append(host);
        await renderRelais({root:host,state:{session:{}},api,signal:new AbortController().signal});
      });
      const chat=page.locator('#fixture-chat');
      await chat.getByLabel('Demande à Relais').fill('Demande fictive');await chat.getByRole('button',{name:'Envoyer à Relais'}).click();
      await chat.getByText('Aucune solution vérifiée.').waitFor();
      assert.equal(calls.filter(c=>c.op==='relais.agent.ask').at(-1).args.audience,audience);
      assert.equal(await chat.locator('details.relais-model-panel').getByText('Modèle local : Modèle fictif',{exact:true}).isVisible(),true);
    }
    await page.locator('#fixture-chat').getByRole('button',{name:'Profil du poste'}).click();
    const policy=page.getByRole('dialog',{name:'Profil du poste'});
    await policy.getByLabel('Profil attribué').selectOption('user');assert.equal(askCount('profile.configure'),0);
    await policy.getByRole('button',{name:'Enregistrer l’attribution'}).click();
    await page.getByRole('heading',{name:'Assistance informatique'}).waitFor();
    assert.equal(await page.locator('nav,aside,.statusbar').count(),0);
    assert.equal(askCount('profile.configure'),1);
    assert.deepEqual(errors,[]);
  } finally {await page.close();}
};
