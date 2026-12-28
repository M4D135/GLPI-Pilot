// DOM adapter for the plain-text GLPI creation form. Never export the CSRF
// value. No submit event, navigation, retry or automatic POST redirect.
async (url, draft, receipt) => {
  const values = (root,name) => [...root.querySelectorAll('[name="'+name+'"]')];
  const one = a => a.length===1 ? a[0] : null;
  const scope = root => ['newprofile','active_entity'].map(name=>one(values(root,name))?.value);
  const visible = e => e && e.getClientRects().length && !e.closest('[hidden],[aria-hidden=true]') &&
                              getComputedStyle(e).visibility!=='hidden';
  const options = {mode:'same-origin',credentials:'same-origin',cache:'no-store',redirect:'manual',
                   signal:AbortSignal.timeout(18000)};
  const read = async response => {
    if (!response.ok || !response.headers.get('content-type')?.includes('text/html')) throw Error();
    const reader=response.body.getReader(), decoder=new TextDecoder();
    let size=0, html='';
    for (;;) {
      const chunk=await reader.read();
      if (chunk.done) break;
      size+=chunk.value.length;
      if(size>2097152){await reader.cancel();throw Error();}
      html+=decoder.decode(chunk.value,{stream:true});
    }
    const root=document.createElement('template');
    root.innerHTML=html+decoder.decode();
    if(root.content.querySelector('input[type=password],form#login')) throw Error();
    return root.content;
  };
  if(location.href!==url || document.querySelector('input[type=password],form#login')) return null;
  if (receipt) {
    const target=url+'?id='+receipt;
    const response=await fetch(target,options);
    if(response.url!==target) return false;
    const root=await read(response);
    if (JSON.stringify(scope(root))!==JSON.stringify(draft.state.scope)) return false;
    const form=one([...root.querySelectorAll('form#itil-form,form[name=form]')]);
    if(!form || one(values(form,'id'))?.value!==receipt) return false;
    const title=one(values(form,'name')), content=one(values(form,'content'));
    return title?.value===draft.title && content?.tagName==='TEXTAREA' &&
        content.value.replace(/\r\n/g,'\n')===draft.body;
  }
  const native=(form,key)=>Object.getOwnPropertyDescriptor(HTMLFormElement.prototype,key).get.call(form);
  const candidates=[...document.forms].filter(f=>[...native(f,'elements')].some(e=>e.name==='content'));
  const form=one(candidates);
  if(!form || native(form,'action')!==url || native(form,'method')!=='post' ||
     !['','_self'].includes(native(form,'target')) || form.querySelector('[aria-busy=true]') ||
     form.matches('[aria-busy=true]') || document.readyState!=='complete') return null;
  const elements=[...native(form,'elements')].filter(e=>e.name && !e.matches(':disabled'));
  const control=n=>one(elements.filter(e=>e.name===n));
  const title=control('name'),body=control('content'),button=control('add'),csrf=control('_glpi_csrf_token');
  if(!visible(title)||!visible(body)||!visible(button)||title.readOnly||body.readOnly||
    !title.matches('input[type=text],input:not([type]),textarea')||body.tagName!=='TEXTAREA'||
    button.type!=='submit'||button.matches('[formaction],[formmethod],[formtarget],[formenctype],[formnovalidate],[aria-disabled=true]')||
    csrf?.type!=='hidden'||!csrf.value.trim()||form.querySelector('input[type=file]')?.files.length||
    [...native(form,'elements')].some(e=>!e.name&&e.willValidate&&!e.validity.valid)) return null;
  const fields=[], payload=new FormData();
  for(const e of elements) {
    if(e.form!==form || !['INPUT','TEXTAREA','SELECT','BUTTON'].includes(e.tagName))return null;
    if(e===csrf){payload.append(e.name,e.value);continue;}
    if(/token|password|secret|authentic|nonce|credential|api.?key/i.test(e.name))return null;
    if(e===title||e===body){
      if(draft){
        const copy=e.cloneNode(true), text=e===title?draft.title:draft.body;
        copy.value=text;
        if(!copy.validity.valid||copy.value!==text || (copy.minLength>=0&&text.length<copy.minLength))return null;
        payload.append(e.name,text);
      }
      continue;
    }
    if(e.type==='file'){if(e.files.length||e.required)return null;continue;}
    if(['button','reset'].includes(e.type))continue;
    if(e.type==='submit'&&e!==button || e.willValidate&&!e.validity.valid ||
       e.matches('[aria-required=true]')&&!e.value || e.type==='password')return null;
    if(['checkbox','radio'].includes(e.type)&&!e.checked)continue;
    if(e.tagName==='SELECT'){
      if(!e.selectedOptions.length && (e.required||e.matches('[aria-required=true]')))return null;
      for(const o of e.selectedOptions){
        if(o.matches(':disabled')||o.hidden)return null;
        fields.push([e.name,o.value,o.label]); payload.append(e.name,o.value);
      }
    } else {
      fields.push([e.name,e.value,'']);payload.append(e.name,e.value);
    }
  }
  const notices=root=>[...new Set([...root.querySelectorAll('.alert-success a[href],.toast.bg-success a[href],.info_msg [id^="message_after_redirect_"] a[href]')]
    .map(a=>new URL(a.getAttribute('href'),url).href).filter(s=>s.startsWith(url+'?id=')))];
  const state={scope:scope(document),fields,title:title.value,body:body.value,titleMax:title.maxLength,bodyMax:body.maxLength,seen:notices(document)};
  if(!draft)return state;
  if(Object.keys(state).some(k=>JSON.stringify(state[k])!==JSON.stringify(draft.state[k])) || location.href!==url) return null;
  const posted=await fetch(url,{...options,method:'POST',body:payload});
  const links=notices(await read(posted)).filter(s=>!state.seen.includes(s));
  return one(links);
}
