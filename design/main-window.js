// Главное окно (#89): надстройка над recording-window.html, открывается через main-window.html.
// Список, запись, проект и плеер остаются там; здесь начало записи, окно звонка и значок у часов.
const scene=ask.get('state')||'usual',stage=document.querySelector('.stage');
let startLayout=ask.get('layout')||'home',homePage=ask.get('page')||'start',voiceMode=ask.get('voice')||'auto';
const startLayouts=[['list','Как сейчас'],['home','Главная + недавние'],['split','Главная + список сбоку'],['tabs','Вкладки «Начало / Записи»']];
const icon=d=>`<svg class="i" viewBox="0 0 24 24" aria-hidden="true"><path d="${d}"/></svg>`;
const scenes=[['usual','Обычное'],['first','Первый запуск'],['empty','Записей нет'],['queue','Очередь файлов'],['call','Идёт звонок'],['both','Звонок и главное окно'],['saved','Звонок закончился'],['models','Нет моделей'],['nomic','Нет микрофона'],['core','Обработка остановилась'],['disk','Мало места'],['corecall','Сбой во время звонка']];
const gearPath='M4 7h9m5 0h2M18 7a2.2 2.2 0 1 1-4.4 0A2.2 2.2 0 0 1 18 7ZM4 17h2m5 0h9M11 17a2.2 2.2 0 1 1-4.4 0 2.2 2.2 0 0 1 4.4 0Z';
const writePath='M6 5h12a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2h-6l-4 3.5V16H6a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2Z';
const listPath='M9 6h11M9 12h11M9 18h11M4.5 6h.01M4.5 12h.01M4.5 18h.01';

document.title='Стенограф — макет: главное окно';
document.querySelector('.top h1').textContent='Главное окно';
document.querySelector('.top p').textContent='Всё выдумано, микрофон не включается.';
function reload(change){
 const q=new URLSearchParams({main:1,view:'list',w:ask.get('w')||'1180',layout:startLayout,theme:$('theme').value,palette:$('palette').value});
 if(voiceMode!=='auto')q.set('voice',voiceMode);
 for(const [k,v] of Object.entries(change))q.set(k,v);
 location.search=q;
}
function buttonRow(id,items,now,act){
 const x=document.createElement('div');x.className='states';x.id=id;
 x.innerHTML=items.map(([v,t])=>`<button data-v="${v}" aria-pressed="${v===now}">${t}</button>`).join('');
 x.onclick=e=>{if(e.target.dataset.v)act(e.target.dataset.v)};
 document.querySelector('.top>div').after(x);
}
buttonRow('widths',['1180','900','420','372'].map(x=>[x,x]),ask.get('w')||'1180',w=>{ask.set('w',w);size(w);document.querySelectorAll('#widths button').forEach(b=>b.setAttribute('aria-pressed',b.dataset.v===w))});
buttonRow('scenes',scenes,scene,state=>reload({state}));
buttonRow('layouts',startLayouts,startLayout,next=>{startLayout=next;homePage='start';const q=new URLSearchParams(location.search);q.set('layout',next);q.delete('page');history.replaceState(null,'','?'+q);applyLayout()});
$('palette').parentElement.insertAdjacentHTML('afterend','<label>Голос в звонке <select id="voiceMode"><option value="auto">По разговору</option><option value="quiet">Тихо</option><option value="normal">Обычно</option><option value="loud">Громко</option><option value="both">Говорят вместе</option><option value="silence">Тишина</option></select></label>');
$('voiceMode').value=voiceMode;
$('voiceMode').onchange=()=>{voiceMode=$('voiceMode').value;const q=new URLSearchParams(location.search);if(voiceMode==='auto')q.delete('voice');else q.set('voice',voiceMode);history.replaceState(null,'','?'+q)};

// --- markup
win.querySelector('[aria-label="Свернуть"]').insertAdjacentHTML('beforebegin',`<span class="tools-main"><button class="gear" id="gear" aria-label="Настройки, есть обновление" title="Настройки, есть обновление">${icon(gearPath)}</button><button id="write" aria-label="Написать разработчику" title="Написать разработчику">${icon(writePath)}</button></span>`);
$('title').insertAdjacentHTML('afterend',`<nav class="main-tabs" id="mainTabs" role="tablist" aria-label="Разделы" hidden><button role="tab" data-page="start" aria-selected="true">Начало</button><button role="tab" data-page="archive" aria-selected="false">Записи <span id="tabCount"></span></button></nav>`);
$('openFile').classList.remove('primary');
const shelfEl=$('shelf'),finderEl=shelfEl.querySelector('.finder'),gatherEl=$('gather'),recordsEl=$('records');
shelfEl.insertAdjacentHTML('afterbegin',`
 <div class="band" id="band" role="alert" hidden><span></span><button></button></div>
 <div class="models" id="models" hidden><div class="models-lead" id="modelsLead" hidden>Записывает и расшифровывает звонки, аудио и видео на этом компьютере. Звук его не покидает.</div><canvas aria-hidden="true"></canvas><div><h2 role="status"></h2><p></p></div><button></button></div>
 <div class="going" id="going" hidden></div>
 <div class="home-stage" id="homeStage">
  <div class="home-card" id="homeCard">
   <div class="hero-top" id="heroTop">
    <canvas id="heroRing" aria-hidden="true"></canvas>
    <h2 id="heroTitle">Готов к записи</h2>
    <p id="heroLead"></p>
   </div>
   <div class="begin" id="begin">
    <button class="primary go-rec" id="record">Начать запись</button>
    <button class="drop-open" id="dropOpen" type="button">Открыть или перетащить файл</button>
    <button class="brief" id="brief" aria-expanded="false" aria-controls="picks"><span></span>${chevron}</button>
    <div class="picks" id="picks">
     <label><small>Я, микрофон</small><select id="mic"><option>Гарнитура</option><option>Микрофон ноутбука</option><option value="">Не записывать</option></select></label>
     <label><small>Собеседники, звук компьютера</small><select id="sys"><option>Наушники гарнитуры</option><option>Динамики ноутбука</option><option value="">Не записывать</option></select></label>
     <label><small>Протокол</small><select id="keeper"><option value="">Не вести</option><option value="Gemini">Gemini, текст в облако</option><option value="local">Этот компьютер, текст остаётся</option><option value="add">Подключить модель…</option></select></label>
    </div>
    <div class="under"><label class="agree" id="agree" hidden><input type="checkbox" id="consent"><span>Разрешаю отправлять текст этого звонка в Gemini</span></label><span class="say" id="where"></span><span class="say">Перед записью предупредите всех участников звонка.</span></div>
   </div>
   <div class="home-queue" id="homeQueue" hidden></div>
  </div>
  <div class="archive-side" id="archiveSide">
   <div class="recent-head" id="recentHead" hidden><button class="quiet back-home" id="backHome" type="button" hidden>← На начало</button><b id="recentLabel">Недавние</b><span class="gap"></span><button class="quiet" id="seeAll" type="button">Все записи</button></div>
  </div>
 </div>`);
