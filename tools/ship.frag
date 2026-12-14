#version 300 es
// The pirate ship of the app logo, after Blackbeard's: black hull, torn black sails, storm at dusk.
// It is a ray marched 3D scene. Rendered by render_ship.mjs.
precision highp float;
uniform vec2 res;
uniform float small; // 1 = version for tiny icons: no thin ropes, heavier masts, closer crop, brighter
out vec4 outColor;

const vec3 SUN = normalize(vec3(.02, .52, .80));
float hash(vec2 p){ p=fract(p*vec2(123.34,456.21)); p+=dot(p,p+45.32); return fract(p.x*p.y); }
float noise(vec2 p){ vec2 i=floor(p),f=fract(p); f=f*f*(3.-2.*f);
  return mix(mix(hash(i),hash(i+vec2(1,0)),f.x),mix(hash(i+vec2(0,1)),hash(i+vec2(1,1)),f.x),f.y); }
float fbm(vec2 p){ float s=0.,a=.5; for(int i=0;i<6;i++){ s+=a*noise(p); p=mat2(1.6,1.2,-1.2,1.6)*p; a*=.5; } return s; }
float cap(vec3 p, vec3 a, vec3 b, float r0, float r1){ vec3 q=p-a,e=b-a; float h=clamp(dot(q,e)/dot(e,e),0.,1.); return length(q-e*h)-mix(r0,r1,h); }
float box(vec3 p, vec3 b){ vec3 q=abs(p)-b; return length(max(q,0.))+min(max(q.x,max(q.y,q.z)),0.); }

vec2 best;                 // distance, material
void add(float d, float m){ if(d<best.x) best=vec2(d,m); }
// materials: 1 hull, 2 sail, 3 spars, 4 gold, 5 iron, 6 rope, 7 flag, 8 deck, 9 sail with emblem, 10 port inside, 11 bone, 12 lantern

float deckY(float x){
  float y=.70+.035*x*x;
  y+=.42*smoothstep(-1.15,-1.22,x)+.36*smoothstep(-2.15,-2.22,x)+.26*smoothstep(1.75,1.82,x);
  return y;
}
float beam(float x, float y){
  float xb=2.75+.42*clamp(y+.3,-.6,1.8);
  float u=clamp((x-.1)/(xb-.1),0.,1.2);
  float front=1.-pow(u,2.3);
  float rear=mix(.74,1.,smoothstep(-3.1,-.6,x));
  float v=clamp((y+1.0)/1.15,0.,1.);
  return .86*front*rear*sqrt(v)*(1.-.14*smoothstep(.35,1.9,y));
}
const float BR=.60; // how far the yards are turned towards the viewer
vec3 toSail(vec3 p,float mx){ p.x-=mx; float c=cos(BR),s=sin(BR); return vec3(c*p.x+s*p.z,p.y,-s*p.x+c*p.z); }

