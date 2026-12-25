'use strict';
// The production shell behind a synthetic WebView bridge. The Utilisateur profile keeps exactly its rights; the
// technician finds the Assistant in the main navigation, with its conversation kept from page to page.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const web = path.resolve(__dirname, '../../web');

module.exports = async function checkProfiles(browser) {
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 } });
  page.setDefaultTimeout(8000);
  const calls = [], errors = [];
  let active = 'user', assigned = 'user', canConfigure = false, token = '', seq = 0;
  const profile = () => ({ active, assigned, canConfigure, choices: assigned === 'admin' ? ['admin','tech','user'] : ['user'] });
  let account='', who='compte-a';
  const session = () => ({profile:profile(), installation:'opaque', account, loaded:false, revision:1, administration:active==='admin'});
  const settings = { theme:'light', interfaceZoomPercent:100, exportFolder:'C:\\Exemple\\Exports', sources:[], activeSourceId:'', dashboard:{personalTechnician:'',columnMappings:{}},
    interface:{density:'compact',accent:'blue',colorVision:'standard',reduceMotion:true,followWindowsTheme:false,followWindowsMotion:false,hiddenNavigation:[],frozenColumns:0},
    ticketDetails:{sections:[],maxRowsPerSection:500}, history:{enabled:true,retentionDays:90,maximumSnapshots:100,storageBudgetMb:512}, automation:{}, library:{}, updates:{}, cities:{cities:[],sites:[]} };
  let connected=false, confirmGate=null, pendingIndex=null, reach;
  const volume = [], navigationMs = [], readMs = [], seenIds = new Set();
  let duplicates = 0, resumed = 0;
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
    if(op==='app.bootstrap') return { version:'5.4.0', session:session(), settings: active==='user' ? {theme:'light'} : structuredClone(settings), capabilities:[] };
    if (op==='relais.agent.connect'){connected=true;account=who;return {available:true,session:session()};}
    if (op==='relais.agent.status') return {profile:profile(),available:active!=='user'||connected,canConnect:true,installation:active==='user'?'opaque-fixture-key':'https://synthetic.invalid/',reach,models:[{id:'m',name:'Modèle fictif',installed:true}],modelId:'m'};
    if (op==='relais.agent.ask' && args.question.startsWith('Volume ')) {
      const start = performance.now();
      const id = Number(args.question.slice(7));
      assert.ok(volume.some(item => item.id === id));
      readMs.push(performance.now()-start);
      const gate = pendingIndex;
      gate.started();
      await gate.ended;
      return {conversationId:'conv-volume', answer:'Fiche fictive ' + id, sources:[], steps:[], observedAt:new Date().toISOString()};
    }
    if (op==='relais.agent.ask') return {conversationId:'conv1', answer:'Aucune solution vérifiée.', sources:[{key:'safe',label:'Source de test',text:'Notice de test'}],
      components:{meaning:{state:'fallback',detail:'La recherche continue avec les mots.'},
        opencode:{state:'used',detail:'OpenCode a recherché et relu une aide autorisée.',calls:2},
        kbza:{state:'used',detail:'Échange conservé dans votre historique.'}},
      ticketDraft:{ title:'Incident fictif',description:'Détails du scénario fictif.' }, workspace:{page:'settings',label:'Espace technique'} };
    if (op==='relais.ticket.create.prepare') {
      token='preview-'+(++seq);
      return {token, title:args.title,description:args.description,fields:[{label:'Entité',value:'Service fictif'}],
        formUrl:active==='user'?'':'https://synthetic.invalid/front/ticket.form.php',expiresAt:new Date(Date.now()+60000).toISOString()};
    }
    if(op==='relais.ticket.create.cancel'){if(args.token===token)token='';return {};}
    if(op==='relais.ticket.create.confirm'){
      assert.ok(token && token===args.token && args.confirmed===true);token='';
      await confirmGate;
      return {state:'created',ticketId:'998',message:'Création fictive vérifiée.'};
    }
    if(op==='profile.select'){assert.ok(profile().choices.includes(args.audience));active=args.audience;return {profile:profile(),session:session()};}
    if(op==='profile.configure'){assert.ok(canConfigure);assigned=args.assigned;active=assigned;return {profile:profile(),session:session()};}
    if(op==='library.relais.action.prepare')return {state:'search'};
    if(op==='relais.chat.status')return {active:{name:active==='user'?'Assistance utilisateurs':'Chat technique'}};
    if(op==='relais.generation.status')return {};
    if(op==='relais.kbza.operation'&&args.action==='glpi-conversations')return {sessions:[],hasMore:false,after:null};
    if(op==='app.ready'||op==='relais.warm')return {};
    if(active==='user')throw Error('Unexpected restricted call: '+op);
    if(op==='settings.get')return structuredClone(settings);
    if(op==='deployment.state')return {simulation:false,fileName:'configuration.json',defaultPath:'C:\\Exemple\\wad\\configuration.json',seedStatus:'none',seedMessage:'Aucune configuration par défaut.'};
    if(op==='library.relais.status')return {installations:[],installed:false,model:''};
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
    assert.equal(await page.getByRole('group',{name:'Source des réponses'}).count(),0);
    assert.equal(await page.locator('.assistant-model-link').count(),0);
    assert.equal(await page.getByRole('button',{name:'Profil du poste'}).count(),0);
    assert.equal(await page.getByLabel('Vue de travail').count(),0);
    await page.keyboard.press('Control+k');
    await page.evaluate(()=>window.hostEvent('app.navigate',{page:'data',params:{panel:'library'}}));
    assert.equal(await page.getByRole('dialog').count(),0);
    // Version 6 opens on the guided screen. The conversation that follows the person's own requests is one click away, whole.
    await page.getByRole('heading',{name:'Bonjour. Que se passe-t-il ?'}).waitFor();
    assert.equal(await page.getByRole('group',{name:'Mode de l’assistant'}).count(),0);
    await page.getByRole('button',{name:'Me connecter à GLPI'}).waitFor();
    await page.getByRole('button',{name:'Autres outils de l’assistant'}).click();
    await page.getByRole('menuitem',{name:'Conversation et suivi de mes demandes'}).click();
    await page.locator('section.assistant').waitFor();
    assert.equal(await page.getByRole('button',{name:'Revenir à l’assistant'}).count(),1);
    const question=page.getByLabel('Décrire le problème',{exact:true}), send=page.getByRole('button',{name:'Envoyer',exact:true});
    assert.equal(await question.isVisible(),false);
    assert.equal(await page.locator('.assistant-state').innerText(),'Connexion requise');
    await page.getByRole('button',{name:'Se connecter à GLPI'}).click();await question.waitFor();
    assert.equal(await page.locator('.assistant-empty .assistant-suggestions, .assistant-empty .assistant-chip').count(),0);
    assert.equal(askCount('relais.agent.connect'),1);
    assert.equal(await page.locator('.assistant-state').innerText(),'Connecté à GLPI');
    await question.fill('Problème de VPN, impossible de se connecter, erreur de conformité. Contact test@example.test.'); reach={state:'silent',at:new Date(2026,2,2,9,5).toISOString()}; await send.click();
    await page.getByText('Aucune solution vérifiée.').waitFor();
    // A user is told that GLPI did not answer the last page asked of it, and is given nothing to operate.
    await page.locator('.assistant-state').getByText('GLPI n’a pas répondu le 2 mars à 09:05',{exact:true}).waitFor();
    assert.equal(await page.locator('.assistant-state').getByRole('button').count(),0);
    reach=undefined;
    const request=calls.find(c=>c.op==='relais.agent.ask').args;
    assert.equal(request.audience,'user');
    assert.equal(request.documents,false);
    assert.deepEqual(Object.keys(request).sort(),['audience','question','conversationId','historyConversationId','history','documents','memory','learn','requestId','sheets','rerank','useModel','thinking','temperature'].sort());
    assert.match(request.historyConversationId,/^[\w-]{36}$/);
    assert.equal(request.history,true);assert.equal(request.learn,true);assert.equal(request.useModel,true);
    assert.equal(request.thinking,'auto');assert.equal(request.temperature,null);
    assert.equal(askCount('library.relais.action.prepare'),0);
    assert.equal(await page.getByRole('button',{name:'Ouvrir dans GLPI'}).count(),0);
    assert.equal(await page.getByRole('button',{name:'Ouvrir « Espace technique »'}).count(),0);
    assert.equal(await page.getByRole('button',{name:'Importer le pack LLM…'}).count(),0);
    assert.equal(await page.locator('details.assistant-trace').count(),0);
    const lastReply=page.locator('.assistant-msg.is-assistant').last();
    await lastReply.locator('details').filter({has:page.locator('.assistant-components-used')}).locator('summary').first().click();
    const componentReport=lastReply.getByRole('region',{name:'Moteurs de cette réponse'});
    assert.equal(await componentReport.isVisible(),true,'The user sees the components actually used for this reply.');
    assert.equal(await componentReport.locator('[data-component=opencode]').getAttribute('data-state'),'used');
    assert.equal(await componentReport.locator('[data-component=meaning]').getAttribute('data-state'),'fallback');
    assert.equal(await componentReport.locator('[data-component=kbza]').getAttribute('data-state'),'used');
    assert.equal(await componentReport.getByText('OpenCode a recherché et relu une aide autorisée.',{exact:true}).count(),1);
    assert.equal(await page.locator('.assistant-components [data-component]').count(),0,'Per-reply reports do not expose global administration controls.');
    // The ticket draft is a card of the thread; its rules are those of 5.3.
    await page.locator('.assistant-msg').last().getByRole('button',{name:'Rédiger un ticket'}).click();
    assert.equal(await page.getByLabel('Titre du ticket').inputValue(),'VPN · Connexion impossible · Erreur de conformité');
    assert.doesNotMatch(await page.getByLabel('Description du ticket').inputValue(),/test@example|scénario fictif|coupure/i);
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
    // While GLPI creates the ticket the conversation can be neither reset nor continued: the receipt reaches the thread.
    let release;confirmGate=new Promise(resolve=>{release=resolve;});
    await commit.evaluate(node=>{node.click();node.click();});
    await page.getByText('Création en cours…',{exact:true}).waitFor();
    const fresh=page.locator('.assistant-bar').getByRole('button',{name:'Nouvelle conversation'});
    assert.equal(await fresh.isDisabled(),true);assert.equal(await send.isDisabled(),true);
    await question.fill('Autre demande');await question.press('Enter');
    assert.equal(askCount('relais.agent.ask'),1);
    release();
    await page.getByText('Ticket créé dans GLPI · nº 998').waitFor();
    assert.equal(await fresh.isDisabled(),false);
    await question.fill('');
    assert.equal(askCount('relais.ticket.create.confirm'),1);
    assert.deepEqual([...new Set(calls.map(c=>c.op))].sort(),['app.bootstrap','app.ready','relais.agent.status','relais.agent.connect','relais.agent.ask','relais.chat.status','relais.generation.status','relais.kbza.operation','relais.ticket.create.prepare','relais.ticket.create.cancel','relais.ticket.create.confirm','relais.warm'].sort());
    assert.ok(calls.filter(c=>c.op==='relais.kbza.operation').every(c=>c.args.source==='live'&&c.args.installation==='opaque-fixture-key'&&c.args.action==='glpi-conversations'));

    // The session of GLPI ends. The same person finds their conversation again; the next one finds nothing of it.
    const back=async()=>{
      connected=false;await page.getByRole('button',{name:'Revenir à l’assistant'}).click();
      await page.getByRole('button',{name:'Autres outils de l’assistant'}).click();
      await page.getByRole('menuitem',{name:'Conversation et suivi de mes demandes'}).click();
      await page.getByRole('button',{name:'Se connecter à GLPI'}).click();await question.waitFor();
    };
    await back();
    assert.equal(await page.getByText('Ticket créé dans GLPI · nº 998').count(),1,'the same account keeps its conversation');
    who='compte-b';await back();
    await page.waitForFunction(()=>!/998|Problème de VPN/.test(document.querySelector('section.assistant').innerText));

    // A workstation assigned to an administrator offers the views beside the title of the user view.
    // The host persists the choice and the production shell mounts a fresh bootstrap when that choice changes.
    assigned='admin';canConfigure=true;await page.reload();await page.locator('body[data-ready=true]').waitFor();
    const picker=page.getByLabel('Vue de travail');assert.deepEqual(await picker.locator('option').allTextContents(),['Administrateur','Technicien','Utilisateur']);
    assert.equal(await page.getByRole('button',{name:'Profil du poste'}).count(),1);
    await picker.selectOption('tech');
    const navigation=page.getByRole('navigation',{name:'Navigation principale'});
    await navigation.waitFor();
    assert.equal(active,'tech');
    // The Assistant is a page of the main navigation, not a window.
    const chat=page.locator('section.assistant'), field=chat.getByLabel('Question à l’assistant',{exact:true});
    const open=async()=>{await navigation.locator('.nav-item[data-page=relais]').click();await chat.waitFor();assert.equal(await page.locator('#breadcrumb-page').innerText(),'Atelier');};
    await open();
    assert.equal(await page.getByRole('dialog').count(),0);
    await field.fill('Demande fictive');await field.press('Enter');
    await chat.locator('.assistant-answer',{hasText:'Aucune solution vérifiée.'}).waitFor();
    assert.equal(calls.filter(c=>c.op==='relais.agent.ask').at(-1).args.audience,'tech');
    assert.equal(await chat.locator('.assistant-model-link .assistant-component-state').textContent(),'Modèle fictif');
    // Another page and back: the conversation is where it was.
    await navigation.locator('.nav-item[data-page=home]').click();
    await page.waitForFunction(()=>!document.querySelector('section.assistant'));
    await open();
    await chat.locator('.assistant-msg.is-operator',{hasText:'Demande fictive'}).waitFor();
    assert.equal(await chat.locator('.assistant-msg').count(),2);
    // The links of 5.3 to the assistant panel of Données open the assistant of version 6.
    await navigation.locator('.nav-item[data-page=home]').click();
    await page.waitForFunction(()=>!document.querySelector('section.assistant'));
    await page.evaluate(()=>window.hostEvent('app.navigate',{page:'data',params:{panel:'relais'}}));
    await page.locator('.as-page[data-mode=tech]').waitFor();
    assert.equal(await page.locator('#breadcrumb-page').innerText(),'Assistant');
    await open();assert.equal(await chat.locator('.assistant-msg').count(),2);
    // What the assistant hands over is asked at once in the workshop, and says so.
    await navigation.locator('.nav-item[data-page=home]').click();await chat.waitFor({state:'detached'});
    const handedOver=askCount('relais.agent.ask');
    await page.evaluate(()=>window.hostEvent('app.navigate',{page:'relais',params:{question:'Combien de tickets sont ouverts ?'}}));
    await chat.getByText('Demande transmise par l’assistant.').waitFor();
    await chat.locator('.assistant-msg.is-operator',{hasText:'Combien de tickets sont ouverts ?'}).waitFor();
    await page.waitForFunction(()=>!document.querySelector('.assistant-msg.is-pending'));
    assert.equal(askCount('relais.agent.ask'),handedOver+1);
    // Supplement the SQLite 180k check with production navigation while a synthetic bridge is
    // delivering pages and the question is open. Do not mix the two clocks in the output.
    const addPage = pageNo => {
      for (let i=1;i<=1000;i++) {
        const id=pageNo*1000+i;
        if (seenIds.has(id)) { duplicates++; continue; }
        seenIds.add(id); volume.push({id,title:'Fiche fictive ' + id});
      }
    };
    addPage(0);
    for (let i=1;i<180;i+=10) {
      let started, finish;
      const asking=new Promise(resolve=>{started=resolve;});
      pendingIndex={started, ended:new Promise(resolve=>{finish=resolve;})};
      const id=i*1000, before=askCount('relais.agent.ask');
      await field.fill('Volume '+id); await field.press('Enter'); await asking;
      const clock=performance.now();
      await navigation.locator('.nav-item[data-page=home]').click();
      await chat.waitFor({state:'detached'});
      if (i===71) addPage(i-1); // simulate redelivery at the recorded checkpoint
      for (let j=i;j<Math.min(180,i+10);j++) { addPage(j); if (j>=71) resumed++; }
      if (i%20===1) finish();
      await open();
      navigationMs.push(performance.now()-clock);
      finish();
      await chat.locator('.assistant-answer',{hasText:'Fiche fictive '+id}).waitFor();
      assert.equal(askCount('relais.agent.ask'),before+1);
    }
    assert.equal(volume.length,180000); assert.equal(duplicates,1000);
    const stats = list => {
      const ordered=[...list].sort((a,b)=>a-b), at=p=>ordered[Math.ceil(p*ordered.length)-1];
      return {samples:list.length,p50Ms:at(.5),p95Ms:at(.95)};
    };
    console.log(JSON.stringify({fixture:'navigation-180k',titles:volume.length, resumedPages:resumed,
      duplicates, navigation:stats(navigationMs), lookup:stats(readMs)}));
    // The model named in the header leads to its setting.
    if(!await chat.locator('.assistant-model-link').isVisible())await chat.locator('.assistant-status-fold > summary').click();
    await chat.locator('.assistant-model-link').click();
    const pane=page.locator('[data-settings-pane=assistant]');
    await pane.waitFor();
    await pane.getByText('Choisir ou gérer les modèles', { exact: true }).click();
    await pane.locator('[data-setting=assistant-model] .relais-model',{hasText:'Modèle fictif'}).getByText('Utilisé',{exact:true}).waitFor();
    // The administrator asks with its own audience.
    active='admin';await page.reload();await navigation.waitFor();
    await open();
    await field.fill('Demande fictive');await field.press('Enter');
    await chat.locator('.assistant-answer',{hasText:'Aucune solution vérifiée.'}).waitFor();
    assert.equal(calls.filter(c=>c.op==='relais.agent.ask').at(-1).args.audience,'admin');
    // The profile of the workstation is assigned from Réglages.
    await navigation.locator('.nav-item[data-page=settings]').click();
    await page.locator('[data-settings-nav=deploiement]').click();
    await page.locator('[data-settings-pane=deploiement]').getByRole('button',{name:'Profil du poste'}).click();
    const policy=page.getByRole('dialog',{name:'Profil du poste'});
    await policy.getByLabel('Profil attribué').selectOption('user');assert.equal(askCount('profile.configure'),0);
    await policy.getByRole('button',{name:'Enregistrer l’attribution'}).click();
    await page.getByRole('heading',{name:'Assistance informatique'}).waitFor();
    assert.equal(await page.locator('nav,aside,.statusbar').count(),0);
    assert.equal(askCount('profile.configure'),1);
    assert.deepEqual(errors,[]);
  } finally {await page.close();}
};
