// Small previews of every animation offered in transitions.html. Only a mock-up.
// Windows are plain boxes; the sign is the same ring of rays as in the program, simplified.
// Where an animation already lives in a real mock-up, the preview is a live piece of that page.
(()=>{
const W=360,H=220,EASE='cubic-bezier(.4,0,.2,1)';
const dark=()=>matchMedia('(prefers-color-scheme:dark)').matches;
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const css=`
.pv{position:relative;width:${W}px;height:${H}px;overflow:hidden;border-radius:10px;background:light-dark(#d5dade,#2c2f33);font:11px/1.3 "Segoe UI Variable Text","Segoe UI",sans-serif;color:light-dark(#171513,#f6f3ef);transform-origin:0 0}
.pv *{box-sizing:border-box}
.pv .w{position:absolute;background:light-dark(#fbfaf8,#1d1c1b);border:1px solid light-dark(#17151326,#ffffff2a);border-radius:8px;box-shadow:0 6px 18px #0004;overflow:hidden}
.pv .w>.t{height:18px;padding:2px 8px;font-weight:600;font-size:10px;border-bottom:1px solid light-dark(#17151318,#ffffff18);white-space:nowrap;overflow:hidden}
.pv .ln{position:absolute;height:5px;border-radius:3px;background:light-dark(#17151322,#ffffff26)}
.pv .row{position:absolute;left:6px;right:6px;height:24px;border-radius:5px;display:flex;align-items:center;gap:6px;padding:0 4px}
.pv .row canvas{flex:none}.pv .row i{display:block;height:5px;border-radius:3px;background:light-dark(#17151330,#ffffff30)}
.pv .row.hi{background:light-dark(#2b46c41c,#9db0ff2a)}
.pv .btn{position:absolute;border-radius:6px;background:light-dark(#2b46c4,#9db0ff);color:light-dark(#fff,#0c1433);font-weight:600;font-size:10px;display:grid;place-items:center}
.pv .bar{position:absolute;left:0;right:0;bottom:0;height:22px;background:light-dark(#f3f4f5,#1b1c1e);display:flex;align-items:center;justify-content:center;gap:6px}
.pv .bar b{width:14px;height:14px;border-radius:4px;background:light-dark(#17151322,#ffffff26)}
.pv .dot{position:absolute;width:7px;height:7px;border-radius:50%;background:light-dark(#d1242f,#ff6b6b)}
.pv .msg{position:absolute;padding:4px 8px;border-radius:6px;background:light-dark(#fff,#2a2827);border:1px solid light-dark(#17151322,#ffffff24);box-shadow:0 4px 12px #0003;font-size:10px;white-space:nowrap}
.pv .tl{position:absolute;height:3px;border-radius:2px;background:light-dark(#2b46c4,#9db0ff)}
.pv canvas.s{position:absolute}
.pv iframe{border:0;transform-origin:0 0;position:absolute;left:0;top:0;background:transparent}
`;
document.head.append(Object.assign(document.createElement('style'),{textContent:css}));

// The sign: 24 rays on a ring with three crests and a tail. k: 0 rays … 1 dots on a tighter ring. prog: share drawn as loading.
function paintSign(c,{k=0,alpha=1,prog=null}={}){
 const g=c.getContext('2d'),n=c.width,r=n/2/1.45,dk=dark(),A=dk?[157,176,255]:[43,70,196],B=dk?[99,214,214]:[0,128,140];
 g.clearRect(0,0,n,n);g.lineCap='round';const ring=1-.4*k;
 for(let i=0;i<24;i++){const a=2*Math.PI*i/24,crest=Math.pow(.5+.5*Math.cos(3*a),1.3),len=(.15+.19*crest)*(1-k),p=.5+.5*Math.sin(a);
  const col=`rgb(${A.map((x,j)=>Math.round(x+(B[j]-x)*p))})`;const on=prog==null||i/24<prog;
  g.globalAlpha=alpha*(on?1:.3);g.strokeStyle=col;g.lineWidth=Math.max(1.4,n*.045);
  const m=.86*ring,i0=m-len*.6,o0=m+len*.4;g.beginPath();g.moveTo(n/2+Math.sin(a)*i0*r,n/2-Math.cos(a)*i0*r);g.lineTo(n/2+Math.sin(a)*(o0+.001)*r,n/2-Math.cos(a)*(o0+.001)*r);g.stroke()}
 const T=2*Math.PI*15/24;g.globalAlpha=alpha*(k>.5?0:1);g.beginPath();g.moveTo(n/2+Math.sin(T)*1.1*r*ring,n/2-Math.cos(T)*1.1*r*ring);g.lineTo(n/2+Math.sin(T)*1.2*r*ring,n/2-Math.cos(T)*1.2*r*ring);g.stroke();g.globalAlpha=1;
}
const tween=(ms,f)=>new Promise(done=>{const t0=performance.now();const step=()=>{const p=Math.min(1,(performance.now()-t0)/ms);f(p<.5?2*p*p:1-Math.pow(-2*p+2,2)/2);if(p<1)requestAnimationFrame(step);else done()};step()});

// Stage helpers
function make(st){
 const add=(cls,s={},html='')=>{const e=document.createElement('div');e.className=cls;Object.assign(e.style,px(s));e.innerHTML=html;st.append(e);return e};
 const px=s=>Object.fromEntries(Object.entries(s).map(([k,v])=>[k,typeof v==='number'&&!['opacity','zIndex'].includes(k)?v+'px':v]));
 const win=(x,y,w,h,t='',lines=3)=>{const e=add('w',{left:x,top:y,width:w,height:h},`<div class="t">${t}</div>`);for(let i=0;i<lines;i++){const l=document.createElement('div');l.className='ln';Object.assign(l.style,{left:'8px',top:28+i*12+'px',width:(55+((i*37)%35))+'%'});e.append(l)}return e};
 const sign=(x,y,s,o={},parent=st)=>{const c=document.createElement('canvas');c.className='s';c.width=c.height=s*2;Object.assign(c.style,{left:x+'px',top:y+'px',width:s+'px',height:s+'px'});paintSign(c,o);parent.append(c);return c};
 const list=(x,y,w,h,t='Записи',rows=4)=>{const e=win(x,y,w,h,t,0),rs=[];for(let i=0;i<rows;i++){const r=document.createElement('div');r.className='row';r.style.top=24+i*28+'px';const c=document.createElement('canvas');c.width=c.height=36;c.style.cssText='width:18px;height:18px';paintSign(c);r.append(c);r.insertAdjacentHTML('beforeend',`<span style="flex:1;display:grid;gap:3px"><i style="width:${60+i*9}%"></i><i style="width:35%;opacity:.6"></i></span>`);e.append(r);rs.push({r,c})}return{e,rows:rs}};
 const btn=(x,y,w,h,t)=>add('btn',{left:x,top:y,width:w,height:h},t);
 const bar=()=>add('bar',{},'<b></b><b></b><b style="outline:2px solid light-dark(#2b46c4,#9db0ff)"></b><b></b>');
 const msg=(x,y,t)=>add('msg',{left:x,top:y},t);
 const go=(el,kf,ms,o={})=>el.animate(kf,{duration:ms,easing:EASE,fill:'forwards',...o}).finished;
 const rect=el=>{const a=el.getBoundingClientRect(),b=st.getBoundingClientRect(),s=b.width/W;return{x:(a.left-b.left)/s,y:(a.top-b.top)/s,w:a.width/s,h:a.height/s}};
 const box=(el,r)=>({left:r.x+'px',top:r.y+'px',width:r.w+'px',height:r.h+'px'});
 return{add,win,sign,list,btn,bar,msg,go,rect,box};
}
// Grow a window out of a small rect (a button or a sign): transform only, like the transparent overlay window in WPF.
const from=(el,r,f)=>{const x=parseFloat(el.style.left),y=parseFloat(el.style.top),w=parseFloat(el.style.width),h=parseFloat(el.style.height);return{transformOrigin:'0 0',transform:`translate(${r.x-x}px,${r.y-y}px) scale(${r.w/w},${r.h/h})`,opacity:f??1,borderRadius:'40%'}};
const full={transformOrigin:'0 0',transform:'none',opacity:1,borderRadius:'8px'};

async function iconLaunch(m,icon,where,title,to){
 let iconAt,btn;
 if(where.startsWith('jump')){m.bar();const menu=m.win(40,86,150,108,'Стенограф',0);menu.querySelector('.t').style.fontWeight=400;
  const y1=112,y2=136;m.add('ln',{left:72,top:y1+5,width:80});m.add('ln',{left:72,top:y2+5,width:60});btn=m.add('x',{position:'absolute',left:44,top:where==='jump'?y1-3:y2-3,width:140,height:20});iconAt={x:50,y:(where==='jump'?y1:y2)-2,w:14,h:14};
  for(const [k,y] of [['rec',y1],['list',y2]]){const c=document.createElement('canvas');c.width=c.height=56;Object.assign(c.style,{position:'absolute',left:'50px',top:y-2+'px',width:'14px',height:'14px'});RayIcons.draw(c,k,k,1);m.add('x').replaceWith(c);menu.parentElement.append(c);if(k===icon&&((where==='jump')===(k==='rec')))btn.icon=c}}
 else{const hub=m.win(236,40,112,150,'&nbsp;&nbsp;&nbsp;&nbsp;Пульт',0);m.sign(240,43,12);
  const rows=[['rec','Записать',72],['list','Записи',104]];
  if(where==='head'){const c=document.createElement('canvas');c.width=c.height=56;Object.assign(c.style,{position:'absolute',left:'326px',top:'42px',width:'14px',height:'14px'});RayIcons.draw(c,'gear','gear',1);hub.parentElement.append(c);btn=c;btn.icon=c;iconAt={x:326,y:42,w:14,h:14}}
  for(const [k,txt,y] of rows){const b=m.add('x',{position:'absolute',left:242,top:y,width:100,height:26,borderRadius:'6px',background:k==='rec'?'light-dark(#2b46c4,#9db0ff)':'transparent'});
   const c=document.createElement('canvas');c.width=c.height=56;Object.assign(c.style,{position:'absolute',left:'248px',top:y+6+'px',width:'14px',height:'14px'});RayIcons.draw(c,k,k,1,k==='rec'?{ink:matchMedia('(prefers-color-scheme:dark)').matches?[12,20,51]:[255,255,255]}:{});hub.parentElement.append(c);
   m.add('ln',{left:268,top:y+11,width:56,background:k==='rec'?'#fff8':''});
   if((where==='button'&&k==='rec')||(where==='button2'&&k==='list')){btn=b;btn.icon=c;iconAt={x:248,y:y+6,w:14,h:14}}}}
 await wait(500);
 btn.animate([{filter:'brightness(1)'},{filter:'brightness(1.5)'},{filter:'brightness(1)'}],{duration:240});
 // The icon itself grows a little and turns into the sign.
 const c=btn.icon,big=22,g=document.createElement('canvas');g.width=g.height=88;Object.assign(g.style,{position:'absolute',left:iconAt.x-(big-iconAt.w)/2+'px',top:iconAt.y-(big-iconAt.h)/2+'px',width:big+'px',height:big+'px',zIndex:5});
 c.style.visibility='hidden';c.parentElement.append(g);await RayIcons.morph(g,icon,'sign',320);
 const w=m.win(to.x,to.y,to.w,to.h,'&nbsp;&nbsp;&nbsp;&nbsp;'+title,4);w.style.zIndex=3;const r0=m.rect(btn);
 const land={x:to.x+5,y:to.y+3,w:12,h:12},gx=parseFloat(g.style.left),gy=parseFloat(g.style.top);
 await Promise.all([m.go(w,[from(w,r0,0),{opacity:1,offset:.3},full],480),m.go(g,[{transform:'none'},{transform:`translate(${land.x-gx}px,${land.y-gy}px) scale(${land.w/big})`,transformOrigin:'0 0'}],480)]);
 c.style.visibility='';
}
// Building blocks shared by several previews
async function unfold(m,w){ // the sign in the middle of a window goes to the timeline and the page appears
 const r=m.rect(w),s=m.sign(r.x+r.w/2-14,r.y+r.h/2-14,28);
 await wait(150);const tl=m.add('tl',{left:r.x+40,top:r.y+r.h-26,width:0});
 await Promise.all([m.go(s,[{transform:'none'},{transform:`translate(${-r.w/2+44}px,${r.h/2-40}px) scale(.55)`}],420),m.go(tl,[{width:'0px'},{width:r.w-80+'px'}],520,{delay:250})]);
 for(const l of w.querySelectorAll('.ln'))l.animate([{opacity:0},{opacity:1}],{duration:300,fill:'forwards'});
}
async function dots(c,back=false){await tween(560,p=>paintSign(c,{k:back?1-p:p,alpha:back?Math.min(1,p*2.2):Math.min(1,(1-p)*2.2)}))}

const P={
 instant:{t:'Сразу',run:async m=>{m.list(16,14,200,170);const w=m.win(150,40,190,150,'Новое окно');w.style.opacity=0;await wait(500);w.style.opacity=1}},
 fadeScale:{t:'Проявляется с увеличением 0,92 → 1',run:async m=>{m.list(16,14,200,170);const w=m.win(150,40,190,150,'Новое окно');await m.go(w,[{opacity:0,transform:'scale(.92)'},{opacity:1,transform:'none'}],350,{delay:300})}},
 system:{t:'Как у Windows',run:async m=>{m.list(16,14,200,170);const w=m.win(150,40,190,150,'Новое окно');await m.go(w,[{opacity:0,transform:'scale(.96) translateY(6px)'},{opacity:1,transform:'none'}],170,{delay:300,easing:'ease-out'})}},
 systemClose:{t:'Закрывается, как у Windows',run:async m=>{const w=m.win(80,30,200,150,'Записи');m.bar();await wait(400);await m.go(w,[{opacity:1,transform:'none'},{opacity:0,transform:'scale(.96)'}],170)}},
 systemMin:{t:'Свернуть, как у Windows',run:async m=>{const w=m.win(80,20,200,150,'Окно записи');m.bar();await wait(400);await m.go(w,[{opacity:1,transform:'none'},{opacity:0,transform:'translateY(70px) scale(.2)'}],260,{easing:'ease-in'})}},
 growFromButton:{t:'Вырастает из кнопки',run:async m=>{const hub=m.win(240,70,104,120,'Пульт',0);const b=m.btn(250,96,84,20,'Записать');const w=m.win(30,20,190,170,'Звонок');w.style.opacity=0;await wait(300);
  b.animate([{filter:'brightness(1)'},{filter:'brightness(1.4)'},{filter:'brightness(1)'}],{duration:250});await m.go(w,[from(w,m.rect(b),.6),full],460)}},
 slideUpTaskbar:{t:'Выезжает снизу от панели задач',run:async m=>{m.bar();const w=m.win(220,70,124,122,'Пульт',2);await m.go(w,[{opacity:0,transform:'translateY(40px)'},{opacity:1,transform:'none'}],320,{delay:250})}},
 flyoutUp:{t:'Всплывает снизу, как громкость Windows',run:async m=>{m.bar();const w=m.win(220,82,124,110,'Стенограф',2);await m.go(w,[{opacity:0,transform:'translateY(16px)'},{opacity:1,transform:'none'}],200,{delay:250,easing:'ease-out'})}},
 // An icon made of rays turns into the sign on the button, the sign flies into the new window's title bar.
 iconGear:{t:'Шестерёнка становится ромашкой и улетает в заголовок',run:m=>iconLaunch(m,'gear','head','Настройки',{x:16,y:14,w:300,h:192})},
 iconRec:{t:'Значок записи становится ромашкой и улетает в заголовок',run:m=>iconLaunch(m,'rec','button','Звонок',{x:20,y:16,w:180,h:190})},
 iconList:{t:'Значок списка становится ромашкой и улетает в заголовок',run:m=>iconLaunch(m,'list','button2','Записи',{x:14,y:14,w:200,h:190})},
 jumpRec:{t:'Значок в списке переходов становится ромашкой',run:m=>iconLaunch(m,'rec','jump','Звонок',{x:160,y:14,w:180,h:170})},
 jumpList:{t:'Значок списка в переходах становится ромашкой',run:m=>iconLaunch(m,'list','jump2','Записи',{x:150,y:14,w:200,h:170})},
 trayRise:{t:'Значок из трея поднимается в пульт',run:async m=>{m.bar();const t=m.sign(330,201,14);await wait(450);const w=m.win(222,64,126,128,'&nbsp;&nbsp;&nbsp;&nbsp;Стенограф',3);
  const s=m.sign(330,201,14);t.style.opacity=.25;
  await Promise.all([m.go(w,[from(w,{x:330,y:201,w:14,h:14},0),{opacity:1,offset:.35},{...full,borderRadius:'8px'}],460),m.go(s,[{transform:'none'},{transform:'translate(-50px,-80px) scale(1.7)',offset:.55},{transform:'translate(-102px,-135px) scale(.86)'}],460)]);
  await wait(700);await Promise.all([m.go(w,[full,{opacity:1,offset:.6},from(w,{x:330,y:201,w:14,h:14},0)],380),m.go(s,[{transform:'translate(-102px,-135px) scale(.86)'},{transform:'none'}],380)]);s.remove();t.style.opacity=1}},
 fadeInPlace:{t:'Проявляется на месте',run:async m=>{m.bar();const w=m.win(220,82,124,110,'Стенограф',2);await m.go(w,[{opacity:0},{opacity:1}],220,{delay:250})}},
 slideRight:{t:'Выезжает справа',run:async m=>{m.win(16,20,150,150,'Пульт');const w=m.win(120,20,224,176,'Настройки');await m.go(w,[{opacity:0,transform:'translateX(60px)'},{opacity:1,transform:'none'}],320,{delay:250})}},
 signToIcon:{t:'Знак становится значком пульта',run:async m=>{const d=m.win(70,20,220,170,'Скачивание моделей',0);const s=m.sign(155,75,50);await wait(500);
  const hub=m.win(250,96,100,100,'Пульт',2);hub.style.opacity=0;
  await Promise.all([m.go(s,[{transform:'none'},{transform:'translate(103px,33px) scale(.3)'}],560),m.go(d,[{opacity:1},{opacity:0}],400,{delay:150}),m.go(hub,[{opacity:0},{opacity:1}],300,{delay:300})])}},
 downloadFade:{t:'Окно скачивания гаснет, пульт проявляется',run:async m=>{const d=m.win(70,20,220,170,'Скачивание моделей',0);const s=m.sign(155,75,50);await wait(500);const hub=m.win(250,96,100,100,'Пульт',2);hub.style.opacity=0;
  await Promise.all([m.go(d,[{opacity:1},{opacity:0}],300),m.go(s,[{opacity:1},{opacity:0}],300),m.go(hub,[{opacity:0},{opacity:1}],300,{delay:200})])}},
 ringsToCall:{t:'Ромашка пульта становится кольцами звонка',run:async m=>{const hub=m.win(250,70,100,120,'Пульт',0);const s=m.sign(286,100,28);const w=m.win(30,20,200,176,'Звонок',0);w.style.opacity=0;await wait(300);
  const a=m.sign(286,100,28),b=s;await Promise.all([m.go(w,[{opacity:0},{opacity:1}],300),m.go(a,[{transform:'none'},{transform:'translate(-240px,-50px) scale(1.4)'}],520),m.go(b,[{transform:'none'},{transform:'translate(-110px,-50px) scale(1.4)'}],520)])}},
 ringsFly:{t:'Малые кольца уровня перелетают в большие',run:async m=>{const w=m.win(90,14,190,190,'Звонок',0);const a=m.sign(102,42,18),b=m.sign(102,72,18);m.add('ln',{left:126,top:49,width:130});m.add('ln',{left:126,top:79,width:130});
  await wait(500);for(const l of w.parentElement.querySelectorAll('.pv>.ln'))l.animate([{opacity:1},{opacity:0}],{duration:200,fill:'forwards'});
  await Promise.all([m.go(a,[{transform:'none'},{transform:'translate(4px,6px) scale(2.2)'}],520),m.go(b,[{transform:'none'},{transform:'translate(144px,-24px) scale(2.2)'}],520)]);m.add('ln',{left:100,top:120,width:120});m.add('ln',{left:120,top:140,width:140})}},
 crossfade:{t:'Смена затуханием',run:async m=>{const w=m.win(90,14,190,190,'Звонок',4);await wait(500);const ls=[...w.querySelectorAll('.ln')];await Promise.all(ls.map(l=>m.go(l,[{opacity:1},{opacity:0}],200)));m.sign(110,30,34);m.sign(226,30,34);for(const l of ls){l.style.top=parseFloat(l.style.top)+50+'px';m.go(l,[{opacity:0},{opacity:1}],250)}}},
 toStrip:{t:'Сжимается в полосу',run:async m=>{const w=m.win(140,20,200,180,'Звонок',4);await wait(500);await m.go(w,[m.box(w,{x:140,y:20,w:200,h:180}),{left:'60px',top:'8px',width:'240px',height:'26px',borderRadius:'14px'}],550)}},
 fromStrip:{t:'Полоса раскрывается в окно',run:async m=>{const w=m.win(60,8,240,26,'Звонок',4);w.style.borderRadius='14px';await wait(500);await m.go(w,[{left:'60px',top:'8px',width:'240px',height:'26px',borderRadius:'14px'},{left:'140px',top:'20px',width:'200px',height:'180px',borderRadius:'8px'}],550)}},
 dockSide:{t:'Звонок прилипает сбоку',run:async m=>{const c=m.win(150,20,190,176,'Звонок');await wait(400);const l=m.list(10,20,0,176);l.e.style.width='0px';
  await Promise.all([m.go(c,[{left:'150px'},{left:'210px',width:'140px'}],450),m.go(l.e,[{width:'0px',opacity:0},{width:'192px',opacity:1}],450)])}},
 stripOnRecords:{t:'Звонок уходит в полосу над «Записями»',run:async m=>{const c=m.win(150,20,190,176,'Звонок',4);await wait(400);const l=m.list(20,44,320,160);l.e.style.opacity=0;c.style.zIndex=2;
  await Promise.all([m.go(c,[{left:'150px',top:'20px',width:'190px',height:'176px'},{left:'70px',top:'8px',width:'220px',height:'26px',borderRadius:'14px'}],550),m.go(l.e,[{opacity:0},{opacity:1}],400,{delay:150})])}},
 raiseFlash:{t:'Окно звонка выходит вперёд, точка вспыхивает',run:async m=>{const c=m.win(150,30,190,170,'   Звонок',3);const d=m.add('dot',{left:158,top:36});const l=m.list(20,20,240,180);await wait(500);c.style.zIndex=3;d.style.zIndex=4;
  await Promise.all([m.go(c,[{transform:'scale(.98)'},{transform:'none'}],200),d.animate([{transform:'scale(1)'},{transform:'scale(2.2)'},{transform:'scale(1)'}],{duration:500,delay:150}).finished])}},
 stripExpand:{t:'Полоса раскрывается',run:async m=>P.fromStrip.run(m)},
 raise:{t:'Окно просто выходит вперёд',run:async m=>{const a=m.win(140,30,200,170,'Окно',3);const l=m.list(20,20,240,180);await wait(500);a.style.zIndex=3;await m.go(a,[{transform:'scale(.985)'},{transform:'none'}],180)}},
 saveRing:{t:'Кольцо сохранения',run:async m=>{const w=m.win(110,20,150,150,'Звонок',0);const s=m.sign(155,58,60,{prog:0});await tween(1400,p=>paintSign(s,{prog:p}))}},
 ringsDots:{t:'Кольца звонка гаснут в точки, потом сохранение',run:async m=>{const w=m.win(110,20,150,150,'Звонок',0);const a=m.sign(124,60,40),b=m.sign(206,60,40);await wait(300);await Promise.all([dots(a),dots(b)]);const s=m.sign(155,58,60,{prog:0});await tween(1000,p=>paintSign(s,{prog:p}))}},
 cardFly:{t:'Строка-карточка летит в список',run:async m=>{const l=m.list(14,20,190,180);const c=m.win(210,30,140,150,'Звонок',2);await wait(300);m.go(c,[{opacity:1},{opacity:0}],300);
  const card=m.msg(230,90,'Звонок: стенд, 4 мин');await m.go(card,[{transform:'none'},{transform:'translate(-200px,-56px)'}],700);card.remove();l.rows[0].r.classList.add('hi')}},
 saveToSign:{t:'Кольцо сохранения становится ромашкой и летит в строку',run:async m=>{const l=m.list(14,20,190,180);const c=m.win(210,30,140,150,'Звонок',0);const s=m.sign(258,80,44);await wait(300);m.go(c,[{opacity:1},{opacity:0}],400,{delay:200});
  await m.go(s,[{transform:'none'},{transform:'translate(-232px,-47px) scale(.41)'}],650);l.rows[0].r.classList.add('hi');s.remove();await wait(250);await unfold(m,l.e)}},
 toast:{t:'Без перелёта, сообщение «Звонок сохранён»',run:async m=>{m.list(14,20,330,180);const c=m.win(210,30,140,150,'Звонок',2);await wait(300);await m.go(c,[{opacity:1},{opacity:0}],300);const t=m.msg(200,170,'Звонок сохранён · Открыть');await m.go(t,[{opacity:0,transform:'translateY(6px)'},{opacity:1,transform:'none'}],250)}},
 growFromSign:{t:'Окно вырастает из ромашки, потом разворот',run:async m=>{const l=m.list(10,14,180,180);const r0=m.rect(l.rows[1].c);const w=m.win(110,30,230,170,'Запись',0);w.style.opacity=0;await wait(400);
  l.rows[1].c.style.opacity=0;const s=m.sign(r0.x,r0.y,r0.w);const end={x:110+115-14,y:30+85-14};
  await Promise.all([m.go(w,[from(w,r0,0),{...full,opacity:1}],520),m.go(s,[{transform:'none'},{transform:`translate(${end.x-r0.x}px,${end.y-r0.y}px) scale(${28/r0.w})`,transformOrigin:'0 0'}],520)]);s.remove();await unfold(m,w)}},
 signFlyFade:{t:'Окно проявляется, ромашка перелетает',run:async m=>{const l=m.list(10,14,180,180);const r0=m.rect(l.rows[1].c);const w=m.win(110,30,230,170,'Запись',3);await wait(400);l.rows[1].c.style.opacity=0;const s=m.sign(r0.x,r0.y,r0.w);
  await Promise.all([m.go(w,[{opacity:0},{opacity:1}],250),m.go(s,[{transform:'none'},{transform:`translate(${120-r0.x}px,${176-r0.y}px)`}],450)])}},
 shrinkToSign:{t:'Окно сжимается в ромашку, она летит в строку',run:async m=>{const l=m.list(10,14,180,180);const r0=m.rect(l.rows[1].c);l.rows[1].c.style.opacity=0;const w=m.win(110,30,230,170,'Запись',4);await wait(500);
  const s=m.sign(211,101,28);await m.go(s,[{opacity:0},{opacity:1}],150);await Promise.all([m.go(w,[full,from(w,r0,0)],520),m.go(s,[{transform:'none'},{transform:`translate(${r0.x-211}px,${r0.y-101}px) scale(${r0.w/28})`,transformOrigin:'0 0'}],520)]);s.remove();l.rows[1].c.style.opacity=1;return l}},
 fadeOut:{t:'Окно гаснет',run:async m=>{m.list(10,14,180,180);const w=m.win(110,30,230,170,'Окно',4);await wait(500);await m.go(w,[{opacity:1},{opacity:0}],200)}},
 highlightRow:{t:'Список вперёд, строка подсвечивается',run:async m=>{const w=m.win(110,30,230,170,'Запись',4);const l=m.list(10,14,200,180);l.e.style.zIndex=0;w.style.zIndex=1;await wait(500);l.e.style.zIndex=2;
  await m.go(l.rows[1].r,[{background:'transparent'},{background:'rgba(120,140,255,.35)'},{background:'transparent'}],900)}},
 deleteDots:{t:'Лучи в точки, строка схлопывается',run:async m=>{const l=m.list(60,14,240,190);await wait(500);const {r,c}=l.rows[1];
  const txt=r.querySelector('span');m.go(txt,[{opacity:1,transform:'none'},{opacity:0,transform:'translateX(-8px)'}],300,{delay:120});await dots(c);
  await Promise.all([m.go(r,[{height:'24px'},{height:'0px'}],240),...l.rows.slice(2).map(x=>m.go(x.r,[{transform:'none'},{transform:'translateY(-28px)'}],240))]);m.msg(70,176,'Запись удалена · Отменить')}},
 collapseRow:{t:'Строка просто схлопывается',run:async m=>{const l=m.list(60,14,240,190);await wait(500);const {r}=l.rows[1];await Promise.all([m.go(r,[{opacity:1},{opacity:0}],200),...l.rows.slice(2).map(x=>m.go(x.r,[{transform:'none'},{transform:'translateY(-28px)'}],240,{delay:150}))])}},
 undoRow:{t:'Отмена: строка раскрывается, точки становятся лучами',run:async m=>{const l=m.list(60,14,240,190);const {r,c}=l.rows[1];const txt=r.querySelector('span');paintSign(c,{k:1,alpha:0});txt.style.opacity=0;for(const x of l.rows.slice(2))x.r.style.transform='translateY(-28px)';r.style.height='0px';const t=m.msg(70,176,'Запись удалена · Отменить');await wait(600);t.remove();
  await Promise.all([m.go(r,[{height:'0px'},{height:'24px'}],240),...l.rows.slice(2).map(x=>m.go(x.r,[{transform:'translateY(-28px)'},{transform:'none'}],240))]);m.go(txt,[{opacity:0},{opacity:1}],300);await dots(c,true)}},
 deleteFromWindow:{t:'Окно сворачивается в строку, строка удаляется',run:async m=>{const l=await P.shrinkToSign.run(m);const {r,c}=l.rows[1];
  m.go(r.querySelector('span'),[{opacity:1},{opacity:0}],300);await dots(c);await Promise.all([m.go(r,[{height:'24px'},{height:'0px'}],240),...l.rows.slice(2).map(x=>m.go(x.r,[{transform:'none'},{transform:'translateY(-28px)'}],240))])}},
 tabSlide:{t:'Выезжает из полосы «Протокол»',run:async m=>{const c=m.win(20,20,170,180,'Звонок',3);const tab=m.add('msg',{left:28,top:176,width:154},'Протокол · 3 пункта');const w=m.win(200,20,150,180,'Протокол встречи',4);w.style.opacity=0;await wait(400);
  await m.go(w,[from(w,m.rect(tab),.4),full],480)}},
 tabSlideOnClick:{t:'Только по кнопке «Протокол»',run:async m=>{const c=m.win(20,20,170,180,'Звонок',3);const tab=m.add('msg',{left:28,top:176,width:154},'Протокол · 3 пункта');await wait(700);
  tab.animate([{filter:'brightness(1)'},{filter:'brightness(1.5)'},{filter:'brightness(1)'}],{duration:250});const w=m.win(200,20,150,180,'Протокол встречи',4);await m.go(w,[from(w,m.rect(tab),.4),full],480)}},
 tabBack:{t:'Уезжает обратно в полосу',run:async m=>{const c=m.win(20,20,170,180,'Звонок',3);const tab=m.add('msg',{left:28,top:176,width:154},'Протокол · 3 пункта');const w=m.win(200,20,150,180,'Протокол встречи',4);await wait(500);await m.go(w,[full,from(w,m.rect(tab),0)],420)}},
 sendUp:{t:'Знак улетает вверх и возвращается',run:async m=>{m.win(30,14,300,190,'Настройки · Написать разработчику',3);const b=m.btn(230,160,90,22,'Отправить');const s=m.sign(46,150,30);await wait(500);
  await m.go(s,[{transform:'none',opacity:1},{transform:'translateY(-140px) scale(.6)',opacity:0}],450,{easing:'ease-in'});await m.go(s,[{transform:'translateY(20px)',opacity:0},{transform:'none',opacity:1}],300)}},
 sentMsg:{t:'Только сообщение «Отправлено»',run:async m=>{m.win(30,14,300,190,'Настройки · Написать разработчику',3);m.btn(230,160,90,22,'Отправить');await wait(500);const t=m.msg(40,160,'Отправлено. Спасибо!');await m.go(t,[{opacity:0},{opacity:1}],220)}},
 hideAll:{t:'Все окна прячутся сразу',run:async m=>{const a=[m.win(10,20,190,170,'Записи'),m.win(210,20,140,100,'Звонок'),m.win(210,130,140,70,'Протокол')];await wait(700);a.forEach(x=>x.style.visibility='hidden');m.msg(110,100,'Идёт показ экрана')}},
 toTray:{t:'Окно уходит в значок у часов',run:async m=>{m.bar();const w=m.win(40,20,220,160,'Записи',4);await wait(500);await m.go(w,[{transform:'none',opacity:1},{transform:'translate(290px,180px) scale(.05)',opacity:.2,transformOrigin:'0 0'}],480,{easing:'ease-in'})}},
 stay:{t:'Протокол стоит на месте',run:async m=>{const c=m.win(20,40,170,170,'Звонок',3);const w=m.win(200,40,150,170,'Протокол встречи',4);await wait(500);await m.go(c,[{left:'20px',top:'40px',width:'170px',height:'170px'},{left:'20px',top:'6px',width:'170px',height:'24px',borderRadius:'14px'}],550);m.msg(214,200,'не двигается')}},
 stickBelow:{t:'Протокол прилипает к полосе снизу',run:async m=>{const c=m.win(20,40,170,170,'Звонок',3);const w=m.win(200,40,150,170,'Протокол встречи',4);await wait(500);
  await Promise.all([m.go(c,[{left:'20px',top:'40px',width:'170px',height:'170px'},{left:'80px',top:'6px',width:'200px',height:'24px',borderRadius:'14px'}],550),m.go(w,[{left:'200px',top:'40px'},{left:'80px',top:'34px',width:'200px'}],550)])}},
 meetMerge:{t:'Окно протокола влетает в запись вкладкой',run:async m=>{const c=m.win(20,40,150,150,'Звонок',0);const s=m.sign(70,85,40,{prog:1});const w=m.win(200,40,150,170,'Протокол встречи',4);await wait(500);m.go(c,[{opacity:1},{opacity:0}],300);
  const r=m.win(40,14,290,190,'Запись: стенд',0);r.style.opacity=0;r.style.zIndex=0;const tab=m.add('msg',{left:52,top:38},'Протокол');tab.style.opacity=0;
  await m.go(r,[{opacity:0},{opacity:1}],300);await m.go(w,[full,{transformOrigin:'0 0',transform:'translate(-148px,-2px) scale(.35,.12)',opacity:.3}],520);w.remove();tab.style.opacity=1;for(let i=0;i<4;i++)m.add('ln',{left:52,top:66+i*14,width:150+i*20})}},
 meetStays:{t:'Окно протокола остаётся, это уже протокол записи',run:async m=>{const c=m.win(20,40,150,150,'Звонок',0);const w=m.win(200,40,150,170,'Протокол встречи',4);await wait(500);await m.go(c,[{opacity:1},{opacity:0}],300);const t=w.querySelector('.t');await m.go(t,[{opacity:1},{opacity:0}],150);t.textContent='Протокол: стенд, 4 мин';await m.go(t,[{opacity:0},{opacity:1}],200)}},
 meetClose:{t:'Протокол закрывается, открыт в записи',run:async m=>{const c=m.win(20,40,150,150,'Звонок',0);const w=m.win(200,40,150,170,'Протокол встречи',4);await wait(500);await Promise.all([m.go(c,[{opacity:1},{opacity:0}],300),m.go(w,[{opacity:1},{opacity:0}],300)]);
  const r=m.win(40,14,290,190,'Запись: стенд',4);await m.go(r,[{opacity:0,transform:'scale(.95)'},{opacity:1,transform:'none'}],320)}},
 recentOpen:{t:'Сначала список, потом разворот недавней',run:async m=>{m.bar();const l=m.list(30,14,300,178);await m.go(l.e,[{opacity:0,transform:'scale(.95)'},{opacity:1,transform:'none'}],300,{delay:200});await wait(300);l.rows.forEach(x=>x.r.style.opacity=0);await unfold(m,l.e)}},
 // Live pieces of the real mock-ups (as in rays.html).
 liveDownload:{t:'Скачивание (download.html)',live:['download.html',68,130,1064,606]},
 liveMic:{t:'Микрофон выключен (mic.html)',live:['mic.html',20,212,276,484]},
 liveMicPlain:{t:'Микрофон выключен, черта как была',live:['mic.html?strike=plain',20,212,276,484]},
 liveMicCheck:{t:'Сверка микрофона (mic-check.html)',live:['mic-check.html',80,124,1040,428]},
 liveRec:{t:'Разворот записи, случайный (recording-window.html)',live:['recording-window.html?kind=audio&view=list',40,240,1180,762],hint:'Нажмите запись в списке'},
 liveRecOpen:{t:'Разворот «Размыкается»',live:['recording-window.html?kind=audio&view=list&turn=open',40,240,1180,762],hint:'Нажмите запись в списке'},
 liveRecRoll:{t:'Разворот «Катится»',live:['recording-window.html?kind=audio&view=list&turn=roll',40,240,1180,762],hint:'Нажмите запись в списке'},
 liveRecWave:{t:'Разворот «Волной»',live:['recording-window.html?kind=audio&view=list&turn=wave',40,240,1180,762],hint:'Нажмите запись в списке'},
 liveList:{t:'Файлы, проекты, очередь (recording-window.html)',live:['recording-window.html?view=list',40,240,1180,762],hint:'«Открыть файл», проект, очередь'},
 liveVideo:{t:'Видео в своём окне (recording-window.html)',live:['recording-window.html?kind=lecture',40,240,1180,762],hint:'Кнопка «Открепить» под видео'},
};
// Which preview shows an option. Same words can mean different things in different transitions.
const byText={
 'Как в download.html':'liveDownload','Знак уменьшается и становится значком пульта, окно скачивания гаснет':'signToIcon','Окно скачивания гаснет, пульт проявляется':'downloadFade',
 'Сразу, без анимации':'instant','Сразу':'instant','Сразу — так безопаснее':'hideAll','Проявляется с лёгким увеличением (0,92 → 1), 0,35 с':'fadeScale','Выезжает снизу от панели задач':'slideUpTaskbar',
 'Как у Windows (системная анимация)':'system','Всплывает снизу, как громкость Windows':'flyoutUp','Проявляется на месте':'fadeInPlace','Значок из трея поднимается и становится пультом, закрытие — обратно в трей':'trayRise','Вырастает из кнопки, которой его вызвали':'growFromButton',
 'Для недавней: список, затем обычный разворот записи':'recentOpen','Ромашка пульта перелетает и становится кольцами окна звонка':'ringsToCall',
 'Малые кольца уровня у микрофона и звука перелетают в большие кольца «Я» и «Собеседники»':'ringsFly','Простая смена затуханием':'crossfade','Сжимается в полосу (как в макете)':'toStrip',
 'Прилипает сбоку':'dockSide','Сворачивается в полосу':'stripOnRecords','Поднимается и на миг ярче вспыхивает точка записи':'raiseFlash','Если было полосой — раскрывается':'stripExpand','Просто поднимается':'raise',
 'Как в mic.html и mic-check.html':'liveMic','Как в mic.html, черта ярче со свечением':'liveMic','Как в mic.html, черта как была':'liveMicPlain','Как в mic-check.html':'liveMicCheck','Как в mic-check.html, черта ярче со свечением':'liveMicCheck','Кольцо загрузки (как в макете)':'saveRing','Кольца звонка гаснут в точки, потом кольцо сохранения':'ringsDots',
 'Строка-карточка летит в список (как в макете)':'cardFly','Кольцо сохранения становится ромашкой записи и летит в её строку, потом обычный разворот':'saveToSign','Без перелёта, сообщение «Звонок сохранён»':'toast',
 'Случайный из трёх (как сейчас)':'liveRec','Всегда «Размыкается»':'liveRecOpen','Всегда «Катится»':'liveRecRoll','Всегда «Волной»':'liveRecWave',
 'Без роста окна: окно проявляется, ромашка перелетает':'signFlyFade','Окно просто гаснет':'fadeOut','Поднимается, строка этой записи коротко подсвечивается':'highlightRow','Строка просто схлопывается':'collapseRow',
 'Протокол выезжает из своей вкладки':'tabSlide','Окно проявляется':'fadeScale','Открывается рядом само, если протокол включён; выезжает из полосы «Протокол»':'tabSlide','Открывается рядом само и проявляется':'fadeScale',
 'Только по кнопке «Протокол»':'tabSlideOnClick','Выезжает справа':'slideRight','Смена страницы без анимации':'instant','После отправки знак коротко улетает вверх и возвращается':'sendUp','Только сообщение «Отправлено»':'sentMsg',
 'Окно гаснет за 0,2 с':'fadeOut','Окно уходит в значок у часов':'toTray','Уезжает обратно в полосу «Протокол»':'tabBack','Гаснет':'fadeOut','Остаётся на месте, без движения':'stay','Прилипает к полосе снизу':'stickBelow',
 'Окно протокола перелетает в запись и становится вкладкой «Протокол»':'meetMerge','Окно протокола остаётся открытым, это уже протокол записи':'meetStays','Закрывается; протокол открыт в записи':'meetClose',
 'Выезжает из полосы «Протокол»':'tabSlide','Проявляется рядом':'fadeScale',
};
const byEdge={ // [transition, option] → preview, for words that depend on the place
 'Обратно тем же путём':{11:'fromStrip',15:'liveMic',19:'liveRec',24:'undoRow',30:'liveVideo'},
 'Как в макете':{20:'growFromSign',21:'shrinkToSign',23:'deleteDots',25:'deleteFromWindow'},
 'Как в recording-window.html':{26:'liveList',27:'liveList',28:'liveList',29:'liveVideo'},
 'Как у Windows':{37:'systemClose',38:'systemClose',39:'systemMin'},
 'Значок кнопки превращается в ромашку и улетает в заголовок нового окна, окно вырастает из кнопки':{5:'jumpRec',6:'jumpList',7:'iconRec',8:'iconList',33:'iconGear'},
};
const resolve=(edge,opt)=>byEdge[opt]?.[edge]??byText[opt]??null;

// Play one preview in a holder, looping until stopped. Returns a stop function.
function play(holder,id,scale=1){
 holder.innerHTML='';const p=P[id];if(!p){holder.textContent='Нет показа';return()=>{}}
 const st=document.createElement('div');st.className='pv';st.style.transform=`scale(${scale})`;holder.style.width=W*scale+'px';holder.style.height=H*scale+'px';holder.append(st);
 if(p.live){const [file,x,y,w,h]=p.live,k=Math.min(W/w,H/h),f=document.createElement('iframe');f.src=file+(file.includes('?')?'&':'?')+'theme='+(dark()?'dark':'light');
  Object.assign(f.style,{width:(x+w+80)+'px',height:(y+h+40)+'px',transform:`scale(${k}) translate(${-x}px,${-y}px)`});st.append(f);
  if(p.hint)st.insertAdjacentHTML('beforeend',`<div class="msg" style="left:6px;bottom:6px">${p.hint}</div>`);return()=>{}}
 let on=true;(async()=>{while(on&&st.isConnected){st.innerHTML='';try{await p.run(make(st))}catch(e){console.error(e)}await wait(1100)}})();
 return()=>{on=false};
}
window.Previews={P,resolve,play,W,H,make};
})();
