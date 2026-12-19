// Turns a mock-up page into one window of windows.html: ?frame=<mode>&id=<window id>.
// Without ?frame the file does nothing, so old links keep working.
(()=>{
const q=new URLSearchParams(location.search),mode=q.get('frame');
if(!mode)return;
const id=q.get('id')||mode,inside=parent!==window,root=document.documentElement;
const targets={records:'#win',record:'#win',call:'#callWin',video:'#pop',minutes:'#big',settings:'#settings'};
const handlers={};
const post=(ev,data={})=>{if(inside)parent.postMessage({steno:1,id,ev,...data},'*')};
const Frame=window.Frame={mode,id,inside,post,on(cmd,fn){handlers[cmd]=fn}};
root.classList.add('framed');root.dataset.frame=mode;

const css=document.createElement('style');
css.textContent=`
html.framed,html.framed body{height:100%;margin:0;background:transparent!important;overflow:hidden!important}
.framed .top,.framed figcaption,.framed .taskbar,.framed .tray-menu{display:none!important}
.framed .stage,.framed .desk{position:static;min-height:0;height:auto;padding:0;background:none}
.framed .frame-target{position:fixed!important;inset:0!important;width:auto!important;height:auto!important;min-width:0!important;max-width:none!important;min-height:0!important;max-height:none!important;margin:0!important;resize:none!important;box-shadow:none!important;translate:none!important}
.framed[data-frame=minutes] figure:not(:has(#big)),.framed[data-frame=settings] .stack{display:none!important}
.framed[data-frame=video] .stage{position:fixed;left:-200vw;top:0;visibility:hidden}
`;
document.head.append(css);
const target=document.querySelector(targets[mode]);
target?.classList.add('frame-target');

// Palette for pages that have no palette of their own (the minutes window).
const accents={ink:['#2b46c4','#9db0ff','#fff','#0c1433'],sea:['#006d66','#5fd6c5','#fff','#04211e'],berry:['#ad1457','#ff8fb8','#fff','#33071a'],old:['#b53700','#ff7a3d','#fff','#1d0d04']};
function look(theme,palette){
 theme=theme||'';
 root.style.colorScheme=theme||'light dark';
 const t=document.getElementById('theme'),p=document.getElementById('palette')||document.getElementById('paint');
 if(t){
  const v=[...t.options].some(o=>o.value===theme)?theme:theme===''&&[...t.options].some(o=>o.value==='system')?'system':t.value;
  if(t.value!==v){t.value=v;t.dispatchEvent(new Event('change'))}
 }
 if(palette&&p&&[...p.options].some(o=>o.value===palette)){if(p.value!==palette){p.value=palette;p.dispatchEvent(new Event('change'))}}
 else if(palette&&!p&&accents[palette]){
  const [a,b,on,onDark]=accents[palette];
  root.style.setProperty('--accent',`light-dark(${a},${b})`);
  root.style.setProperty('--on-accent',`light-dark(${on},${onDark})`);
  root.style.setProperty('--tint',`light-dark(color-mix(in srgb,${a} 8%,transparent),color-mix(in srgb,${b} 14%,transparent))`);
 }
}
Frame.look=look;
look(q.get('theme'),q.get('palette'));
if(q.get('page'))document.querySelector(`[data-page="${q.get('page')}"]`)?.click();

// Dragging by the title bar moves the whole frame in windows.html.
const grips='.head,.cw-head,.ov-head,.upper';
let drag=null;
addEventListener('pointerdown',e=>{
 post('focus');
 const g=e.target.closest?.(grips);
 if(!g||e.button||e.target.closest('button,input,select,textarea,a,label,[role=tab],canvas'))return;
 drag={x:e.screenX,y:e.screenY};g.setPointerCapture(e.pointerId);post('dragstart');
},true);
addEventListener('pointermove',e=>{if(drag)post('drag',{dx:e.screenX-drag.x,dy:e.screenY-drag.y})},true);
const drop=()=>{if(drag){drag=null;post('dragend')}};
addEventListener('pointerup',drop,true);addEventListener('pointercancel',drop,true);
addEventListener('dblclick',e=>{const g=e.target.closest?.(grips);if(g&&!e.target.closest('button,input,select,canvas'))post('maximize')},true);
let typed=0;
addEventListener('keydown',()=>{if(performance.now()-typed>800){typed=performance.now();post('focus',{keys:1})}},true);

// Title bar buttons belong to windows.html.
Frame.wire=(selector,ev,scope=document)=>{
 const b=typeof selector==='string'?scope.querySelector(selector):selector;
 if(!b)return;
 b.addEventListener('click',e=>{e.stopImmediatePropagation();e.preventDefault();post(ev)},true);
};
if(mode==='minutes'){
 const head=target.querySelector('.head');
 Frame.wire(head.querySelector('[aria-label="Закрыть"]'),'close');
 Frame.wire(head.querySelector('[aria-label="Свернуть"]'),'minimize');
 Frame.wire(head.querySelector('[aria-label="Развернуть"]'),'maximize');
 target.querySelector('[aria-label="Закрыть"]').title='Закрыть окно протокола. Протокол ведётся дальше';
}
if(mode==='records'){
 const head=target.querySelector('.head');
 Frame.wire(head.querySelector(':scope>[aria-label="Свернуть"]'),'minimize');
 Frame.wire(head.querySelector(':scope>[aria-label="Развернуть"]'),'maximize');
}
if(mode==='record'){
 const head=target.querySelector('.head');
 Frame.wire(head.querySelector(':scope>[aria-label="Свернуть"]'),'minimize');
 Frame.wire('#close','close');
 Frame.wire('#toList','list');
}
if(mode==='settings'){
 Frame.wire('#close','close');
 addEventListener('keydown',e=>{if(e.key==='Escape'){e.stopImmediatePropagation();post('close')}},true);
}

addEventListener('message',e=>{
 const m=e.data;if(!m||!m.steno||!m.cmd)return;
 if(m.cmd==='look')look(m.theme,m.palette);
 handlers[m.cmd]?.(m);
});
// Pages with more to set up post 'ready' themselves.
if(!['records','record','call','video'].includes(mode))addEventListener('load',()=>post('ready'));
})();
