// Isolated native fixture. Keep references in the parent and check object
// identity, focusable controls and the return path across document adoption.
(()=>{
 const ids=['home','records','interventions','pilot','data','settings'];
 const views=new Map();let visited=0,activated=0;
 const one=s=>document.querySelector(s);
 const active=()=>one('.gp-tabs [data-tab][aria-current]')?.dataset.tab;
 const key=(doc,k,shiftKey=false)=>doc.dispatchEvent(new KeyboardEvent('keydown',{key:k,altKey:true,shiftKey,bubbles:true,cancelable:true}));
 let n=0,root,input,doc,control,initial,visibleSince,stage,editor;
 const method=()=>(n+Math.floor(n/6))%3;
 window.tabFixture={
  next(){
    const id=ids[n%6];
    if(active()!==id){one('.nav-item[data-page="'+id+'"]')?.click();return false}
    return true
  },
  loaded(){
    return active()===ids[n%6]&&!one('dialog[open],#content[aria-busy]')&&!!one('#content>.page-content[data-page="'+active()+'"]')
  },
  open(){
    if(!this.loaded()||!navigator.userActivation.isActive)return false;
    visibleSince=0;stage='start';root=one('#content>.page-content');
    input=document.createElement('input');input.setAttribute('aria-label','Contrôle de saisie fictif');input.value='avant';
    input.hidden=true;root.append(input);
    control=active()==='data'?root.querySelector('input[name=portalUrl]'):null;
    initial=control?.value;
    if(method()===0){key(document,'D',true);return true}
    if(method()===1)one('.gp-arrange').click();
    else one('.gp-tabs [aria-current]').nextElementSibling.click();
    const button=one('.gp-popup [data-interactive]');
    button?.click();return !!button
  },
  moved(){
    doc=root.ownerDocument;stage='transfer';
    if(doc===document||!one('.gp-return')||!doc.querySelector('.gp-window-title button'))return false;
    stage='content';if(!root.isConnected||!root.getClientRects().length||input.value!=='avant'||!root.contains(input))return false;
    stage='style';if(doc.defaultView.location.href!=='about:blank'||doc.defaultView.getComputedStyle(doc.querySelector('.gp-window-title')).display!=='flex')return false;
    stage='paint';
    if(n<6){
      visibleSince ||= performance.now();
      if(performance.now()-visibleSince<1100)return false;
      const style=doc.defaultView.getComputedStyle(root);
      if(style.filter!=='none'&&style.filter!=='blur(0px)')return false
    }
    if(active()==='data'){
      stage='form';if(!control||control.ownerDocument!==doc)return false;
      control.value='https://test.invalid/';
    }
    stage='return';input.value='après';input.setSelectionRange(1,3);
    return true
  },
  keep(){
    if(!this.moved())return false;
    const id=active();
    views.set(id,{root,input,doc,control,initial});
    input.value=id;
    n++;
    return true
  },
  six(){
    if(views.size!==6||new Set([...views.values()].map(v=>v.doc)).size!==6)return false;
    for(const [id,v] of views){
      if(v.doc===document||v.doc.defaultView?.closed||v.root.ownerDocument!==v.doc||!v.root.isConnected||v.input.value!==id)return false;
      v.input.value=id+'-six';
      if(v.control)v.control.value='https://six.invalid/';
      if(id==='settings'){
        const search=v.root.querySelector('#cfg-search');
        if(!search)return false;
        search.value='écran';search.dispatchEvent(new Event('input',{bubbles:true}))
      }
    }
    return true
  },
  activate(){
    const tab=one('.gp-tabs [data-tab="'+ids[activated]+'"]');
    if(!tab?.querySelector('.gp-out'))return false;
    tab.click();activated++;return true
  },
  intact(){
    return views.size===6&&[...views.entries()].every(([id,v])=>v.root.isConnected&&
      v.root.ownerDocument===v.doc&&v.input.value===id+'-six'&&!v.doc.defaultView.closed)
  },
  five(){
    for(const [id,v] of views){
      if(id==='data'){
        if(v.root.ownerDocument!==document||v.control.value!=='https://six.invalid/')return false
      }else if(v.root.ownerDocument!==v.doc||!v.root.isConnected||v.input.value!==id+'-six')return false
    }
    return true
  },
  reunite(){key(document,'r')},
  allBack(){return [...views.values()].every(v=>v.root.ownerDocument===document)},
  visitSaved(){one('.nav-item[data-page="'+ids[visited]+'"]').click()},
  saved(){
    const id=ids[visited],v=views.get(id);
    if(active()!==id||v.root!==one('#content>.page-content')||v.input.value!==id+'-six')return false;
    if(v.control){if(v.control.value!=='https://six.invalid/')return false;v.control.value=v.initial}
    if(id==='settings'){
      const search=v.root.querySelector('#cfg-search');
      if(search?.value!=='écran')return false;
      search.value='';search.dispatchEvent(new Event('input',{bubbles:true}))
    }
    v.input.remove();visited++;return true
  },
  finished(){if(visited!==6)return false;views.clear();return true},
  masked(){return this.allBack()&&!!one('dialog.gp-lock[open]')},
  typeInOwner(){
    key(document,'p');
    editor=one('.gp-form input[name=x]');
    if(!editor)return false;
    editor.focus();editor.value='41';
    return document.activeElement===editor
  },
  recall(){
    if(n===29)one('.gp-message button').click();
    else if(method()===1)key(doc,'r');
    else doc.querySelector('.gp-window-title button').click()
  },
  returned(){
    if(one('.gp-return')||!root.isConnected||root!==one('#content>.page-content')||input.value!=='après'||!root.contains(input))return false;
    if(n===29&&!one('dialog.gp-lock[open]'))return false;
    if(editor){
      stage='owner';
      if(document.activeElement!==editor||editor.value!=='41')return false;
      document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}));
      editor=null
    }
    if(control){
      if(control.ownerDocument!==document||control.value!=='https://test.invalid/')return false;
      control.value=initial;
    }
    input.remove();n++;
    if(n===30)one('.gp-lock button').click();
    return true
  },
  state(){return [n,active(),stage,!!one('dialog[open]'),!!one('.gp-return'),!!root&&root.ownerDocument!==document,!!root?.isConnected,!!one('#content[aria-busy]')]}
 };
 return true
})()