void sail(vec3 q,float y0,float y1,float w0,float w1,float depth,float m){
  // cheap bound first
  float bd=box(q-vec3(depth*.5,(y0+y1)*.5,0.),vec3(depth*.6+.05,(y1-y0)*.5+.1,w0+.1));
  if(bd>.5){ add(bd,m); return; }
  float v=clamp((q.y-y0)/(y1-y0),0.,1.), w=mix(w0,w1,v)-.07*sin(v*3.1416), u=q.z/w;
  float foot=y0+.16*(1.-u*u);                       // arched lower edge
  float seed=y0*7.3+w0*3.1, H=y1-y0;
  float rip=noise(vec2(q.z*5.5+seed,seed)), rip2=noise(vec2(q.z*17.+seed,2.));
  foot+=H*((m==9.?.0:.42-.32*small)*smoothstep(.60,.95,rip)+.07*rip2);   // long tears and a frayed hem
  w-=.10*noise(vec2(q.y*6.+seed,5.))+.03*noise(vec2(q.y*21.,seed));
  float hole=(noise(q.zy*3.3+seed)*.75+noise(q.zy*11.+seed)*.25-(m==9.?.86:.79+.2*small))*.22; // shot holes
  float ph=(v*.80+.20)*3.1416, bell=sin(ph);
  float belly=depth*(1.-min(u*u,1.)*.85), sy=belly*cos(ph)*2.51/H, sz=depth*1.7*min(abs(u),1.)/w*bell;
  float X=depth*(1.-min(u*u,1.)*.85)*bell;
  X+=.016*sin(u*8.+v*2.)*(1.-v)*smoothstep(0.,.3,v);
  float d=(abs(q.x-X)-.012)/sqrt(1.+sy*sy+sz*sz);
  d=max(d*.85,max((abs(q.z)-w)*.7,max((foot-q.y)*.35,q.y-y1)));
  d=max(d,hole);
  add(d,m);
  add(cap(q,vec3(-.03,y1+.03,-w1-.14),vec3(-.03,y1+.03,w1+.14),.035+.02*small,.035+.02*small),3.);
}
void tri(vec3 p, vec3 a, vec3 b, vec3 c){ // jib
  vec3 n=normalize(cross(b-a,c-a)); vec3 ce=(a+b+c)/3.;
  float r=length(p-ce); if(r>2.6){ add(r-2.1,2.); return; }
  float bulge=.16*exp(-r*r*1.3); float d=abs(dot(p-a,n)+bulge)-.012;
  vec3 e0=normalize(cross(b-a,n)),e1=normalize(cross(c-b,n)),e2=normalize(cross(a-c,n));
  d=max(d*.8,max(dot(p-a,e0),max(dot(p-b,e1),dot(p-c,e2)))); add(d,2.);
}
void mast(vec3 p,float x,float h,float r){ add(cap(p,vec3(x,.4,0),vec3(x-.08,h,0),r*(1.+.5*small),r*(.45+.5*small)),3.); }
void shrouds(vec3 p,float x,float h){
  vec3 q=vec3(p.x,p.y,abs(p.z)); float r=.0105;
  float b=beam(x,.9)+.05;
  float y0=deckY(x)+.05;
  for(int i=0;i<4;i++){ float f=float(i)*.17-.42; add(cap(q,vec3(x+f,y0,b),vec3(x-.04,h,.05),r,r),6.); }
  // ratlines
  float t=clamp((q.y-y0)/(h-y0),0.,1.);
  float zz=mix(b,.05,t), xc=mix(x-.165,x-.04,t), hw=mix(.26,0.,t);
  float ry=abs(mod(q.y,.15)-.075);
  float d=length(vec2(ry,(q.z-zz)*.95)); d=max(d-.006,max(abs(q.x-xc)-hw,max(y0-q.y,q.y-h))); add(d*.8,6.);
}

float hull(vec3 p){
  float top=deckY(p.x)+.20, b=beam(p.x,p.y);
  float az=abs(p.z);
  float d=(az-b)*.72;
  d=max(d,max(p.y-top,max(-p.x-3.0-.18*(p.y-.5),-p.y-1.)));
  float inner=max((az-b+.07)*.72,deckY(p.x)-p.y);   // hollow above the deck
  d=max(d,-inner);
  return d;
}
// mast x, lower and upper edge, depth of the belly / half widths, material
const vec4 SA[8]=vec4[8](vec4(1.72,1.5,2.75,0.62),
  vec4(1.72,2.86,3.92,0.56),
  vec4(1.72,4.02,4.72,0.36),
  vec4(-0.18,1.48,2.98,0.7),
  vec4(-0.18,3.1,4.45,0.6),
  vec4(-0.18,4.56,5.38,0.4),
  vec4(-2.08,2.1,3.1,0.36),
  vec4(-2.08,3.2,4.1,0.32));
const vec3 SB[8]=vec3[8](vec3(1.16,1.02,2.),vec3(1.02,0.78,2.),vec3(0.76,0.55,2.),vec3(1.34,1.18,2.),vec3(1.2,0.92,9.),vec3(0.88,0.62,2.),vec3(0.95,0.82,2.),vec3(0.8,0.56,2.));
const vec2 SH[3]=vec2[3](vec2(1.75,3.95),vec2(-.15,4.5),vec2(-2.05,3.2));
const vec3 RO[12]=vec3[12](vec3(4.45,1.95,0),vec3(1.68,4.9,0), vec3(1.68,4.9,0),vec3(-.2,5.6,0), vec3(1.75,3.0,0),vec3(-.15,4.5,0),
  vec3(-.2,5.0,0),vec3(-2.1,4.3,0), vec3(-2.1,4.3,0),vec3(-3.1,1.9,0), vec3(4.45,1.95,0),vec3(3.2,.5,0));