$('archiveSide').append(finderEl,gatherEl,recordsEl);
$('player').insertAdjacentHTML('beforebegin','<div class="live-foot"><span>Звонок идёт, текст дописывается. Послушать можно будет после записи.</span><button class="primary" data-act="toCall">К окну звонка</button></div>');
stage.insertAdjacentHTML('beforeend',`
 <section class="call-win" id="callWin" aria-label="Окно звонка" hidden>
  <div class="cw-head"><i class="dot-rec"></i><span class="time"></span><span class="cw-bars"><canvas data-side="me" aria-hidden="true"></canvas><canvas data-side="they" aria-hidden="true"></canvas></span><span class="cw-last"></span><button class="primary" data-act="stop">Остановить</button><button data-act="toMain" aria-label="Все записи" title="Все записи">${icon(listPath)}</button><button class="fold" data-act="fold" aria-label="Свернуть в полосу" title="Свернуть в полосу">${icon('M6 15l6-6 6 6')}</button><button data-act="hide" aria-label="Свернуть окно" title="Свернуть окно">${icon('M6 12h12')}</button></div>
  <p class="cw-band" id="cwBand" role="alert" hidden>Окно потеряло связь с обработкой, но запись идёт. Чтобы сохранить звонок, остановите запись и откройте программу снова.</p>
  <div class="cw-sound"><canvas data-side="me" aria-hidden="true"></canvas><div><b>Я</b><small>слышно</small></div><div><b>Собеседники</b><small>слышно</small></div><canvas data-side="they" aria-hidden="true"></canvas></div>
  <div class="cw-feed" id="cwFeed" tabindex="0" aria-label="Разговор"></div>
  <div class="cw-minutes"><b>Протокол</b><span id="cwMinutes"></span><button data-act="live">Открыть</button></div>
  <div class="cw-foot"><span id="cwFoot"></span><button data-act="copy">Скопировать</button></div>
 </section>
 <div class="tray-menu" id="trayMenu" role="menu" hidden></div>
 <div class="taskbar"><span id="deskSays" role="status"></span><button id="tray" aria-haspopup="menu" aria-label="Стенограф, значок у часов"><canvas aria-hidden="true"></canvas></button><span>14:32</span></div>`);

// --- state
let phase='idle',modelsReady=true,share=null,paused=false,since=0,liveRow=null,closedApp=false;
function visible(on){stage.dataset.main=on?'on':'off';if(on){refresh();drawTypes();strips()}}
const waiting=()=>everything().filter(x=>x.progress!==undefined&&!x.gone&&!x.halted&&!x.error);
const online=()=>$('keeper').value==='Gemini'&&$('consent').checked;
const put=(x,text)=>{if(x.textContent!==text)x.textContent=text};

