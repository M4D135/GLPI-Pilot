// This runs in the isolated Windows exercise, not on the operator's data.
// Use the real 6.4 widgets with an in-memory responder. Rust tests verify storage.
(()=>{
  window.pilotDeskCheck='running';
  (async()=>{
    const {createCommandPalette}=await import('/js/command-palette.js');
    const page=new AbortController();
    const session={sourceKind:'browser',loaded:true,source:'https://demo.invalid/',rows:1,
      revision:4,capabilities:{ticketDetails:false},profile:{active:'user'}};
    const operations=[];
    const fail=()=>{throw Error('unexpected');};
    let stored;
    const api={call:async (op,a)=>{
      if(a.revision!==4)fail();
      operations.push(op);
      if(op==='pilot.calls' && a.q==='Site 1')return {matches:[
        {id:'42',rowIndex:0,title:'Exemple <em>texte</em>',person:'Exemple',site:'Site 1'}
      ],closed:[]};
      if(op==='pilot.notes' && a.payload.action==='report' && a.payload.ticket===42 &&
          a.payload.lines[0].text==='Exemple' && a.payload.lines[0].include) return {text:'Exemple',ticket:42,pending:[]};
      if(op==='pilot.draft' && a.payload.ticket===42 && a.payload.visibility==='call') {
        if(a.action==='load')return null;
        if(a.action==='save'&&a.payload.expected===0){
          stored=a.payload.text;return {...a.payload,version:1};
        }
      }
      if(op==='pilot.review' && a.text==='Exemple')return {tips:['Exercice'],promises:[],unfilled:[]};
      fail();
    }};
    const palette=createCommandPalette({api,navigate:fail,notify:fail,getPageSignal:()=>page.signal,
      getState:()=>({session}),getCommands:()=>({ticketLookup:false})});
    const options=()=>[...document.querySelectorAll('.command-palette-option')];
    const top=()=>[...document.querySelectorAll('dialog[open]')].at(-1);
    const tick=()=>new Promise(resolve=>setTimeout(resolve,0));
    const click=async name=>{
      window.pilotDeskCheck='at '+name;
      [...top().querySelectorAll('button')].find(b=>b.textContent.trim()===name).click();await tick();
    };
    if(!palette.open()||options().length)fail();
    palette.close();
    session.profile.active='tech';
    if(!palette.open()||options().length!==3)fail();
    options().find(e=>e.textContent.trim()==='Appel').click();
    await tick();
    top().querySelector('input').value='Site 1';
    await click('Chercher');
    if(top().querySelector('em')||!top().textContent.includes('<em>texte</em>'))fail();
    await click('Prendre des notes');
    top().querySelector('[aria-label="Observation 1"]').value='Exemple';
    await click('Prévisualiser');
    await click('Ajouter au brouillon #42');
    if(operations.includes('pilot.draft'))fail();
    await click('Ajouter');
    if(top().querySelector('textarea').value!=='Exemple')fail();
    await click('Conserver');
    if(stored!=='Exemple'||!top().textContent.includes('version 1'))fail();
    await click('Relire');
    if(!top().textContent.includes('Exercice'))fail();
    page.abort();
    if(top()||operations.join(',')!=='pilot.calls,pilot.notes,pilot.draft,pilot.draft,pilot.review')fail();
    window.pilotDeskCheck='ok';
  })().catch(()=>{window.pilotDeskCheck='failed '+window.pilotDeskCheck;});
  return true;
})()