vec2 map(vec3 p){
  best=vec2(1e3,0.);
  float bb=box(p-vec3(.0,.55,0.),vec3(3.6,1.8,1.05));
  if(bb>.4) add(bb,1.);
  else{
    float b=beam(p.x,p.y), az=abs(p.z), h=hull(p);
    float st=min(abs(p.x+1.185),min(abs(p.x+2.185),abs(p.x-1.785))), k=mix(.16,1.,smoothstep(.06,.5,st)); h*=k; // deck steps are steep: go slowly
    // gun ports
    float gx=clamp(round((p.x+.0)/.62),-3.,2.)*.62; float gy=.30+.035*gx*gx*.7;
    vec3 g=vec3(p.x-gx,p.y-gy,az-beam(gx,gy));
    float port=box(g,vec3(.115,.105,.12));
    if(-port>h-.001) add(max(h,-port),10.); else add(max(h,-port),1.);
    add(box(g-vec3(0.,.17,.07),vec3(.125,.018,.10)),3.);
    add(max(cap(g,vec3(0,0,-.1),vec3(0,0,.20),.062,.05),-cap(g,vec3(0,0,.1),vec3(0,0,.3),.026,.026)),5.);
    // deck
    add(max((az-b+.05)*.7,abs(p.y-deckY(p.x)+.02)-.02)*k+step(3.,-p.x)*.1,8.);
    // wales and rail that follow the sheer
    float sh=.035*p.x*p.x, ends=max(p.x-3.15,-p.x-3.05);
    add(max(length(vec2(az-b,(p.y-.52-sh)))-.045,ends)*.7,4.);
    add(max(length(vec2(az-b,(p.y-.10-sh*.8)))-.045,ends)*.7,3.);
    add(max(length(vec2(az-b+.02,(p.y-deckY(p.x)-.21)))-.045,ends)*.6*k,4.);
    // figurehead
    { vec3 k=p-vec3(3.30,1.06,0.); k.z=abs(k.z); float d=length(k*vec3(.95,1.,1.1))-.17;
      d=min(d,box(k-vec3(.06,-.17,0.),vec3(.07,.07,.065))-.02); d=max(d,-(length(k-vec3(.135,-.01,.085))-.062)); d=max(d,-(length(k-vec3(.19,-.09,0.))-.028)); add(d*.8,11.); }
    add(cap(p,vec3(3.0,.55,0),vec3(3.25,.92,0),.07,.08),1.);
    // stern lantern
    add(box(p-vec3(-2.95,2.28,.45),vec3(.07,.11,.07))-.03,12.); add(cap(p,vec3(-2.95,2.42,.45),vec3(-2.95,2.50,.45),.09,.02),5.); add(cap(p,vec3(-2.95,1.8,.45),vec3(-2.95,2.15,.45),.03,.03),5.);
  }
  mast(p,1.75,5.05,.085); mast(p,-.15,5.85,.10); mast(p,-2.05,4.45,.075);
  add(cap(p,vec3(2.5,1.05,0),vec3(4.45,1.95,0),.075+.03*small,.035+.03*small),3.);
  for(int i=0;i<8;i++) sail(toSail(p,SA[i].x),SA[i].y,SA[i].z,SB[i].x,SB[i].y,SA[i].w,SB[i].z);
  tri(p,vec3(4.30,1.98,.02),vec3(2.25,4.05,.02),vec3(2.95,1.78,.30));
  // crow's nest
  { vec3 c=p-vec3(-.15,3.03,0.); float d=max(abs(length(c.xz)-.19)-.02,abs(c.y)-.10); add(d,3.); }
  // flag, flying with the wind
  { vec3 f=p-vec3(-.23,5.62,0.); float s=sin(BR),c=cos(BR); vec3 r=vec3(c*f.x-s*f.z,f.y,s*f.x+c*f.z);
    float L=1.0+.25*small,H=.26+.08*small; r.y-=H*.3; float a=clamp(-r.x/L,0.,1.); float d=abs(r.z-.11*a*sin(a*8.+.6))-.012;
    d=max(d*.6,max(r.x,max(-r.x-L,abs(r.y+.10*a)-H+.10*a*noise(vec2(r.x*9.,3.))))); d=max(d,(-r.x-L+.22*noise(vec2(r.y*13.,7.)))*.4); add(d,7.); }
  if(small<.5){
    for(int i=0;i<3;i++) shrouds(p,SH[i].x,SH[i].y);
    for(int i=0;i<6;i++) add(cap(p,RO[2*i],RO[2*i+1],.010,.010),6.);
  }
  return best;
}
vec3 normalAt(vec3 p){ vec3 n=vec3(0.); for(int i=0;i<4;i++){ vec3 e=.5773*(2.*vec3(float(((i+3)>>1)&1),float((i>>1)&1),float(i&1))-1.); n+=e*map(p+.0015*e).x; } return normalize(n); }
vec2 march(vec3 o, vec3 d, float far, int n){
  float t=.02; for(int i=0;i<n;i++){ vec2 h=map(o+d*t); if(h.x<.0012+.00012*t) return vec2(t,h.y); t+=h.x*.82; if(t>far) break; } return vec2(-1.);
}
float shadow(vec3 o, vec3 d){ float s=1.,t=.05; for(int i=0;i<110;i++){ float h=map(o+d*t).x; s=min(s,10.*h/t); if(s<.01) return 0.; t+=clamp(h*.5,.015,.3); if(t>8.) break; } return s*s*(3.-2.*s); }
float ao(vec3 p, vec3 n){ float s=0.,w=1.; for(int i=1;i<=5;i++){ float h=.07*float(i); s+=(h-map(p+n*h).x)*w; w*=.72; } return clamp(1.-1.15*s,0.,1.); }