// One sign for everything that has a share: models, loading, saving.
function fill(canvas,p,moving=false){
 const frame=canvas&&canvasFrame(canvas);if(!frame)return;
 const {g,w}=frame,pale=mix(colors.surfaceInk,colors.muted,.4),count=w<80?24:72,now=seconds();
 g.translate(w/2,w/2);g.scale(w*.39/R,w*.39/R);
 denseRays(count).forEach((r,i)=>{
  const swell=moving&&!plain()?1+.35*Math.max(0,Math.sin(now*3-r.u*TAU)):1;
  strokeRay(g,{...r,h:r.h*swell},ink(mix(pale,gradient(colors.accent,colors.they,r.a0),ease(clamp(p*count-i)))));
 });
 strokeRay(g,place(tailRay,0,0,R),ink(p?mix(colors.accent,colors.they,.5+.5*Math.sin(TAIL_ANGLE)):pale));
}
// Smooth sound intensity per reply: quiet, normal, loud, and pauses between them.
const said2=[
 [4,8.6,1,.68,'Давайте начнём с выставки. Стенд привезут в среду или в четверг?'],
 [9.4,13.6,2,.48,'В четверг утром. Я вчера звонил перевозчику, он подтвердил.'],
 [14.3,18.4,0,.82,'Хорошо, тогда монтаж ставим на четверг, на два часа.'],
 [19.2,23.9,1,1.0,'А кто встречает машину? Мне в это время забирать каталоги.'],
 [25.0,28.4,3,.34,'Могу я, только пришлите номер водителя.'],
 [29.8,34.9,2,.92,'Пришлю после звонка. И ещё: хватит ли нам розеток у стены?'],
 [36.0,39.6,0,.62,'Не знаю, надо спросить у площадки.']
];
const CALL_LOOP_START=4,CALL_LOOP_SPAN=37;
const makeSound=()=>({level:0,flow:0,heardAt:-10});
const sound={me:makeSound(),they:makeSound()};
function resetSound(){sound.me=makeSound();sound.they=makeSound()}
function calmWave(t,gain,seed){
 const pulse=.44+.56*(.5+.34*Math.sin(t*4.6+seed)+.16*Math.sin(t*7.3-seed*1.3));
 return clamp(gain*pulse);
}
function voiceSample(t){
 const micOn=!!$('mic').value,sysOn=!!$('sys').value;
 if(voiceMode==='silence')return {me:0,they:0};
 if(voiceMode==='both')return {me:micOn?calmWave(t,.84,0):0,they:sysOn?calmWave(t,.70,2.1):0};
 const loopT=t<CALL_LOOP_START?t:CALL_LOOP_START+(t-CALL_LOOP_START)%CALL_LOOP_SPAN;
 const turn=loopT>=CALL_LOOP_START?said2.find(([from,end])=>loopT>=from&&loopT<end):null;
 if(voiceMode!=='auto'){
  const gain=voiceMode==='quiet'?.34:voiceMode==='normal'?.64:1;
  const meTurn=turn?turn[2]===0:Math.floor(t/4.5)%3===1;
  const v=calmWave(t,gain,meTurn?0:1.7);
  return {me:meTurn&&micOn?v:0,they:!meTurn&&sysOn?v:0};
 }
 if(!turn)return {me:0,they:0};
 const [from,end,whoId,gain]=turn;
 const edge=ease(clamp(Math.min(loopT-from,end-loopT)/.25));
 const v=calmWave(loopT,gain,from)*edge;
 return {me:whoId===0&&micOn?v:0,they:whoId!==0&&sysOn?v:0};
}
function stepChannel(ch,target,dt,t,still){
 if(still){ch.level=target;if(target>.1)ch.heardAt=t;return}
 ch.level+=(target-ch.level)*(1-Math.exp(-8*dt));
 if(target===0&&ch.level<.008)ch.level=0;
 if(ch.level>.02)ch.flow=(ch.flow+dt/6*(.35+ch.level))%1;
 if(target>.1)ch.heardAt=t;
}
function stepSound(dt,t){
 const still=plain(),s=voiceSample(t);
 stepChannel(sound.me,s.me,dt,t,still);
 stepChannel(sound.they,s.they,dt,t,still);
}
function seedSound(t){
 resetSound();
 const from=Math.max(0,t-.8);
 for(let x=from;x<=t;x+=1/30)stepSound(1/30,x);
 if(plain())stepSound(0,t);
}
function voiceRing(canvas){
 const frame=canvas&&canvasFrame(canvas);if(!frame)return;
 const {g,w}=frame,me=canvas.dataset.side==='me',ch=me?sound.me:sound.they;
 const count=w<50?24:48,still=plain(),[a,b]=me?[colors.accent,colors.they]:[colors.they,colors.accent];
 const lv=ch.level,pale=mix(colors.surfaceInk,colors.muted,.4);
 const wake=ease(clamp(lv/.10)),tone=wake*clamp(.28+lv*.92),alpha=lerp(.34,1,clamp(wake*.42+lv*.72));
 g.translate(w/2,w/2);g.scale(w*.35/R,w*.35/R);
 for(let i=0;i<count;i++){
  const an=TAU*(i+.5)/count,len=.016+lv*(.19+.50*crest(an));
  const r=radial(an,.86-len*.6,.86+len*.4,count===24?.085:.05);
  const vivid=mix(a,b,.75*(.5+.5*Math.sin(an+(still?0:ch.flow*TAU))));
  strokeRay(g,place(r,0,0,R),ink(mix(pale,vivid,tone)),alpha);
 }
 strokeRay(g,place(radial(TAU*(me?15:9)/24,1.1,1.15+.20*lv,.07),0,0,R),ink(mix(pale,a,tone)),alpha);
}
const who=n=>`<b style="color:var(--s${n})">Собеседник ${n}</b>`;
let feedShown=-1;
function callFeed(){
 const t=seconds()-since,list=said2.filter(([from])=>from<=t);
 if(list.length===feedShown)return;
 feedShown=list.length;
 const last=list.at(-1),mode=$('keeper').value,keeps=mode==='local'||online();
 $('cwFeed').innerHTML=list.length?list.map(([from,,n,,x])=>`<div class="${n?'':'mine'}"><small>${n?who(n)+' ':''}${clock(Math.round(from))}</small><p>${x}</p></div>`).join('')
  :'<div class="cw-wait"><canvas aria-hidden="true"></canvas><span>Запись уже идёт.<br>Готовим распознавание, текст появится через несколько секунд.</span></div>';
 $('cwFeed').scrollTop=1e6;
 document.querySelector('.cw-last').innerHTML=last?(last[2]?who(last[2]):'<b>Я</b>')+' '+last[4]:'Готовим распознавание';
 $('cwMinutes').textContent=!keeps?'Не ведётся':list.length<4?'Слушает, пунктов пока нет':`${mode==='local'?'Этот компьютер':'Gemini'}, пунктов: ${Math.floor(list.length/2)}`;
 $('cwFoot').textContent=online()?'Звук остаётся здесь, текст уходит в Gemini':'Всё считается на этом компьютере';
}

