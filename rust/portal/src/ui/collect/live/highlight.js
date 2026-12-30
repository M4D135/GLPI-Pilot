// DOM adapter from BrowserRelaisLive.HighlightRelaisAsync (06d3832).
({id,kind,author,date,anchor,quote,paint}) => {
  const ids = new URL(location.href).searchParams.getAll('id');
  if (ids.length!==1 || ids[0]!==id) return 0;
  const flat = x => x.replace(/\s+/g,' ').trim();
  const item = '.h_item,.timeline-item,[data-timeline-item]';
  const roots = [...document.querySelectorAll(item)].filter(e=>!e.parentElement.closest(item));
  const candidates = [];
  for (const root of roots) {
    const container=root.querySelector('.h_content,.timeline-content,.timeline-item-content')||root;
    const signature=[container.className,root.className,root.dataset.itemtype,root.dataset.type].join(' ');
    if (kind==='Solution'&&!/solution/i.test(signature) || kind==='Suivi'&&!/followup/i.test(signature) ||
        kind==='Tâche'&&!/task/i.test(signature) || kind==='Description initiale'&&!/ITILContent|original-description/i.test(signature)) continue;
    if (date && flat(root.querySelector('.h_date,time,.timeline-date,[data-timeline-date]')?.innerText||'')!==flat(date)) continue;
    if (author && flat((root.querySelector('.h_user_name,.timeline-author,[data-timeline-author]')||root.querySelector('.h_user'))?.innerText||'').replace(/^Picture\s*/i,'')!==flat(author)) continue;
    candidates.push(container.querySelector('.rich_text_container,.timeline-item-content,.item_content,.timeline-content-body')||container);
  }
  if (!kind) candidates.push(...document.querySelectorAll('h1,td:not(.h_content),.form-field'));
  let chosen=null;
  for (const root of candidates) {
    if (!root.getClientRects().length || (!kind && root.closest(item) && !root.matches('.rich_text_container,.timeline-item-content,.item_content,.timeline-content-body'))) continue;
    let text='', pending=false;
    const map=[];
    function walk(n) {
      if(n.nodeType===3){
        for(let i=0;i<n.data.length;i++){
          if(/\s/.test(n.data[i])) { pending=true; continue; }
          if(pending&&text){text+=' ';map.push(null);}
          pending=false; text+=n.data[i];map.push([n,i]);
        }
        return;
      }
      if(n.nodeType!==1||n.matches('script,style,input,select,textarea,button,[contenteditable=true],[hidden],[aria-hidden=true],.h_controls,.read_more,.edit_item_content,.timeline_form'))return;
      const style=getComputedStyle(n);
      if(style.display==='none'||style.visibility==='hidden')return;
      const block=/^(?:BR|P|DIV|SECTION|ARTICLE|LI|DT|DD|TR|H[1-6])$/.test(n.tagName);
      if(block)pending=true;
      for(const child of n.childNodes)walk(child);
      if(block)pending=true;
    }
    walk(root);
    const full=flat(anchor), wanted=flat(quote), at=text.indexOf(wanted);
    if(!wanted||!full||!text.includes(full)||at<0||!full.includes(wanted))continue;
    if(kind&&text!==full&&!(anchor.length>=800&&text.startsWith(full)))continue;
    if(chosen||text.indexOf(wanted,at+1)>=0)return 2;
    const start=map[at],end=map[at+wanted.length-1];
    if(!start||!end)return 0;
    chosen=document.createRange();
    chosen.setStart(start[0],start[1]);chosen.setEnd(end[0],end[1]+1);
  }
  if(!chosen||!chosen.getClientRects().length)return 0;
  if(paint){
    const selection=window.getSelection();
    selection.removeAllRanges();selection.addRange(chosen);
    chosen.startContainer.parentElement.scrollIntoView({block:'center'});
    const rect=chosen.getBoundingClientRect();
    if(rect.top<0||rect.top>innerHeight)window.scrollBy(0,rect.top-innerHeight/3);
  }
  return 1;
}
