// Isolated native fixture. Keep references in the parent and check object
// identity, focusable controls and the return path across document adoption.
(()=>{
 const ids=['home','records','interventions','pilot','data','settings'];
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