function stillEmblem(canvas){
 if(!canvas)return;
 DownloadRing.draw(canvas,dlPalette(),null,true);
}
function liveCount(){return records.filter(x=>!x.gone).length}
function limitRecent(){
 const on=startLayout==='home'&&homePage==='start'&&!$('find').value.trim()&&!filter;
 let seen=0,head=null,headHas=false;
 for(const el of $('records').children){
  if(el.tagName==='H3'){
   if(head)head.hidden=on&&!headHas;
   head=el;headHas=false;el.hidden=false;
  }else if(el.classList.contains('rec')){
   const hide=on&&!el.classList.contains('sub')&&seen>=3;
   el.hidden=hide;
   if(!hide){headHas=true;if(!el.classList.contains('sub'))seen++}
  }else el.hidden=false;
 }
 if(head)head.hidden=on&&!headHas;
}
function applyLayout(){
 win.dataset.layout=startLayout;
 win.dataset.homePage=homePage;
 document.querySelectorAll('#layouts button').forEach(b=>b.setAttribute('aria-pressed',b.dataset.v===startLayout));
 strips();
}
function strips(){
 const mode=$('keeper').value,cloud=mode==='Gemini',mic=$('mic'),sys=$('sys'),empty=!liveCount(),going=$('going'),total=liveCount(),qCount=waiting().length;
 win.dataset.layout=startLayout;
 win.dataset.homePage=homePage;
 win.dataset.empty=empty?'on':'off';
 $('begin').hidden=phase!=='idle'||!modelsReady;$('models').hidden=modelsReady||phase!=='idle';going.hidden=phase==='idle';
 $('homeStage').hidden=!modelsReady&&empty;
 $('modelsLead').hidden=startLayout==='list'||!empty;
 $('mainTabs').hidden=startLayout!=='tabs'||!modelsReady;
 $('tabCount').textContent=total?String(total):'';
 $('mainTabs').querySelectorAll('[role=tab]').forEach(b=>b.setAttribute('aria-selected',String(b.dataset.page===homePage)));
 $('recentHead').hidden=startLayout!=='home'||empty;
 $('backHome').hidden=homePage!=='archive';
 $('recentLabel').textContent=homePage==='archive'?'Все записи':'Недавние';
 $('seeAll').hidden=homePage==='archive'||total<=3;
 $('seeAll').textContent=`Все записи (${total}) →`;
 const showQueue=startLayout==='tabs'&&homePage==='start'&&qCount>0&&phase==='idle';
 $('homeQueue').hidden=!showQueue;
 if(showQueue)$('homeQueue').innerHTML=`<span>Распознаётся файлов: ${qCount}</span><button class="quiet" type="button" id="toQueue">Посмотреть →</button>`;
 $('heroTitle').textContent=empty?'Первая запись':'Готов к записи';
 $('heroLead').textContent=empty?'Начните звонок или перетащите аудио и видео сюда. Всё останется на этом компьютере.':'';
 $('heroLead').hidden=!empty;
 $('dropOpen').disabled=scene==='core';
 document.querySelector('.finder').hidden=empty&&!modelsReady;$('records').hidden=empty&&!modelsReady;
 for(const x of [$('find'),$('filters')])x.style.visibility=empty?'hidden':'';
 $('models').classList.toggle('small',!empty);
 $('agree').hidden=!cloud;
 const missing=mic.selectedOptions[0].hasAttribute('data-none');
 mic.parentElement.classList.toggle('bad',missing);
 put($('where'),missing?'Запишем только собеседников, вас не будет слышно.':cloud?$('consent').checked?'Звук остаётся на компьютере.':'Без разрешения запись пойдёт без протокола.':mode==='local'?'Текст остаётся на этом компьютере.':'');
 $('record').disabled=scene==='core'||!mic.value&&!sys.value;
 $('openFile').disabled=scene==='core';
 const word=(x,none)=>x.value?x.selectedOptions[0].textContent:none;
 put($('brief').firstElementChild,`${word(mic,'Без микрофона')} · ${word(sys,'Без собеседников')} · ${mode==='local'?'протокол здесь':cloud?'протокол Gemini':'без протокола'}`);
 if(going.dataset.phase!==phase){
  going.dataset.phase=phase;
  going.innerHTML=phase==='live'?'<i class="dot-rec"></i><div><b></b><small>Файлы подождут конца звонка. Прошлые записи можно читать.</small></div><button data-act="stop">Остановить</button><button class="primary" data-act="toCall">К окну звонка</button>'
   :phase==='saving'?'<canvas aria-hidden="true"></canvas><div><b role="status">Сохраняем звонок</b><small>Дописываем звук и текст, потом запись откроется сама.</small></div>':'';
 }
 $('play').disabled=phase==='live';$('play').title=phase==='live'?'Во время записи звук не играет, чтобы он не попал в запись.':'';
 $('close').title=phase==='live'?'Спрятать окно, запись продолжится':'Закрыть';$('close').setAttribute('aria-label',$('close').title);
 $('tray').toggleAttribute('data-rec',phase==='live');
 $('tray').title=phase==='live'?'Стенограф: идёт запись':phase==='saving'?'Стенограф: сохраняем запись':'Стенограф: запись не идёт';
 limitRecent();
 stillEmblem($('heroRing'));
 models();
}
const toHex=c=>'#'+c.map(v=>srgb(v).toString(16).padStart(2,'0')).join('');
const dlPalette=()=>({rest:ink(colors.muted),accent:toHex(colors.accent),they:toHex(colors.they)});
function models(){
 const box=$('models');if(box.hidden)return;
 const b=box.querySelector('button');
 put(box.querySelector('h2'),share===null?'Осталось скачать модели':share>=1?'Готово':paused?'Скачивание на паузе':'Скачиваем модели');
 put(box.querySelector('p'),share===null?'Это 2,6 ГБ, один раз. Потом Стенограф работает без интернета, а на диске останется меньше гигабайта.'
  :`${Math.floor(share*100)} % · ${(share*2.6).toFixed(1).replace('.',',')} из 2,6 ГБ. ${share>=1?'Модели проверены, сейчас можно начинать.':paused?'Продолжим с того же места.':'Окно можно закрыть, продолжим в следующий раз.'}`);
 put(b,share===null?'Скачать':paused?'Продолжить':'Приостановить');b.disabled=share>=1;b.classList.toggle('primary',share===null||paused);
 DownloadRing.draw(box.querySelector('canvas'),dlPalette(),share,plain());
}
const troubles={
 core:['Обработка остановилась. Записи можно читать и слушать, новые звонки и файлы — после перезапуска.','Перезапустить программу'],
 disk:['На диске D: осталось 0,4 ГБ. Этого хватит примерно на полтора часа звонка.','Выбрать другую папку'],
 nomic:['Микрофон не найден. Подключите его или выберите другой.','Обновить устройства']};

