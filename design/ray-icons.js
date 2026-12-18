// Small icons made of the same 24 rays as the sign, and the morph between them. Only a mock-up.
// A ray: centre x, y in a box from -1 to 1, angle a, half length h.
(()=>{
const N=24,TAU=2*Math.PI;
const radial=(a,r,h)=>({x:Math.sin(a)*r,y:-Math.cos(a)*r,a,h});
const tangent=(a,r,h)=>({x:Math.sin(a)*r,y:-Math.cos(a)*r,a:a+Math.PI/2,h});
const crest=a=>Math.pow(.5+.5*Math.cos(3*a),1.3);
const shapes={
 // The sign: an even ring, three crests inside, the tail is drawn apart.
 sign:()=>Array.from({length:N},(_,i)=>{const a=TAU*i/N,len=.15+.19*crest(a),R=.69;return radial(a,(.86-.1*len)*R,len/2*R)}),
 // The same sign from 48 thinner rays: a trial, the author asked for more elements.
 sign48:()=>Array.from({length:48},(_,i)=>{const a=TAU*i/48,len=.15+.19*crest(a),R=.69;return radial(a,(.86-.1*len)*R,len/2*R)}),
 // Gear: eight teeth outside, a ring of sixteen strokes inside.
 gear:()=>{const r=[];for(let i=0;i<8;i++){const a=TAU*i/8;r.push(radial(a-.13,.7,.1),radial(a+.13,.7,.1),tangent(a+TAU/16,.5,.2))}return r},
 // Record: a filled dot from two rings of strokes.
 rec:()=>Array.from({length:N},(_,i)=>i<8?tangent(TAU*i/8,.2,.09):tangent(TAU*(i-8)/16,.44,.1)),
 // List: three lines of strokes, the last one shorter.
 list:()=>Array.from({length:N},(_,i)=>{const line=Math.floor(i/8),k=i%8,len=line===2?.11:.15,x0=-.72;return{x:x0+k*(line===2?.13:.205)+.02,y:-.48+line*.48,a:Math.PI/2,h:line===2?.045:.075}}),
 // File: a page outline.
 file:()=>{const pts=[];const path=[[-.5,-.8],[.25,-.8],[.55,-.5],[.55,.8],[-.5,.8],[-.5,-.8]];let L=0;const seg=[];for(let i=0;i<path.length-1;i++){const [a,b]=[path[i],path[i+1]],l=Math.hypot(b[0]-a[0],b[1]-a[1]);seg.push([a,b,l]);L+=l}
  for(let i=0;i<N;i++){let d=(i+.5)/N*L;for(const [a,b,l] of seg){if(d<=l){const t=d/l;pts.push({x:a[0]+(b[0]-a[0])*t,y:a[1]+(b[1]-a[1])*t,a:Math.atan2(b[0]-a[0],-(b[1]-a[1])),h:L/N*.32});break}d-=l}}return pts},
};
// Match rays by their angle around the centre, so each one travels a short way.
const order=rays=>rays.map((r,i)=>({r,k:(Math.atan2(r.x,-r.y)+TAU)%TAU+i*1e-6})).sort((a,b)=>a.k-b.k).map(x=>x.r);
const cache={};const get=n=>cache[n]??=order(shapes[n]());
const lerp=(a,b,t)=>a+(b-a)*t;
const turn=(a,b,t)=>{let d=((b-a)%Math.PI+Math.PI*1.5)%Math.PI-Math.PI/2;return a+d*t}; // a ray has no direction
const ease=t=>t<.5?4*t*t*t:1-Math.pow(-2*t+2,3)/2;
// Draw shape `from` turning into `to` at t (0..1). Colour goes from ink to the sign's two colours.
// Shapes may have any number of rays: the larger set leads, the smaller one is shared
// by neighbours in angle order (two strokes meet in one). More rays, thinner strokes.
const isSign=name=>name.startsWith('sign');
// Some figures keep their own colour: recording is red (author, 19 Dec 2026). [light, dark]
const RED=[[209,36,47],[255,107,107]],inks={rec:RED};
// The sign's tail sits apart at 15/24 of the turn. Other shapes say where theirs is,
// or get one beside the drawing in the same direction, just past its edge.
const T0=TAU*15/N,tails={
 // In every figure the tail is a part with a meaning, never an extra mark.
 gear:{x:0,y:0,a:T0,h:.09},          // the axle
 rec:{x:0,y:0,a:T0,h:.05},           // the dot in the middle
 list:{x:-.88,y:-.48,a:T0,h:.045},   // the marker of the first line
 file:{x:.4,y:-.65,a:Math.atan2(.3,.3),h:.13}, // the folded corner
};
const tailOf=name=>{if(tails[name])return tails[name];if(isSign(name)){
  // As in the logo: the tail bends off the outer tip of the ray at 16/24 of the turn, toward the bottom.
  const R=.69,ra=TAU*16/24,len=.15+.19*crest(ra),tip=(.86-.1*len)*R+len/2*R,d=ra-.52,h=.085;
  return tails[name]={x:Math.sin(ra)*tip+Math.sin(d)*h,y:-Math.cos(ra)*tip-Math.cos(d)*h,a:d,h}}
 const r=get(name),dx=Math.sin(T0),dy=-Math.cos(T0);let far=0;for(const q of r)far=Math.max(far,q.x*dx+q.y*dy+Math.abs(q.h*(Math.sin(q.a)*dx-Math.cos(q.a)*dy)));
 const d=Math.min(.95,far+.16);return tails[name]={x:dx*d,y:dy*d,a:T0,h:.05}};
const width=rays=>.055*24/rays.length;
function draw(c,from,to,t,{alpha=1,ink}={}){
 let g=c.getContext('2d'),n=c.width,dk=matchMedia('(prefers-color-scheme:dark)').matches,A=dk?[157,176,255]:[43,70,196],B=dk?[99,214,214]:[0,128,140],I=ink??(dk?[246,243,239]:[23,21,19]);
 const own=k=>inks[k]?.[dk?1:0];if(!ink&&!isSign(from)&&own(from))I=own(from);const Ib=!ink&&own(to)?own(to):I;
 g.clearRect(0,0,n,n);g.lineCap='round';const e=ease(t),fa=get(from),fb=get(to),s=n/2,M=Math.max(fa.length,fb.length);
 const tint=(name,k,len)=>isSign(name)?(p=>A.map((x,j)=>x+(B[j]-x)*p))(.5+.5*Math.sin(TAU*k/len)):name===to?Ib:I;
 // Small icons: a line never gets thinner than 1.5 screen pixels, or 48 rays melt away.
 const css=c.getBoundingClientRect().width||n;g.lineWidth=Math.max(1.5*n/css,n*lerp(width(fa),width(fb),e));
 for(let i=0;i<M;i++){const ia=Math.floor(i*fa.length/M),ib=Math.floor(i*fb.length/M),a=fa[ia],b=fb[ib],x=lerp(a.x,b.x,e),y=lerp(a.y,b.y,e),ang=turn(a.a,b.a,e),h=lerp(a.h,b.h,e);
  const ca=tint(from,ia,fa.length),cb=tint(to,ib,fb.length),col=`rgb(${ca.map((v,j)=>Math.round(lerp(v,cb[j],e)))})`;
  g.globalAlpha=alpha;g.strokeStyle=col;
  const dx=Math.sin(ang)*h*s,dy=-Math.cos(ang)*h*s;g.beginPath();g.moveTo(s+x*s-dx,s+y*s-dy);g.lineTo(s+x*s+dx+.01,s+y*s+dy);g.stroke()}
 // The tail is the hero: it never appears or vanishes. Every figure uses it as one of its parts,
 // drawn in the accent colour, and it visibly travels from part to part.
 {const ta=tailOf(from),tb=tailOf(to),x=lerp(ta.x,tb.x,e),y=lerp(ta.y,tb.y,e),ang=turn(ta.a,tb.a,e),h=lerp(ta.h,tb.h,e),hop=Math.sin(Math.PI*e)*.12;
  const ta2=isSign(from)?A:own(from)||A,tb2=isSign(to)?A:own(to)||A;g.globalAlpha=alpha;g.strokeStyle=`rgb(${ta2.map((v,j)=>Math.round(lerp(v,tb2[j],e)))})`;g.lineWidth*=1.15;
  const X=x+Math.sin(T0)*hop,Y=y-Math.cos(T0)*hop,dx=Math.sin(ang)*h*s,dy=-Math.cos(ang)*h*s;g.beginPath();g.moveTo(s+X*s-dx,s+Y*s-dy);g.lineTo(s+X*s+dx+.01,s+Y*s+dy);g.stroke()}
 g.globalAlpha=1;
}
function morph(c,from,to,ms=320,opts){return new Promise(done=>{if(matchMedia('(prefers-reduced-motion:reduce)').matches){draw(c,from,to,1,opts);return done()}const t0=performance.now();const f=()=>{const p=Math.min(1,(performance.now()-t0)/ms);draw(c,from,to,p,opts);if(p<1)requestAnimationFrame(f);else done()};f()})}
// Extra shapes (variants from icon-variants.html) can be added by name.
const add=(name,fn,tail,ink)=>{shapes[name]=fn;delete cache[name];delete tails[name];if(tail)tails[name]=tail;if(ink==='red')inks[name]=RED};
window.RayIcons={draw,morph,add,get shapes(){return Object.keys(shapes)}};
})();
