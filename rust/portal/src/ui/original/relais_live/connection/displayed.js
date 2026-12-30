// Read-only GLPI controller. Neither the URL nor the request context leaves
// this document. The caller accepts only an explicit absence or CSV bytes.
(async home=>{
 const visible=a=>a.getClientRects().length&&getComputedStyle(a).visibility==="visible"&&!a.closest('[hidden],[inert],[aria-disabled=true]');
 function select(){
  if(location.origin+location.pathname!==home+"front/ticket.php"||
     document.querySelector("input[type=password],form#login,[aria-busy=true]"))throw Error();
  const links=[];
  for(const a of document.querySelectorAll("a[href]")){
   if(!visible(a)||!/\bcsv\b/i.test([a.innerText,a.title,a.getAttribute("aria-label")].join(" ")))continue;
   const u=new URL(a.getAttribute("href"),document.baseURI);
   if(u.origin!==location.origin||u.username||u.password||u.hash||
      u.origin+u.pathname!==home+"front/report.dynamic.php")continue;
   const m=u.searchParams.getAll("display_type");
   if(m.length!==1||!/^-[1-9]\d*$/.test(m[0]))continue;
   // Only search criteria and declarative display options are allowed.
   const seen=new Set();
   for(const [k,v] of u.searchParams){
    if(!/^(?:display_type|item_type|itemtype|start|sort|order|is_deleted|as_map|(?:meta)?criteria(?:\[(?:\d+|link|field|searchtype|value|criteria|itemtype|meta)\])+)$/.test(k)
        ||seen.has(k)||v.length>2048||/[\0\r\n]/.test(v)
        ||(/^(?:item_type|itemtype)$/.test(k)&&v!=="Ticket")
        ||(k==="start"&&v!=="0"))throw Error();
    seen.add(k);
   }
   if(u.href.length>16384||links.length)throw Error();
   links.push(u.href);
  }
  return links[0];
 }
 const stop=new AbortController(),timer=setTimeout(()=>stop.abort(),15000);
 try{
  const path=select();
  if(!path)return {absent:true};
  const r=await fetch(path,{method:"GET",credentials:"same-origin",mode:"same-origin",
   redirect:"error",cache:"no-store",referrerPolicy:"no-referrer",signal:stop.signal});
  if(r.status!==200||r.redirected||r.url!==path||!r.body||
     !/^(?:text\/(?:csv|plain|tab-separated-values)|application\/(?:csv|octet-stream|vnd\.ms-excel))(?:;|$)/i.test(r.headers.get("content-type")||""))return null;
  const max=1048576;
  if(Number(r.headers.get("content-length"))>max)return null;
  const reader=r.body.getReader(),blocks=[];
  let n=0;
  for(;;){
   const {done,value}=await reader.read();
   if(done)break;
   n+=value.length;
   if(n>max)return null;
   for(let i=0;i<value.length;i+=16384)blocks.push(String.fromCharCode(...value.subarray(i,i+16384)));
  }
  return n&&select()===path?{csv:btoa(blocks.join(""))}:null;
 }catch{return null}
 finally{clearTimeout(timer);stop.abort()}
})(__HOME__)