// --- the way of a call
let callGhost=null;
function begin(fromTray=false,instant=false){
 if($('record').disabled||!modelsReady||phase!=='idle')return;
 if(playing){playing=false;buttons()}
 const useMotion=!instant&&!plain();
 const fromMain=!fromTray&&stage.dataset.main==='on';
 const hero=$('heroRing'),fromHero=useMotion&&fromMain&&hero&&hero.offsetWidth>0?hero.getBoundingClientRect():null;
 const stageRect=stage.getBoundingClientRect();
 phase='live';since=seconds();feedShown=-1;closedApp=false;resetSound();
 if(fromTray)$('consent').checked=false;
 liveRow={day:'Сейчас',time:'Начался в 14:31',type:'Звонок',k:'live',title:'Звонок без названия',length:'ещё идёт',parts:[[0,.3],[1,.4],[2,.3]],live:true};
 const keeps=$('keeper').value==='local'||online();
 kinds.live={...call,title:liveRow.title,when:'',bare:!keeps,tabs:keeps?call.tabs:['Протокол']};
 const addRow=()=>{if(liveRow&&!records.includes(liveRow)){records.unshift(liveRow);shelf()}};
 slim(false);
 const cw=$('callWin');
 if(!useMotion){
  addRow();cw.hidden=false;visible(false);
  cw.querySelector('[data-act=stop]').focus({preventScroll:true});
  return;
 }
 cw.hidden=false;
 callFeed();
 cw.querySelectorAll('[data-side]').forEach(voiceRing);
 if(fromHero){
  const to=cw.querySelector('.cw-sound [data-side=me]').getBoundingClientRect();
  if(to.width>0){
   callGhost?.remove();
   const ghost=document.createElement('canvas');
   ghost.className='ring-glide call-glide';
   ghost.style.left=(fromHero.left-stageRect.left)+'px';
   ghost.style.top=(fromHero.top-stageRect.top)+'px';
   ghost.style.width=fromHero.width+'px';
   ghost.style.height=fromHero.height+'px';
   ghost.setAttribute('aria-hidden','true');
   stage.append(ghost);
   DownloadRing.draw(ghost,dlPalette(),null,true);
   callGhost=ghost;
   const dx=(to.left+to.width/2)-(fromHero.left+fromHero.width/2);
   const dy=(to.top+to.height/2)-(fromHero.top+fromHero.height/2);
   const sc=to.width/fromHero.width;
   ghost.getBoundingClientRect();
   requestAnimationFrame(()=>{ghost.style.transform=`translate(${dx}px,${dy}px) scale(${sc})`;ghost.classList.add('fade')});
   setTimeout(()=>{if(callGhost===ghost){ghost.remove();callGhost=null}},520);
  }
 }
 if(fromMain)win.classList.add('to-call');
 cw.classList.add('cw-entering');
 clearTimeout(begin.timer);
 begin.timer=setTimeout(()=>{
  addRow();
  if(phase==='live')visible(false);
  win.classList.remove('to-call');
  if(phase==='live')cw.querySelector('[data-act=stop]').focus({preventScroll:true});
 },fromMain?280:0);
 clearTimeout(begin.endTimer);
 begin.endTimer=setTimeout(()=>cw.classList.remove('cw-entering'),520);
}
function keepCall(row){
 const keeps=!kinds.live.bare,title=keeps?'Монтаж стенда':'Давайте начнём с выставки…';
 $('consent').checked=false;
 kinds.fresh={...call,title,when:'Сегодня, 14:32',bare:!keeps};
 Object.assign(row,{k:'fresh',day:'Сегодня',time:'14:32',title,length:'1 минута 34 секунды',parts:speech('call'),has:keeps?'Протокол':''});
 delete row.live;
}
function replay(el,cls,ms=440){
 if(!el||plain())return;
 el.classList.remove(cls);void el.offsetWidth;el.classList.add(cls);
 clearTimeout(el['_'+cls]);el['_'+cls]=setTimeout(()=>el.classList.remove(cls),ms);
}
function revealWin(){
 const wasOff=stage.dataset.main!=='on';
 clearTimeout(revealWin.timer);
 win.classList.remove('to-call');
 visible(true);
 if(wasOff)replay(win,'win-in',380);
}
function hideMain(onDone){
 if(stage.dataset.main!=='on'||plain()){visible(false);win.classList.remove('to-call');onDone?.();return}
 clearTimeout(revealWin.timer);
 win.classList.add('to-call');
 revealWin.timer=setTimeout(()=>{visible(false);win.classList.remove('to-call');onDone?.()},260);
}
function showCall(isSlim=false){
 const cw=$('callWin'),wasHidden=cw.hidden;
 clearTimeout(hideCall.timer);cw.classList.remove('cw-leaving');
 slim(isSlim);cw.hidden=false;
 if(wasHidden)replay(cw,'cw-entering',440);
}
function hideCall(onDone){
 const cw=$('callWin');
 clearTimeout(hideCall.timer);
 if(cw.hidden||plain()){cw.hidden=true;cw.classList.remove('cw-leaving');onDone?.();return}
 cw.classList.remove('cw-entering');cw.classList.add('cw-leaving');
 hideCall.timer=setTimeout(()=>{cw.hidden=true;cw.classList.remove('cw-leaving');onDone?.()},240);
}
function switchPage(next,focusFind=false){
 if(homePage===next)return;
 homePage=next;strips();
 replay(next==='start'?$('homeCard'):$('archiveSide'),'page-in',320);
 if(focusFind)$('find').focus({preventScroll:true});
}
function stop(instant=false){
 if(phase!=='live')return;
 clearTimeout(begin.timer);clearTimeout(begin.endTimer);clearTimeout(stop.timer);clearTimeout(stop.doneTimer);
 callGhost?.remove();callGhost=null;
 win.classList.remove('to-call');$('callWin').classList.remove('cw-entering');
 if(liveRow&&!records.includes(liveRow)){records.unshift(liveRow);shelf()}
 if(scene==='corecall'){leave();return} // The core saves the call when the program closes.
 // Someone reading another recording is not torn away from it.
 const reading=stage.dataset.main==='on'&&opened&&openedRow!==liveRow;
 const useMotion=!instant&&!plain();
 const cw=$('callWin'),fromCall=!reading&&useMotion&&!cw.hidden;
 phase='saving';held.clear();
 const startSaving=()=>{
  if(!reading){if(opened)toList();revealWin()}
  shelf();
  if(!reading&&useMotion)replay($('going'),'going-in',340);
 };
 if(fromCall){
  hideCall();
  stop.timer=setTimeout(startSaving,120);
 }else{
  cw.hidden=true;
  startSaving();
 }
 const waitMs=plain()?600:1800;
 stop.doneTimer=setTimeout(()=>{
  const finish=()=>{
   const row=liveRow;phase='idle';liveRow=null;$('going').classList.remove('going-out');
   keepCall(row);shelf();
   if(reading){say('Звонок сохранён, он первый в списке');return}
   visible(true);openRecord(row,0);setOpen(true);
  };
  if(!reading&&useMotion){$('going').classList.add('going-out');setTimeout(finish,220)}
  else finish();
 },waitMs);
}
// Beside the main window the call is a strip, so that it covers nothing.
function slim(on){const b=$('callWin').querySelector('.fold');$('callWin').classList.toggle('slim',on);b.title=on?'Развернуть':'Свернуть в полосу';b.setAttribute('aria-label',b.title)}
const acts={
 stop:()=>stop(),
 toMain(){
  if(phase==='live')showCall(true);
  revealWin();
  if(opened&&openedRow===liveRow&&liveRow)toList();
 },
 toCall(){
  showCall(false);
  hideMain(()=>{$('callWin').querySelector('[data-act=stop]').focus({preventScroll:true})});
 },
 fold(){slim(!$('callWin').classList.contains('slim'))},
 hide(){hideCall(()=>desk('Окно звонка свёрнуто, запись идёт'))},
 live(){
  if(phase==='live')showCall(true);
  revealWin();openRecord(liveRow);setOpen(true);
 },
 copy(){desk('Разговор скопирован')}
};
function desk(text){$('deskSays').textContent=text;clearTimeout(desk.timer);desk.timer=setTimeout(()=>$('deskSays').textContent='',6000)}
document.addEventListener('click',e=>{const act=e.target.closest('[data-act]')?.dataset.act;if(act)acts[act]()});

