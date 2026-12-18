// Главное окно (#89): надстройка над recording-window.html, открывается через main-window.html.
// Список, запись, проект и плеер остаются там; здесь начало записи, окно звонка и значок у часов.
const scene=ask.get('state')||'usual',stage=document.querySelector('.stage');
const icon=d=>`<svg class="i" viewBox="0 0 24 24" aria-hidden="true"><path d="${d}"/></svg>`;
const scenes=[['usual','Обычное'],['first','Первый запуск'],['empty','Записей нет'],['queue','Очередь файлов'],['call','Идёт звонок'],['both','Звонок и главное окно'],['saved','Звонок закончился'],['models','Нет моделей'],['nomic','Нет микрофона'],['core','Обработка остановилась'],['disk','Мало места'],['corecall','Сбой во время звонка']];
const gearPath='M4 7h9m5 0h2M18 7a2.2 2.2 0 1 1-4.4 0A2.2 2.2 0 0 1 18 7ZM4 17h2m5 0h9M11 17a2.2 2.2 0 1 1-4.4 0 2.2 2.2 0 0 1 4.4 0Z';
const writePath='M6 5h12a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2h-6l-4 3.5V16H6a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2Z';
const listPath='M9 6h11M9 12h11M9 18h11M4.5 6h.01M4.5 12h.01M4.5 18h.01';

