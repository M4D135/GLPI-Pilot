
// The three panes share the existing list, reader and journal. Resizing keeps
// the form nodes and their event handlers alive, even across a narrow layout.
import {icon as paneIcon} from '../ui.js';
export function ticketPanes(ctx,shell,list,detail,heading,refresh){
  const area=ctx.root.closest('#content'),query='(min-width:1200px) and (min-height:720px)';
  let view=window,media=view.matchMedia(query);
  for(const item of heading.querySelectorAll('button'))if(!item.title)item.title=item.textContent;
  function nameButtons(root){
    for(const item of root?.querySelectorAll('button')||[]){
      const label=item.textContent.trim();
      if(!label)continue;
      if(!item.title)item.title=label;
      if(!item.hasAttribute('aria-label'))item.setAttribute('aria-label',label)
    }
  }
  const sections=['list','case','events'];
  const caption=(part,name,glyph)=>{
    const toggle=button('Agrandir',()=>zoom(single===part?'':part),{icon:'copy',title:'Agrandir '+name,
      attributes:{'aria-label':'Agrandir '+name}});
    const title='Détacher en lecture seule · '+name;
    const detach=button('Détacher',()=>shell.dispatchEvent(new CustomEvent('pilot:detach',{detail:part,bubbles:true})),
      {icon:'external',title,attributes:{'aria-label':title}});
    const node=el('div',{class:'gp-caption',dataset:{part}},paneIcon(glyph),el('span',{text:name}),detach,toggle);
    shell.append(node);return node
  };
  const labels=[caption('list','Tickets','ticket'),caption('case','Fiche du ticket','clipboard'),caption('events','Suivi du ticket','log')];
  let wide=false, focus='list',single='',last='',drag;
  const target=e=>e.target.closest('.gp-caption')?.dataset.part||
    (list.contains(e.target)||heading.contains(e.target)?'list':e.target.closest('.gp-events')?'events':detail.contains(e.target)?'case':'');
  function activate(part){if(part)shell.dataset.pane=focus=part}
  function zoom(part){
    if(!wide)return;
    last=single;single=part;apply()
  }
  function apply(){
    shell.dataset.zoom=single;
    if(single)activate(single);
    for(const node of labels){
      const item=node.lastElementChild, expanded=node.dataset.part===single;
      item.title=expanded?'Rétablir le trio':'Agrandir '+node.firstElementChild.nextElementSibling.textContent;
      item.setAttribute('aria-label',item.title)
    }
  }
  const save=patch=>shell.dispatchEvent(new CustomEvent('pilot:configure',{bubbles:true,detail:patch}));
  function divider(horizontal,name){
    const axis=horizontal?'y':'x',key=horizontal?'--gp-y':'--gp-x';
    const node=el('div',{class:'gp-divider',role:'separator',tabIndex:0,
      'aria-label':name,'aria-orientation':horizontal?'horizontal':'vertical','aria-valuemin':'35','aria-valuemax':'65','aria-valuenow':'50'});
    const set=value=>{
      value=Math.max(35,Math.min(65,Math.round(value)));
      node.setAttribute('aria-valuenow',value);shell.style.setProperty(key,value+'%')
    };
    const store=()=>save({[axis]:Number(node.getAttribute('aria-valuenow'))});
    node.addEventListener('keydown',e=>{
      const delta=(horizontal?{ArrowUp:-2,ArrowDown:2}:{ArrowLeft:-2,ArrowRight:2})[e.key];
      if(!delta&&!['Home','End','Enter'].includes(e.key))return;
      e.preventDefault();e.stopPropagation();set(delta?Number(node.getAttribute('aria-valuenow'))+delta:e.key==='Home'?35:e.key==='End'?65:50);store()
    });
    node.addEventListener('pointerdown',e=>{
      if(drag||e.button!==0)return;
      node.setPointerCapture(e.pointerId);
      drag={node,id:e.pointerId,cancel:()=>set(Number(drag.start)),start:node.getAttribute('aria-valuenow')};
    });
    node.addEventListener('pointermove',e=>{
      if(drag?.node!==node||drag.id!==e.pointerId)return;
      const box=shell.getBoundingClientRect();
      set(100*((horizontal?e.clientY:e.clientX)-box[axis])/(horizontal?box.height:box.width))
    });
    node.addEventListener('pointerup',e=>{if(drag?.node===node&&drag.id===e.pointerId){drag=null;store()}});
    node.addEventListener('lostpointercapture',()=>{if(drag?.node===node)cancel()});
    node.addEventListener('dblclick',()=>{set(50);store()});shell.append(node);return set
  }
  const setX=divider(false,'Largeur de la colonne gauche'),setY=divider(true,'Hauteur du volet supérieur');
  let order=sections,move;
  function paint(e){
    const frame=e.detail;if(!frame)return;
    order=frame.panes;setX(frame.x);setY(frame.y);
    for(const [i,part] of order.entries()){
      const slot=['left','top','bottom'][i];
      shell.style.setProperty('--'+part+'-body','var(--'+slot+'-body)');
      shell.style.setProperty('--'+part+'-bar','var(--'+slot+'-bar)');
      shell.dataset[part+'Position']=slot;
    }
  }
  area?.addEventListener('pilot:frame',paint);paint({detail:area?.pilotFrame});
  function swap(a,b){
    if(a!==b&&sections.includes(a)&&sections.includes(b))save({panes:order.map(k=>k===a?b:k===b?a:k)})
  }
  for(const label of labels){
    const part=label.dataset.part;
    label.tabIndex=0;
    label.title='Glisser le titre ou utiliser Alt et les flèches pour déplacer ce volet';
    label.addEventListener('keydown',e=>{
      if(!wide||single||e.target!==label)return;
      const idx=order.indexOf(part);
      const next=({ArrowLeft:(idx+2)%3,ArrowRight:(idx+1)%3,ArrowUp:(idx+2)%3,ArrowDown:(idx+1)%3,Home:0,End:2})[e.key];
      if(next===undefined)return;
      e.preventDefault();e.stopPropagation();
      if(e.altKey)swap(part,order[next]);else labels.find(n=>n.dataset.part===order[next]).focus()
    });
    label.addEventListener('pointerdown',e=>{
      if(!wide||single||e.button!==0||e.target.closest('button'))return;
      move={part,x:e.clientX,y:e.clientY,id:e.pointerId};
      label.setPointerCapture(e.pointerId)
    });
    label.addEventListener('pointermove',e=>{
      if(!move||move.id!==e.pointerId||Math.hypot(e.clientX-move.x,e.clientY-move.y)<7)return;
      const under=shell.ownerDocument.elementFromPoint(e.clientX,e.clientY);
      move.to=under&&shell.contains(under)?target({target:under}):null;
      shell.dataset.drop=move.to||''
    });
    label.addEventListener('pointerup',e=>{
      if(!move||move.id!==e.pointerId)return;
      const {part,to}=move;cancel();if(to)swap(part,to)
    });
    label.addEventListener('lostpointercapture',()=>{if(move)cancel()});
  }
  function cancel(){move=null;delete shell.dataset.drop;if(drag){drag.cancel();drag=null}}
  function keys(e){
    if(!wide||shell.ownerDocument.querySelector('dialog[open]'))return;
    if(e.key==='Escape'&&(drag||move)){e.preventDefault();cancel()}
    else if(e.altKey&&e.key.toLowerCase()==='r'){e.preventDefault();zoom('')}
    else if(e.altKey&&e.key.toLowerCase()==='z'){e.preventDefault();zoom(last)}
  }
  const trip=e=>{if(wide)zoom(e.detail==='trio'?'':focus)};
  shell.addEventListener('focusin',e=>{if(wide&&!e.target.matches('h2'))activate(target(e))});
  let swallow;
  shell.addEventListener('pointerdown',e=>{
    swallow=null;const part=target(e);
    if(wide&&part&&part!==focus&&e.button===0){
      swallow=part;e.preventDefault();if(!e.target.closest('.gp-caption'))e.stopImmediatePropagation();activate(part)
    }
  },true);
  shell.addEventListener('contextmenu',e=>{
    const part=target(e);
    if(wide&&part&&part!==focus){e.stopImmediatePropagation();e.preventDefault();activate(part)}
  },true);
  shell.addEventListener('click',e=>{
    if(wide&&swallow&&e.detail&&target(e)===swallow){e.stopImmediatePropagation();e.preventDefault()}
    swallow=null
  },true);
  function listen(){
    view.addEventListener('keydown',keys,true);
    view.addEventListener('blur',cancel);
    media.addEventListener('change',refresh)
  }
  function stop(){
    media.removeEventListener('change',refresh);
    view.removeEventListener('keydown',keys,true);view.removeEventListener('blur',cancel)
  }
  function transfer(){
    const next=shell.ownerDocument.defaultView;
    if(!next||next===view)return;
    cancel();stop();view=next;media=view.matchMedia(query);listen();refresh()
  }
  listen();area?.addEventListener('pilot:document',transfer);
  shell.addEventListener('pilot:ticket-layout',trip);
  const split=new MutationObserver(()=>{if(wide!==!!(shell.classList.contains('has-detail')&&media.matches&&!area?.dataset.split))refresh()});
  if(area)split.observe(area,{attributes:true,attributeFilter:['data-split']});
  const context=ctx.root.closest('.shell')?.querySelector('.gp-context');
  function reset(){
    cancel();single=last='';activate('list');if(context){context.hidden=true;context.textContent=''}
  }
  return {
    layout(open){
      wide=!!(open&&media.matches&&!area?.dataset.split);
      shell.classList.toggle('gp-trio',wide);
      if(!open)reset();
      if(wide)apply();else cancel();
      return wide
    },
    nameButtons,
    opened(text,changed=false){
      nameButtons(list.querySelector('.tickets-search-rail'));
      if(context){context.textContent=text;context.hidden=false}
      if(wide&&!changed){if(single==='list')zoom('');activate('list')}
    },
    dispose(){
      area?.removeEventListener('pilot:frame',paint);split.disconnect();area?.removeEventListener('pilot:document',transfer);
      stop();reset()
    }
  }
}