// Closing: nothing to lose means exit, a call goes on without this window, a queue asks.
function exit(){closedApp=true;hideMain();hideCall();desk('Программа закрыта. В макете её откроет щелчок по значку')}
function leave(){if(liveRow){const x=liveRow;liveRow=null;phase='idle';if(opened)toList();keepCall(x);shelf()}exit()}
$('close').onclick=()=>{
 keepDraft();
 if(phase!=='idle'){hideMain(()=>desk('Главное окно спрятано, запись идёт'));return}
 const n=waiting().length;
 if(!n){exit();return}
 sheet(`<h2>Закрыть программу?</h2><p>${n===1?'Ещё распознаётся один файл':`Ещё не распознаны файлы: ${n}`}. Готовое сохранится, а продолжить можно будет из списка.</p><div class="acts"><button data-do="close">Отмена</button><button data-do="exit">Закрыть</button><button class="primary" data-do="tray">Доделать без окна</button></div>`,act=>{closeSheet();if(act==='exit')exit();else hideMain(()=>desk('Распознаём дальше. Окно откроется щелчком по значку'))});
 $('sheetBody').querySelector('.primary').focus({preventScroll:true});
};
win.querySelector('[aria-label="Свернуть"]').onclick=()=>hideMain(()=>desk('Окно свёрнуто'));
$('gear').onclick=()=>say('Откроется окно настроек, раздел «Обновление»');
$('write').onclick=()=>say('Откроется окно настроек, раздел «Написать разработчику»');
function trayMenu(){
 const m=$('trayMenu'),[act,text]=phase==='live'?['stop','Остановить запись']:phase==='saving'?['','Сохраняем запись…']:['start','Начать запись'];
 const off=!act||act==='start'&&($('record').disabled||!modelsReady);
 m.innerHTML=`<button role="menuitem" data-tray="main">Все записи</button>${phase==='live'?'<button role="menuitem" data-tray="call">Окно звонка</button>':''}<button role="menuitem" data-tray="${act}"${off?' disabled':''}>${text}</button><button role="menuitem" data-tray="exit">${phase==='live'?'Остановить запись и выйти':'Выйти'}</button>`;
 m.hidden=false;m.querySelector('button').focus({preventScroll:true});
}
$('tray').onclick=e=>{
 e.stopPropagation();
 if(closedApp){closedApp=false;revealWin()}
 else if($('trayMenu').hidden)trayMenu();else $('trayMenu').hidden=true;
};
$('trayMenu').onclick=e=>{
 const v=e.target.dataset.tray;if(!v)return;
 $('trayMenu').hidden=true;
 if(v==='main')acts.toMain();
 else if(v==='call')showCall($('callWin').classList.contains('slim'));
 else if(v==='start')begin(true);
 else if(v==='stop')stop();
 else leave();
};
document.addEventListener('click',e=>{if(!e.target.closest('#trayMenu,#tray'))$('trayMenu').hidden=true});
addEventListener('keydown',e=>{
 if($('trayMenu').hidden)return;
 if(e.key==='Escape'){$('trayMenu').hidden=true;$('tray').focus();e.stopImmediatePropagation()}
 if(e.key==='ArrowUp'||e.key==='ArrowDown'){
  const all=[...$('trayMenu').querySelectorAll('button:enabled')],i=all.indexOf(document.activeElement);
  all.at((i+(e.key==='ArrowDown'?1:-1))%all.length).focus();e.preventDefault();e.stopImmediatePropagation();
 }
},true);