document.title='Стенограф — макет: главное окно';
document.querySelector('.top h1').textContent='Главное окно';
document.querySelector('.top p').textContent='Всё выдумано, микрофон не включается.';
function reload(change){
 const q=new URLSearchParams({main:1,view:'list',w:ask.get('w')||'1180',theme:$('theme').value,palette:$('palette').value});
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

// --- markup
win.querySelector('[aria-label="Свернуть"]').insertAdjacentHTML('beforebegin',`<span class="tools-main"><button class="gear" id="gear" aria-label="Настройки, есть обновление" title="Настройки, есть обновление">${icon(gearPath)}</button><button id="write" aria-label="Написать разработчику" title="Написать разработчику">${icon(writePath)}</button></span>`);
$('openFile').classList.remove('primary');
$('shelf').insertAdjacentHTML('afterbegin',`
 <div class="band" id="band" role="alert" hidden><span></span><button></button></div>
 <div class="models" id="models" hidden><canvas aria-hidden="true"></canvas><div><h2 role="status"></h2><p></p></div><button></button></div>
 <div class="begin" id="begin">
  <button class="primary go-rec" id="record">Начать запись</button>
  <button class="brief" id="brief" aria-expanded="false" aria-controls="picks"><span></span>${chevron}</button>
  <div class="picks" id="picks">
   <label><small>Я, микрофон</small><select id="mic"><option>Гарнитура</option><option>Микрофон ноутбука</option><option value="">Не записывать</option></select></label>
   <label><small>Собеседники, звук компьютера</small><select id="sys"><option>Наушники гарнитуры</option><option>Динамики ноутбука</option><option value="">Не записывать</option></select></label>
   <label><small>Протокол</small><select id="keeper"><option value="">Не вести</option><option value="Gemini">Gemini, текст в облако</option><option value="local">Этот компьютер, текст остаётся</option><option value="add">Подключить модель…</option></select></label>
  </div>
  <div class="under"><label class="agree" id="agree" hidden><input type="checkbox" id="consent"><span>Разрешаю отправлять текст этого звонка в Gemini</span></label><span class="say" id="where"></span><span class="say">Перед записью предупредите всех участников звонка.</span></div>
 </div>
 <div class="going" id="going" hidden></div>`);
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
const talkTurn=t=>Math.floor(t/4)%3===1?'me':'they';
function voiceRing(canvas,t){
 const frame=canvasFrame(canvas);if(!frame)return;
 const {g,w}=frame,me=canvas.dataset.side==='me',count=w<50?24:48,still=plain();
 const [a,b]=me?[colors.accent,colors.they]:[colors.they,colors.accent],on=still||talkTurn(t)===canvas.dataset.side;
 const level=on?still?.5:clamp(.35+.5*Math.max(0,Math.sin(t*9))+.25*Math.sin(t*14.3)):0;
 g.translate(w/2,w/2);g.scale(w*.36/R,w*.36/R);
 for(let i=0;i<count;i++){
  const an=TAU*(i+.5)/count,len=.02+level*(.12+.34*crest(an)),r=radial(an,.86-len*.6,.86+len*.4,count===24?.085:.05);
  strokeRay(g,place(r,0,0,R),ink(mix(a,b,.75*(.5+.5*Math.sin(an+(on&&!still?t*TAU/8:0))))),level>.03?1:.38);
 }
 strokeRay(g,place(radial(TAU*(me?15:9)/24,1.1,1.18+.1*level,.07),0,0,R),ink(a),level>.03?1:.38);
}
const said2=[[4,1,'Давайте начнём с выставки. Стенд привезут в среду или в четверг?'],[9,2,'В четверг утром. Я вчера звонил перевозчику, он подтвердил.'],[14,0,'Хорошо, тогда монтаж ставим на четверг, на два часа.'],[19,1,'А кто встречает машину? Мне в это время забирать каталоги.'],[25,3,'Могу я, только пришлите номер водителя.'],[31,2,'Пришлю после звонка. И ещё: хватит ли нам розеток у стены?'],[38,0,'Не знаю, надо спросить у площадки.']];
const who=n=>`<b style="color:var(--s${n})">Собеседник ${n}</b>`;
let feedShown=-1;
function callFeed(){
 const t=seconds()-since,list=said2.filter(([from])=>from<=t);
 if(list.length===feedShown)return;
 feedShown=list.length;
 const last=list.at(-1),mode=$('keeper').value,keeps=mode==='local'||online();
 $('cwFeed').innerHTML=list.length?list.map(([from,n,x])=>`<div class="${n?'':'mine'}"><small>${n?who(n)+' ':''}${clock(from)}</small><p>${x}</p></div>`).join('')
  :'<div class="cw-wait"><canvas aria-hidden="true"></canvas><span>Запись уже идёт.<br>Готовим распознавание, текст появится через несколько секунд.</span></div>';
 $('cwFeed').scrollTop=1e6;
 document.querySelector('.cw-last').innerHTML=last?(last[1]?who(last[1]):'<b>Я</b>')+' '+last[2]:'Готовим распознавание';
 $('cwMinutes').textContent=!keeps?'Не ведётся':list.length<4?'Слушает, пунктов пока нет':`${mode==='local'?'Этот компьютер':'Gemini'}, пунктов: ${Math.floor(list.length/2)}`;
 $('cwFoot').textContent=online()?'Звук остаётся здесь, текст уходит в Gemini':'Всё считается на этом компьютере';
}

function strips(){
 const mode=$('keeper').value,cloud=mode==='Gemini',mic=$('mic'),sys=$('sys'),empty=!records.some(x=>!x.gone),going=$('going');
 $('begin').hidden=phase!=='idle'||!modelsReady;$('models').hidden=modelsReady||phase!=='idle';going.hidden=phase==='idle';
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
 models();
}
function models(){
 const box=$('models');if(box.hidden)return;
 const b=box.querySelector('button');
 put(box.querySelector('h2'),share===null?'Осталось скачать модели':paused?'Скачивание на паузе':'Скачиваем модели');
 put(box.querySelector('p'),share===null?'Это 2,6 ГБ, один раз. Потом Стенограф работает без интернета, а на диске останется меньше гигабайта.'
  :`${Math.floor(share*100)} % · ${(share*2.6).toFixed(1).replace('.',',')} из 2,6 ГБ. ${paused?'Продолжим с того же места.':'Окно можно закрыть, продолжим в следующий раз.'}`);
 put(b,share===null?'Скачать':paused?'Продолжить':'Приостановить');b.classList.toggle('primary',share===null||paused);
 fill(box.querySelector('canvas'),share??1);
}
const troubles={
 core:['Обработка остановилась. Записи можно читать и слушать, новые звонки и файлы — после перезапуска.','Перезапустить программу'],
 disk:['На диске D: осталось 0,4 ГБ. Этого хватит примерно на полтора часа звонка.','Выбрать другую папку'],
 nomic:['Микрофон не найден. Подключите его или выберите другой.','Обновить устройства']};

// --- the way of a call
function begin(fromTray=false){
 if($('record').disabled||!modelsReady||phase!=='idle')return;
 if(playing){playing=false;buttons()}
 phase='live';since=seconds();feedShown=-1;closedApp=false;
 if(fromTray)$('consent').checked=false;
 liveRow={day:'Сейчас',time:'Начался в 14:31',type:'Звонок',k:'live',title:'Звонок без названия',length:'ещё идёт',parts:[[0,.3],[1,.4],[2,.3]],live:true};
 const keeps=$('keeper').value==='local'||online();
 kinds.live={...call,title:liveRow.title,when:'',bare:!keeps,tabs:keeps?call.tabs:['Протокол']};
 records.unshift(liveRow);shelf();
 slim(false);$('callWin').hidden=false;visible(false);
 $('callWin').querySelector('[data-act=stop]').focus({preventScroll:true});
}
function keepCall(row){
 const keeps=!kinds.live.bare,title=keeps?'Монтаж стенда':'Давайте начнём с выставки…';
 $('consent').checked=false;
 kinds.fresh={...call,title,when:'Сегодня, 14:32',bare:!keeps};
 Object.assign(row,{k:'fresh',day:'Сегодня',time:'14:32',title,length:'1 минута 34 секунды',parts:speech('call'),has:keeps?'Протокол':''});
 delete row.live;
}
function stop(){
 if(phase!=='live')return;
 if(scene==='corecall'){leave();return} // The core saves the call when the program closes.
 // Someone reading another recording is not torn away from it.
 const reading=stage.dataset.main==='on'&&opened&&openedRow!==liveRow;
 phase='saving';$('callWin').hidden=true;held.clear();
 if(!reading){if(opened)toList();visible(true)}
 strips();setTimeout(()=>{
  const row=liveRow;phase='idle';liveRow=null;keepCall(row);shelf();
  if(reading){say('Звонок сохранён, он первый в списке');return}
  visible(true);openRecord(row,0);setOpen(true);
 },plain()?600:2000);
}
// Beside the main window the call is a strip, so that it covers nothing.
function slim(on){const b=$('callWin').querySelector('.fold');$('callWin').classList.toggle('slim',on);b.title=on?'Развернуть':'Свернуть в полосу';b.setAttribute('aria-label',b.title)}
const acts={
 stop,
 toMain(){if(phase==='live')slim(true);visible(true);if(opened&&openedRow===liveRow&&liveRow)toList()},
 toCall(){slim(false);$('callWin').hidden=false;visible(false)},
 fold(){slim(!$('callWin').classList.contains('slim'))},
 hide(){$('callWin').hidden=true;desk('Окно звонка свёрнуто, запись идёт')},
 live(){slim(true);visible(true);openRecord(liveRow);setOpen(true)},
 copy(){desk('Разговор скопирован')}
};
function desk(text){$('deskSays').textContent=text;clearTimeout(desk.timer);desk.timer=setTimeout(()=>$('deskSays').textContent='',6000)}
document.addEventListener('click',e=>{const act=e.target.closest('[data-act]')?.dataset.act;if(act)acts[act]()});

// Closing: nothing to lose means exit, a call goes on without this window, a queue asks.
function exit(){closedApp=true;visible(false);$('callWin').hidden=true;desk('Программа закрыта. В макете её откроет щелчок по значку')}
function leave(){if(liveRow){const x=liveRow;liveRow=null;phase='idle';if(opened)toList();keepCall(x);shelf()}exit()}
$('close').onclick=()=>{
 keepDraft();
 if(phase!=='idle'){visible(false);desk('Главное окно спрятано, запись идёт');return}
 const n=waiting().length;
 if(!n){exit();return}
 sheet(`<h2>Закрыть программу?</h2><p>${n===1?'Ещё распознаётся один файл':`Ещё не распознаны файлы: ${n}`}. Готовое сохранится, а продолжить можно будет из списка.</p><div class="acts"><button data-do="close">Отмена</button><button data-do="exit">Закрыть</button><button class="primary" data-do="tray">Доделать без окна</button></div>`,act=>{closeSheet();if(act==='exit')exit();else{visible(false);desk('Распознаём дальше. Окно откроется щелчком по значку')}});
 $('sheetBody').querySelector('.primary').focus({preventScroll:true});
};
win.querySelector('[aria-label="Свернуть"]').onclick=()=>{visible(false);desk('Окно свёрнуто')};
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
 if(closedApp){closedApp=false;visible(true)}
 else if($('trayMenu').hidden)trayMenu();else $('trayMenu').hidden=true;
};
$('trayMenu').onclick=e=>{
 const v=e.target.dataset.tray;if(!v)return;
 $('trayMenu').hidden=true;
 if(v==='main')acts.toMain();
 else if(v==='call')$('callWin').hidden=false;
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
$('models').querySelector('button').onclick=()=>{if(share===null)share=0;else paused=!paused;strips()};
$('band').querySelector('button').onclick=()=>{
 if(scene==='core')reload({state:'usual'});
 else if(scene==='disk')say('Откроется выбор папки записей');
 else{$('mic').querySelector('[data-none]')?.remove();$('mic').value='Гарнитура';$('band').hidden=true;strips();say('Гарнитура найдена')}
};
$('openFile').onclick=e=>{
 e.stopPropagation();
 const p=$('picker'),b=$('openFile').getBoundingClientRect(),w=win.getBoundingClientRect();
 p.hidden=!p.hidden;p.style.top=b.bottom-w.top+6+'px';p.style.right=Math.max(12,w.right-b.right)+'px';
 if(!p.hidden)p.querySelector('button').focus({preventScroll:true});
};
// The base file calls these by name, so a new version takes their place everywhere.
const baseHeading=heading;heading=function(){
 baseHeading();
 const live=opened&&!!liveRow&&openedRow===liveRow;
 win.dataset.live=live?'on':'off';
 if(win.dataset.list==='on')$('title').textContent='Стенограф';
 if(live)$('when').textContent='Идёт запись';
};
const baseState=recordState;recordState=function(x){
 if(x.live)return 'Записывается';
 if(phase==='live'&&!x.items&&x.progress!==undefined&&!x.halted&&!x.error)return 'Ждёт конца звонка';
 return baseState(x);
};
const baseShelf=shelf;shelf=function(){baseShelf();strips()};
$('find').oninput=()=>shelf();
const baseColor=recolor;recolor=function(){baseColor();strips();fill($('tray').firstElementChild,1)};
$('theme').onchange=$('palette').onchange=()=>recolor();

const held=new Map(); // Files wait for the end of a call.
function beat(){
 if(phase==='live'){
  for(const x of waiting()){if(!held.has(x))held.set(x,x.progress);x.progress=held.get(x)}
  const t=seconds()-since;
  put($('callWin').querySelector('.time'),clock(t));
  const b=$('going').querySelector('b');if(b)put(b,'Идёт запись, '+clock(t));
  callFeed();
  if(!$('callWin').hidden){
   $('callWin').querySelectorAll('[data-side]').forEach(c=>voiceRing(c,t));
   fill($('cwFeed').querySelector('canvas'),clamp(t/4),true);
   const [me,they]=$('callWin').querySelectorAll('.cw-sound small'),turn=talkTurn(t);
   put(me,turn==='me'?'слышно':'тихо');put(they,turn==='me'?'тихо':'слышно');
  }
 }
 if(phase==='saving')fill($('going').querySelector('canvas'),1,true);
 if(!modelsReady&&share!==null&&!paused&&!ask.has('share')){
  share=Math.min(1,share+(plain()?.04:.0015));models();
  if(share>=1){modelsReady=true;strips();$('record').focus({preventScroll:true});say('Модели готовы')}
 }
 if(plain())setTimeout(beat,500);else requestAnimationFrame(beat);
}

// --- the chosen state
if(!['queue','both'].includes(scene))for(const x of everything())if(x.progress!==undefined){delete x.progress;x.parts=[[1,.5],[2,.2],[1,.3]]}
if(scene==='first'||scene==='empty'){records.length=0;$('records').innerHTML=''}
if(scene==='first'||scene==='models'){modelsReady=false;if(ask.has('share'))share=parameter('share')}
if(scene==='nomic')$('mic').insertAdjacentHTML('afterbegin','<option value="" data-none selected>Не найден</option>');
if(troubles[scene]){$('band').hidden=false;[$('band').firstElementChild.textContent,$('band').lastElementChild.textContent]=troubles[scene]}
if(ask.has('keeper')){$('keeper').value=ask.get('keeper');$('consent').checked=ask.has('consent')}
if(ask.has('picks'))$('brief').click();
stage.dataset.main='on';recolor();shelf();heading();
if(['call','both','corecall','saved'].includes(scene)){begin();since=seconds()-parameter('sec',33);if(scene==='corecall'){$('cwBand').hidden=false;$('callWin').querySelector('.primary').textContent='Остановить и выйти'}}
if(scene==='both'){slim(true);visible(true)}
if(scene==='saved')stop();
if(ask.has('live'))acts.live();
if(ask.has('bar')&&scene==='call')acts.fold();
if(ask.has('menu'))trayMenu();
if(ask.has('ask'))$('close').click();
beat();