vec3 sky(vec3 d){
  float y=max(d.y,0.);
  vec3 c=mix(vec3(.62,.19,.035),vec3(.17,.075,.055),smoothstep(.01,.12,y)); c=mix(c,vec3(.020,.028,.040),smoothstep(.07,.20,y));
  vec2 uv=d.xz/(d.y+.16); float cl=smoothstep(.40,.66,fbm(uv*vec2(1.1,1.5)+3.7+.6*fbm(uv*1.7)));
  vec3 lit=mix(vec3(.20,.055,.025),vec3(.007,.010,.015),smoothstep(.0,.13,y));
  c=mix(c,lit,cl*.75*(1.-.5*small));
  vec3 g=normalize(vec3(-.56,.085,-.83)); float s=max(dot(d,g),0.);
  c+=vec3(1.,.50,.16)*(.16*pow(s,40.)+.62*pow(s,190.))*(1.-.45*cl);
  return c;
}
float skull(vec2 p){ // <0 inside; p roughly -1..1
  p.x=abs(p.x);
  float d=length(p*vec2(1.,1.08)-vec2(0,.22))-.46;
  vec2 j=abs(p-vec2(0,-.26))-vec2(.24,.17); d=min(d,length(max(j,0.))+min(max(j.x,j.y),0.)-.05);
  d=max(d,-(length((p-vec2(.19,.15))*vec2(1.,.92))-.135));
  d=max(d,-max(abs(p.x)-.07*(1.-(p.y+.12)*5.),abs(p.y+.06)-.08));
  if(p.y<-.27) d=max(d,-(abs(mod(p.x+.06,.12)-.06)-.014));
  for(int i=0;i<2;i++){ float s=i==0?1.:-1.; vec2 a=vec2(-.78,-.50),b=vec2(.78,-.98); vec2 q=p; if(s<0.) q.x=-q.x;
    vec2 e=b-a; float h=clamp(dot(q-a,e)/dot(e,e),0.,1.); float bn=length(q-a-e*h)-.065;
    bn=min(bn,min(length(q-a-vec2(-.02,.07)),length(q-a-vec2(-.04,-.07)))-.085); bn=min(bn,min(length(q-b-vec2(.02,.07)),length(q-b-vec2(.04,-.07)))-.085);
    d=min(d,bn); }
  return d;
}
vec3 shade(vec3 o, vec3 d, float t, float m, bool full){
  vec3 p=o+d*t, n=normalAt(p); if(dot(n,d)>0.) n=-n;
  vec3 a=vec3(.5); float rough=.0, gloss=20.; float trans=0.;
  if(m==1.||m==10.){
    float row=(p.y-.035*p.x*p.x)/.085; float id=floor(row); float seam=smoothstep(.0,.12,fract(row))*smoothstep(1.,.88,fract(row));
    float bx=fract(p.x*.55+hash(vec2(id,3.))); seam*=smoothstep(0.,.012,bx);
    float gr=fbm(vec2(p.x*3.,p.y*42.+id*7.));
    a=mix(vec3(.010,.008,.008),vec3(.058,.040,.030),gr)*(.75+.5*hash(vec2(id,floor(p.x*.55+hash(vec2(id,3.))))));
    a*=mix(.35,1.,seam); if(p.y>.56+.035*p.x*p.x) a=mix(a,vec3(.16,.018,.012)*(.4+.9*gr),.55*smoothstep(.02,.0,abs(p.y-.66-.035*p.x*p.x)-.07));
    a*=mix(.45,1.,smoothstep(-.2,.2,p.y+.1*fbm(p.xy*4.))); rough=.25;
    if(m==10.) return vec3(1.,.13,.012)*.9*(.6+.6*fbm(p.xy*9.));
    a*=mix(.55,1.1,fbm(p.xy*vec2(1.3,2.2)+9.)*1.5); a=mix(a,vec3(.10,.12,.09),.35*smoothstep(.15,-.1,p.y)); a*=.78-.40*small;
  } else if(m==2.||m==9.){
    bool mainTop=m==9.; vec3 q=toSail(p,-.18);
    vec3 q2=toSail(p,0.); float st=abs(fract(q2.z*3.6)-.5);
    float cloth=fbm(p.yz*vec2(3.,5.)+p.x)*.5+fbm(p.yx*22.)*.22;
    a=mix(vec3(.016,.016,.018),vec3(.062,.055,.052),smoothstep(.15,.75,cloth)); a*=mix(.84,1.,smoothstep(.0,.035,st));
    a*=.93+.07*smoothstep(.0,.04,abs(fract(p.y*1.55)-.5));
    if(mainTop){ vec2 uv=(q.yz*vec2(1.,-1.)).yx; uv=(uv-vec2(0.,3.86))/(.60+.22*small); uv.x=-uv.x;
      float k=skull(uv); a=mix(vec3(.80,.74,.62)*mix(.45,1.,smoothstep(.30,.50,fbm(uv*5.+2.))),a,smoothstep(-.012,.012,k)); }
    a*=mix(1.,.72,smoothstep(.50,.72,fbm(p.zy*1.7+p.x*.6+5.))); a*=1.-.45*small; trans=.9;
  } else if(m==3.){ a=mix(vec3(.022,.016,.013),vec3(.085,.055,.036),fbm(p.xy*vec2(9.,3.)*2.)); rough=.2; }
  else if(m==4.){ a=vec3(.20,.10,.025)*(.5+.4*fbm(p.xy*14.)); rough=.7; gloss=34.; }
  else if(m==11.){ a=vec3(.46,.40,.30)*(.6+.5*fbm(p.xy*12.)); rough=.15; }
  else if(m==12.) return vec3(1.,.30,.04)*1.5;
  else if(m==5.){ a=vec3(.045,.05,.055); rough=.8; gloss=40.; }
  else if(m==6.){ a=vec3(.045,.034,.026); }
  else if(m==7.){ a=vec3(.014,.014,.017); rough=.06; vec3 g=p-vec3(-.23,5.62,0.); vec2 uv=vec2(cos(BR)*g.x-sin(BR)*g.z,g.y); uv=(uv-vec2(-.5-.12*small,.03))/(.24+.07*small); a=mix(vec3(.62,.58,.50),a,smoothstep(-.02,.02,skull(uv))); }
  else if(m==8.){ a=vec3(.38,.23,.12)*(.6+.4*smoothstep(.0,.15,abs(fract(p.z*8.)-.5))); }
  float nl=dot(n,SUN), dif=max(nl,0.), sh=full?shadow(p+n*(m==2.||m==9.?.09:.014),SUN):1., oc=full?ao(p,n):.8;
  vec3 sunC=vec3(1.0,.80,.54)*2.1, amb=mix(vec3(.24,.12,.07),vec3(.26,.32,.40),n.y*.5+.5);
  vec3 back=vec3(1.,.45,.16)*max(dot(n,normalize(vec3(-.80,.1,-.42))),0.)*.8;
  vec3 c=a*(sunC*dif*sh+amb*oc*1.05+back*oc);
  c+=a*trans*vec3(1.,.68,.36)*oc*.42;                                 // light through the cloth
  vec3 hv=normalize(SUN-d); c+=sunC*rough*pow(max(dot(n,hv),0.),gloss)*sh*(m==4.?vec3(1.,.75,.35):vec3(.6));
  float fr=pow(1.-max(dot(n,-d),0.),4.); c+=vec3(1.,.42,.12)*pow(1.-max(dot(n,-d),0.),2.5)*.16*oc;  // fire-lit rim
  vec3 la=vec3(-2.95,2.28,.45)-p; c+=a*vec3(1.,.5,.14)*2.2*max(dot(n,normalize(la)),0.)/(.12+dot(la,la)*1.5);
  c+=fr*rough*.35*sky(reflect(d,n))*oc;
  return c;
}
float wave(vec2 p){ float h=0.; h+=.15*sin(p.x*.75+p.y*.45)+.06*sin(p.x*-.6+p.y*1.4+1.); h+=.20*(fbm(p*.95+2.)-.5); h+=.07*(1.-abs(2.*noise(p*3.1)-1.))+.03*noise(p*8.); return h; }
vec3 water(vec3 o, vec3 d){
  float t=-o.y/d.y; vec3 p;
  for(int i=0;i<5;i++){ p=o+d*t; t-=(p.y-wave(p.xz)*.8)/min(d.y,-.05)*.6; } p=o+d*t;
  float e=.012+.0016*t; float h=wave(p.xz);
  vec3 n=normalize(vec3(h-wave(p.xz+vec2(e,0.)),e*1.25,h-wave(p.xz+vec2(0.,e))));
  n=normalize(mix(n,vec3(0,1,0),smoothstep(18.,70.,t)*.85));
  float fr=.03+.97*pow(1.-max(dot(n,-d),0.),5.);
  vec3 r=reflect(d,n); r.y=abs(r.y)+.01; r=normalize(r);
  vec3 refl=sky(r); vec2 hit=march(p+n*.05,r,9.,70); if(hit.x>0.) refl=shade(p+n*.05,r,hit.x,hit.y,false)*.75;
  vec3 deep=mix(vec3(.004,.016,.022),vec3(.014,.060,.066),smoothstep(-.1,.28,h));
  vec3 c=mix(deep,refl,clamp(fr*1.15,0.,1.));
  float s=shadow(p+vec3(0,.04,0),SUN); c*=mix(.6,1.,s);
  c+=vec3(1.,.8,.5)*pow(max(dot(n,normalize(SUN-d)),0.),180.)*1.6*s;
  // foam: along the hull, the bow wave and the wake, and on crests
  float side=abs(p.z)-beam(p.x,.05); if(p.x<-3.) side=max(side,0.)+0.;
  float bowD=length((p.xz-vec2(2.75,0.))*vec2(.75,1.));
  float f=exp(-max(side,0.)*5.5)*step(-3.3,p.x)*step(p.x,3.1)+1.1*exp(-bowD*1.9);
  float vee=abs(abs(p.z)-(.25+(2.9-p.x)*.34)); f+=.55*exp(-vee*5.)*step(p.x,2.9)*smoothstep(-7.,1.,p.x);
  float fn=fbm(p.xz*4.5)*.65+fbm(p.xz*13.)*.45; float foam=smoothstep(.42,.80,f*1.0+fn*.72-.22)*clamp(f*1.8,0.,1.);
  foam+=.35*smoothstep(.19,.27,h)*smoothstep(.45,.7,fn);
  c=mix(c,vec3(.72,.68,.62)*mix(.55,1.05,s),clamp(foam,0.,.95));
  return mix(c,sky(normalize(vec3(d.x,.012,d.z))),smoothstep(16.,95.,t));
}
vec3 render(vec2 uv){
  float az=1.02, el=.085; vec3 tgt=mix(vec3(.62,2.50,0.),vec3(.42,2.72,0.),small);
  vec3 dir=vec3(cos(az)*cos(el),sin(el),sin(az)*cos(el)); vec3 o=tgt+dir*19.;
  vec3 f=-dir, r=normalize(cross(f,vec3(0,1,0))), u=cross(r,f);
  float roll=.035; vec2 w=uv; uv=mat2(cos(roll),sin(roll),-sin(roll),cos(roll))*uv;
  float z=mix(.222,.190,small); vec3 d=normalize(f+(r*uv.x+u*uv.y)*z);
  vec2 hit=march(o+d*11.,d,17.,260);
  vec3 c; float tw=d.y<-.0005?-o.y/d.y:1e5; 
  bool ship=hit.x>0. && (o+d*(hit.x+11.)).y>wave((o+d*(hit.x+11.)).xz)*.8;
  if(ship) c=shade(o+d*11.,d,hit.x,hit.y,true); else if(d.y<-.0005) c=water(o,d); else c=sky(d);
  c*=1.-.20*dot(w,w)*.6;
  c=c*(1.02+.16*small); c=(c*(2.51*c+.03))/(c*(2.43*c+.59)+.14); // filmic
  return pow(clamp(c,0.,1.),vec3(1./2.2));
}
void main(){
  vec3 c=vec3(0.); for(int i=0;i<4;i++){ vec2 j=vec2(float(i%2),float(i/2))*.5+.25; c+=render(((gl_FragCoord.xy-.5+j)/res)*2.-1.); }
  outColor=vec4(c/4.,1.);
}