// --- wiring
$('record').onclick=()=>begin();
$('brief').onclick=()=>$('brief').setAttribute('aria-expanded',$('begin').classList.toggle('open'));
$('keeper').onchange=()=>{if($('keeper').value==='add'){$('keeper').value='';say('Откроются настройки, раздел «Протокол»')}$('consent').checked=false;strips()};
$('consent').onchange=$('mic').onchange=$('sys').onchange=strips;
$('models').querySelector('button').onclick=()=>{if(share===null){share=0;paused=false;DownloadRing.reset(0,{arrow:ask.get('arrow'),fill:ask.get('fill')})}else if(share<1)paused=!paused;strips()};
$('band').querySelector('button').onclick=()=>{
 if(scene==='core')reload({state:'usual'});
 else if(scene==='disk')say('Откроется выбор папки записей');
 else{$('mic').querySelector('[data-none]')?.remove();$('mic').value='Гарнитура';$('band').hidden=true;strips();say('Гарнитура найдена')}
};
function showPicker(e,btn){
 e.stopPropagation();
 const p=$('picker'),b=btn.getBoundingClientRect(),w=win.getBoundingClientRect();
 p.hidden=!p.hidden;p.style.top=b.bottom-w.top+6+'px';p.style.right=Math.max(12,w.right-b.right)+'px';
 if(!p.hidden)p.querySelector('button').focus({preventScroll:true});
}
$('openFile').onclick=e=>showPicker(e,$('openFile'));
$('dropOpen').onclick=e=>showPicker(e,$('dropOpen'));
$('seeAll').onclick=()=>switchPage('archive',true);
$('backHome').onclick=()=>switchPage('start');
$('mainTabs').onclick=e=>{const b=e.target.closest('[data-page]');if(!b)return;switchPage(b.dataset.page)};
$('homeQueue').onclick=e=>{if(e.target.id==='toQueue')switchPage('archive')};
addEventListener('keydown',e=>{
 if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='f'&&win.dataset.list==='on'&&['home','tabs'].includes(startLayout)&&homePage==='start'&&modelsReady&&liveCount()){
  e.preventDefault();switchPage('archive',true);
 }
});
// The base file calls these by name, so a new version takes their place everywhere.
const baseHeading=heading;heading=function(){
 baseHeading();
 const live=opened&&!!liveRow&&openedRow===liveRow;
 win.dataset.live=live?'on':'off';
 if(win.dataset.list==='on')$('title').textContent='Стенограф';
 if(live)$('when').textContent='Идёт запись';
};
const baseState=recordState;recordState=function(x){
 if(x.live)return phase==='saving'?'Сохраняется':'Записывается';
 if(phase==='live'&&!x.items&&x.progress!==undefined&&!x.halted&&!x.error)return 'Ждёт конца звонка';
 return baseState(x);
};
const baseShelf=shelf;shelf=function(){baseShelf();strips()};
$('find').oninput=()=>shelf();
const baseColor=recolor;recolor=function(){baseColor();strips();fill($('tray').firstElementChild,1)};
$('theme').onchange=$('palette').onchange=()=>recolor();

let finishingModels=false;
function finishModels(){
 if(finishingModels)return;
 if(plain()){modelsReady=true;strips();$('record').focus({preventScroll:true});say('Модели готовы');return}
 finishingModels=true;
 const box=$('models'),src=box.querySelector('canvas');
 box.classList.add('leaving');
 setTimeout(()=>{
  const from=src.getBoundingClientRect(),winBox=win.getBoundingClientRect();
  const canGlide=!box.classList.contains('small')&&startLayout!=='list'&&phase==='idle'&&from.width>0;
  let ghost=null;
  if(canGlide){
   ghost=document.createElement('canvas');
   ghost.className='ring-glide';
   ghost.style.left=(from.left-winBox.left)+'px';
   ghost.style.top=(from.top-winBox.top)+'px';
   ghost.style.width=from.width+'px';
   ghost.style.height=from.height+'px';
   ghost.setAttribute('aria-hidden','true');
   win.append(ghost);
   DownloadRing.draw(ghost,dlPalette(),null,true);
  }
  modelsReady=true;finishingModels=false;box.classList.remove('leaving');
  win.classList.add('arriving');
  strips();
  if(ghost){
   const target=$('heroRing'),to=target.getBoundingClientRect();
   if(to.width>0){
    target.style.visibility='hidden';
    const dx=(to.left+to.width/2)-(from.left+from.width/2);
    const dy=(to.top+to.height/2)-(from.top+from.height/2);
    const sc=to.width/from.width;
    ghost.getBoundingClientRect();
    requestAnimationFrame(()=>{ghost.style.transform=`translate(${dx}px,${dy}px) scale(${sc})`});
    setTimeout(()=>{target.style.visibility='';ghost.remove()},600);
   }else ghost.remove();
  }
  setTimeout(()=>{$('record').focus({preventScroll:true});say('Модели готовы')},canGlide?560:220);
  setTimeout(()=>win.classList.remove('arriving'),980);
 },280);
}
const held=new Map(); // Files wait for the end of a call.
let lastBeat=seconds();
function soundNote(on,ch,t){
 if(!on)return 'не записывается';
 return t-ch.heardAt>3||voiceMode==='silence'?'тихо':'слышно';
}
function beat(){
 const now=seconds(),dt=Math.min(.05,Math.max(0,now-lastBeat));lastBeat=now;
 if(phase==='live'){
  for(const x of waiting()){if(!held.has(x))held.set(x,x.progress);x.progress=held.get(x)}
  const t=now-since;
  stepSound(dt,t);
  put($('callWin').querySelector('.time'),clock(t));
  const b=$('going').querySelector('b');if(b)put(b,'Идёт запись, '+clock(t));
  callFeed();
  if(!$('callWin').hidden){
   $('callWin').querySelectorAll('[data-side]').forEach(voiceRing);
   fill($('cwFeed').querySelector('canvas'),clamp(t/4),true);
   const [me,they]=$('callWin').querySelectorAll('.cw-sound small');
   put(me,soundNote(!!$('mic').value,sound.me,t));
   put(they,soundNote(!!$('sys').value,sound.they,t));
  }
 }
 if(phase==='saving')fill($('going').querySelector('canvas'),1,true);
 if(!modelsReady&&share!==null){
  if(!paused&&!ask.has('share')&&share<1)share=Math.min(1,share+(plain()?.04:dt*.12));
  DownloadRing.step(dt,share,!paused,plain());
  models();
  if(share>=1&&!ask.has('share')&&(plain()||DownloadRing.isDone()))finishModels();
 }
 if(plain())setTimeout(beat,500);else requestAnimationFrame(beat);
}

// --- the chosen state
if(!['queue','both'].includes(scene))for(const x of everything())if(x.progress!==undefined){delete x.progress;x.parts=[[1,.5],[2,.2],[1,.3]]}
if(scene==='first'||scene==='empty'){records.length=0;$('records').innerHTML=''}
if(scene==='first'||scene==='models'){modelsReady=false;if(ask.has('share')){share=parameter('share');DownloadRing.jump(share,{arrow:ask.get('arrow'),fill:ask.get('fill')})}}
if(scene==='nomic')$('mic').insertAdjacentHTML('afterbegin','<option value="" data-none selected>Не найден</option>');
if(troubles[scene]){$('band').hidden=false;[$('band').firstElementChild.textContent,$('band').lastElementChild.textContent]=troubles[scene]}
if(ask.has('keeper')){$('keeper').value=ask.get('keeper');$('consent').checked=ask.has('consent')}
if(ask.has('picks'))$('brief').click();
stage.dataset.main='on';recolor();shelf();heading();
if(['call','both','corecall','saved'].includes(scene)){begin(false,true);since=seconds()-parameter('sec',33);seedSound(seconds()-since);callFeed();if(scene==='corecall'){$('cwBand').hidden=false;$('callWin').querySelector('.primary').textContent='Остановить и выйти'}}
if(scene==='both'){slim(true);visible(true)}
if(scene==='saved')stop(true);
if(ask.has('live'))acts.live();
if(ask.has('bar')&&scene==='call')acts.fold();
if(ask.has('menu'))trayMenu();
if(ask.has('ask'))$('close').click();
beat();
