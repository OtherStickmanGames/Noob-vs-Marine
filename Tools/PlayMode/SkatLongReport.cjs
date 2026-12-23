// Reads files captured by SkatLongMatch.cs in Unity Play Mode. No Unity or game logic here.
const fs = require('node:fs');
// node Tools/PlayMode/SkatLongReport.cjs [mapIndex ...] [--baseline] [--turns]
// Baseline input is read-only. Reapply the same thresholds to both samples.
const turns = process.argv.includes('--turns');
const root = turns ? 'Library/SkatTurnFinal/' : 'Library/SkatRepeatLogs/';
const baseline = turns ? 'Library/SkatRepeatLogs/' : 'Library/SkatLongMatches/';
const names = ['Без Вариантов','Холод','Мини Пилоны','Противостояние','Каньон','Гробница','Лунная долина','Забытое святилище'];
const slotName = i => 'AB'[i%2] + (1+(i>>1));
const xy = (a,b) => Math.hypot(a.x-b.x,a.z-b.z);
const rounded = (v,d=2) => +v.toFixed(d);
const unique = x => [...new Set(x)];
const sum = arr => arr.reduce((a,b)=>a+b,0);
const mean = arr => sum(arr)/arr.length;
function stats(arr,budget){
  if(!arr.length) return {n:0};
  let a=arr.slice().sort((a,b)=>a-b);
  const pct = p => rounded(a[Math.floor(p*a.length)],4);
  const over = budget==null ? 0 : a.filter(x=>x>budget).length;
  return {n:a.length,avg:rounded(mean(a),4),median:pct(.5),p95:pct(.95),p99:pct(.99),max:rounded(a.at(-1),4),
    ...(budget!=null ? {over,share:rounded(100*over/a.length)} : {})};
}
function readFrames(file){
  const bytes=fs.readFileSync(file+'.bin');
  const frames=[];
  for(let i=0; i+40<=bytes.length; i+=40){
    const v=j=>bytes.readFloatLE(i+4*j);
    const n=j=>bytes.readInt32LE(i+4*j);
    frames.push({t:v(0),ms:v(1),main:v(2),work:v(3),batch:v(4),integrity:v(5),nav:v(6),pieces:n(7),req:n(8),gap:n(9)});
  }
  return frames;
}
function readPositions(file){
  let [header,...lines]=fs.readFileSync(file+'.tsv','utf8').trimEnd().split(/\r?\n/);
  const keys=header.split('\t');
  const rows=Array.from({length:6},()=>[]);
  for(let line of lines){
    let fields=line.split('\t');
    if(fields.length!==keys.length && fields[4]!=='missing') continue;
    let a=Object.fromEntries(fields.map((v,i)=>[keys[i],isNaN(v)?v:Number(v)]));
    rows[a.slot].push(a);
  }
  return rows;
}
function measure(file,map){
  const finished = fs.existsSync(file+'.json');
  const meta=finished?JSON.parse(fs.readFileSync(file+'.json','utf8')):null;
  const rows=readPositions(file), frames=readFrames(file);
  if(!frames.length || rows.some(a=>!a.length)) return;
  const t=frames.at(-1).t;
  if(meta && (meta.frames!==frames.length || meta.map!==map || frames.some((f,i)=>i && f.t<frames[i-1].t)
      || meta.slots!==6 || meta.seconds<300 || meta.warmup!==10 || !Number.isInteger(meta.bots) || meta.bots<=0 || meta.bots%2
      || meta.batches!==frames.filter(f=>f.batch>0).length || rows.some(a=>a.at(-1).time<299)))
    throw Error('Incomplete frame log / match settings: '+file);
  const stalls=[],loops=[],cars=[],paths=[],trips=[],dismounts=[];
  function diagnose(segment,after,kind){
    const first=segment[0], last=segment.at(-1), slot=slotName(first.slot);
    const duration=last.time-first.time;
    const ending=after?.state;
    let outcome = !after?'end':ending==='exit'||ending==='leaving'?'exit':
      ending==='disabled'?'disabled':after.driver!==last.driver?'loss':ending==='active'?'moved':ending;
    const info={
      map:map,slot,driver:first.driver,car:first.car,start:rounded(first.time),end:rounded(last.time),duration:rounded(duration),
      routeBlocked:segment.some(r=>r.routeBlocked===1) || (after?.car===first.car && after.routeBlocked===1),
      x:rounded(mean(segment.map(r=>r.x)),1),y:rounded(mean(segment.map(r=>r.y)),1),z:rounded(mean(segment.map(r=>r.z)),1),
      goal:[first.gx,first.gy,first.gz], orders:unique(segment.map(r=>r.order)),outcome,kind,
      plans:last.plans-first.plans,
      searchMax:Math.max(...segment.map(r=>r.visits)),recovery:segment.some(r=>r.recover||r.multi===1),
      lastSearch:[last.visits,last.heap,last.multi,last.wide],
      exitSearch:outcome==='exit'?[after.visits,after.heap,after.multi,after.wide]:null,
      maxIdle:rounded(Math.max(...segment.map(r=>r.idle))),
      phases:unique(segment.map(r=>r.phase).filter(v=>v!=='None')),near:segment.reduce((mask,r)=>mask|r.nearby,0),
      traffic:segment.some(r=>r.traffic||r.avoid),meeting:segment.some(r=>r.meeting),
      searching:rounded(segment.filter(r=>r.searching).length/segment.length,2),
      clear:segment.some(r=>r.clearing), maxSpeed:Math.max(...segment.map(r=>r.speed)),
      straight:rounded(xy(first,last)),path:rounded(sum(segment.map((r,i)=>i?xy(segment[i-1],r):0))),
      failed:Math.max(...segment.map(r=>r.failed)),wideBlocked:segment.some(r=>r.wide===0),
      peak:rounded(Math.max(0,...frames.filter(f=>f.t>=first.time && f.t<=last.time).map(f=>f.ms)))
    };
    return info;
  }
  for(let i=0;i<6;i++){
    const list=rows[i];
    const base=list[0];
    let prev=null,track=null,still=[],run=[],nextLoop=0;
    let covered=0,driverTime=0,moving=0,returned=0,nFailures=0,unseated=0,firstDrive=null;
    let runDist=0, trip=null, firstAway=null, maxOffset=0, arrivals=0;
    let blockedSeconds=0, blockedEmptySeconds=0, blockStarts=0, blockedBoardings=0;
    let firstArrival=null;
    function finishStill(after){
      if(still.length && still.at(-1).time-still[0].time>=7) stalls.push(diagnose(still,after,'hold'));
      still=[];
    }
    for(const a of list){
      const same=prev && a.car && prev.car===a.car && a.driver && a.driver===prev.driver;
      const dt=prev?a.time-prev.time:0, dist=same?xy(a,prev):0;
      const active=a.state==='active';
      const seated=a.driver && ['active','arrived','waiting','crew','leaving'].includes(a.state);
      if(a.routeBlocked===1 && (prev?.routeBlocked!==1 || a.car!==prev.car)) blockStarts++;
      if(prev?.routeBlocked===1 && a.car===prev.car && dt<=1){
        blockedSeconds+=dt;
        if(prev.state==='empty') blockedEmptySeconds+=dt;
      }
      if(a.routeBlocked===1 && a.state==='boarding' && (!same || prev.state!=='boarding')) blockedBoardings++;
      if(a.state==='arrived' && (!same || prev.state!=='arrived')){
        arrivals++;
        firstArrival??=rounded(a.time);
      }
      if(same && dt<1 && dist<22 && seated) {
        driverTime+=dt;
        covered+=dist;
        if(a.speed>2) moving+=dt;
      }
      if(seated && a.speed>2 && firstDrive==null) firstDrive=rounded(a.time);
      if(prev && a.car && a.car===prev.car && !a.driver && !prev.driver && xy(a,prev)>24) returned++;
      if(a.car && prev && a.car===prev.car && prev.state==='active' && !a.driver) unseated++;
      if(prev && a.car && ['exit','leaving'].includes(a.state) && prev.state==='active' && same){
        dismounts.push({slot:slotName(i),t:a.time,x:a.x,z:a.z,idle:prev.idle,order:a.order,
            multi:a.multi,visits:a.visits,heap:a.heap,wide:a.wide,near:a.nearby});
        if(prev.idle>=7) nFailures++;
      }
      if(!active || !same || (still.length && xy(still[0],a)>2) || dt>1) finishStill(a);
      if(active) still.push(a);
      if(!same || !active || dt>1 || a.gx!==prev.gx || a.gy!==prev.gy || a.gz!==prev.gz){
        run=[];runDist=0;
      }
      if(active){
        if(run.length) runDist+=dist;
        run.push(a);
        while(run.length>1 && a.time-run[1].time>=20){
          runDist-=xy(run[0],run[1]);run.shift();
        }
        if(a.time>=nextLoop && a.time-run[0].time>=20 && runDist>=12 && xy(a,run[0])<=3){
          loops.push(diagnose(run,list[list.indexOf(a)+1],'loop'));nextLoop=a.time+20;
        }
      }
      if(!seated || !same || dist>22 || dt>1){
        if(trip) trips.push(trip);
        trip=null;track=null;
      }
      if(seated){
        if(!trip){
          trip={slot:slotName(i),start:a.time,end:a.time,moved:0,driver:a.driver,car:a.car,x:a.x,z:a.z,maxOffset:0};
          track={slot:i,points:[]}; paths.push(track);
        }
        trip.end=a.time;trip.moved+=dist;
        // Net displacement within one seated trip, not the sum of back-and-forth motion.
        const offset=xy(a,trip);
        trip.maxOffset=Math.max(trip.maxOffset,offset);
        maxOffset=Math.max(maxOffset,offset);
        if(offset>=12 && firstAway==null) firstAway=rounded(a.time);
        const b=track.points.at(-1);
        if(!b||Math.hypot(a.x-b[1],a.z-b[2])>=.65) track.points.push([rounded(a.time,1),rounded(a.x,1),rounded(a.z,1)]);
      }
      prev=a;
    }
    finishStill(null);
    if(trip) trips.push(trip);
    cars.push({slot:slotName(i),base:[base.x,base.z],distance:Math.round(covered),firstDrive,driven:rounded(driverTime,1),
      firstAway, maxOffset:rounded(maxOffset),arrivals,firstArrival,
      blockStarts,blockedSeconds:rounded(blockedSeconds),blockedEmptySeconds:rounded(blockedEmptySeconds),blockedBoardings,
      moving:rounded(moving,1),drivers:unique(list.map(a=>a.driver).filter(Boolean)).length,
      replaced:unique(list.map(a=>a.car).filter(Boolean)).length-1,returned,nFailures,unseated,
      clearing:rounded(list.filter(a=>a.clearing).length*.25,1),neverUsed:firstDrive==null});
  }
  const times=frames.map(f=>f.ms);
  const batch=frames.filter(f=>f.batch>0);
  const budget=meta?.budget||16.6;
  const p95=stats(times,budget);
  const top=frames.slice().sort((a,b)=>b.ms-a.ms).slice(0,8);
  const windows=[];
  for(let left=10;left<Math.min(300,t);left+=5){
    const sample=frames.filter(f=>f.t>=left && f.t<left+5);
    if(!sample.length) continue;
    const tick=stats(sample.map(f=>f.ms),budget);
    windows.push([left,rounded(tick.p95),rounded(tick.max),rounded(Math.max(...sample.map(f=>f.batch)),3),
        rounded(mean(sample.map(f=>f.pieces)),1),tick.share]);
  }
  let checks=frames.filter(f=> (f.batch>0)!==(f.req>0)).length;
  const longFrames=frames.filter(f=>f.ms>budget);
  const extreme=frames.filter(f=>f.ms>=50);
  const jobsOnLong=longFrames.filter(f=>f.req>0);
  const cap=stalls.filter(h=>h.searchMax>=8192||h.exitSearch?.[0]>=8192).length;
  const repeats=stalls.filter(h=>stalls.some(o=>o!==h&&xy(o,h)<8));
  const busyFrames=frames.filter(f=>f.req>0);
  const away12=cars.filter(c=>c.firstAway!=null).length;
  const routeBlockedSlots=cars.filter(c=>c.blockStarts>0).length;
  const activeMs=new Array(7).fill(0);
  let simultaneous=0;
  for(let i=1;i<rows[0].length;i++){
    const n=rows.filter(list=>list[i]?.driver && ['active','arrived','crew','waiting','leaving'].includes(list[i].state)).length;
    simultaneous=Math.max(simultaneous,n);
    activeMs[n]+=rows[0][i].time-rows[0][i-1].time;
  }
  return {map,name:names[map],finished,meta,t:rounded(t,1),frames:p95,fps:rounded(1000/mean(times),1),checks,
    main:stats(frames.map(f=>f.main),budget),work:stats(frames.map(f=>f.work)),batch:stats(batch.map(f=>f.batch),.65),
    noBatch:stats(frames.filter(f=>!f.batch).map(f=>f.ms),budget),withBatch:stats(batch.map(f=>f.ms),budget),
    nav:stats(frames.map(f=>f.nav)),integrity:stats(frames.map(f=>f.integrity)),
    pieces:stats(frames.map(f=>f.pieces)),top:top.map(f=>Object.fromEntries(Object.entries(f).map(([k,v])=>[k,rounded(v,3)]))),
    jobsOnLong:jobsOnLong.length,extreme:extreme.length,jobsOnExtreme:extreme.filter(f=>f.req>0).length,
    cap,repeated:repeats.length,simultaneous,crewSeconds:activeMs.map(v=>rounded(v,1)),
    batchTime:rounded(sum(busyFrames.map(f=>f.batch)),2),rawSeconds:rounded(sum(times)/1000,3),
    away12,awayTrips:trips.filter(t=>t.maxOffset>=12).length,arrivals:sum(cars.map(c=>c.arrivals)),
    routeBlockedSlots,blockStarts:sum(cars.map(c=>c.blockStarts)),blockedSeconds:rounded(sum(cars.map(c=>c.blockedSeconds))),
    blockedEmptySeconds:rounded(sum(cars.map(c=>c.blockedEmptySeconds))),blockedBoardings:sum(cars.map(c=>c.blockedBoardings)),
    cars,trips:trips.length,stalls:stalls.sort((a,b)=>a.start-b.start),loops,dismounts,paths,windows};
}
const originalOnly=process.argv.includes('--baseline');
const selected=process.argv.slice(2).filter(s=>s!=='--baseline' && s!=='--turns');
const compact=m=>({
  map:m.map, name:m.name, departed:m.meta?.departed, away12:m.away12, awayTrips:m.awayTrips,
  path:sum(m.cars.map(c=>c.distance)), arrivals:m.arrivals, holds:m.stalls.length,
  exits:m.stalls.filter(h=>h.outcome==='exit').length, maxHold:Math.max(0,...m.stalls.map(h=>h.duration)),
  reachedCap:m.cap, loops:m.loops.length, drivers:m.meta?.drivers,
  blockedEmptySeconds:m.meta?.away12==null?null:m.blockedEmptySeconds,
  blockedBoardings:m.meta?.away12==null?null:m.blockedBoardings,
  frames:m.frames.n, median:m.frames.median, p95:m.frames.p95, p99:m.frames.p99, over:m.frames.share,
  batchCount:m.batch.n, batchP95:m.batch.p95??null, batchMax:m.batch.max??null, batchMs:m.batchTime,
  width:m.meta?.width,height:m.meta?.height,quality:m.meta?.quality
});
const comparison=[];
for(let i=0;i<8;i++){
  const f=(originalOnly?baseline:root)+'map'+i;
  if(!fs.existsSync(f+'.bin')||(selected.length&&!selected.includes(String(i))))continue;
  const m=measure(f,i);
  if(!m) continue;
  if(!originalOnly){
    fs.writeFileSync(f+'.analysis.json',JSON.stringify(m));
    if(m.finished && fs.existsSync(baseline+'map'+i+'.json')){
      const previous=measure(baseline+'map'+i,i);
      const old=compact(previous), current=compact(m);
      if(previous.meta.bots!==m.meta.bots) console.log('Team sizes changed, total bots',previous.meta.bots,'->',m.meta.bots);
      const comparableDisplay=old.width===current.width && old.height===current.height && old.quality===current.quality;
      const pair={old,current,comparableDisplay};
      fs.writeFileSync(f+'.comparison.json',JSON.stringify(pair,null,2));
      comparison.push(pair);
      console.log('before -> after',i,'away12',old.away12,current.away12,'distance',old.path,current.path,
        'arrivals',old.arrivals,current.arrivals,'holds',old.holds,current.holds,'hold exits',old.exits,current.exits,
        'blocked empty car-seconds',current.blockedEmptySeconds,'boarded while blocked',m.blockedBoardings,
        'frames > budget (%)',old.over,current.over,comparableDisplay?'':'DISPLAY CHANGED');
    }
  }
  console.log(i,m.name,m.t,'s | fps',m.fps,'p95',m.frames.p95,'batch p95',m.batch.p95,'checks',m.checks,
    '| trips',m.trips,'away12',m.away12,'arrivals',m.arrivals,'holds',m.stalls.length,'loops',m.loops.length,
    'hold exits',m.stalls.filter(h=>h.outcome==='exit').length);
  for(let h of [...m.stalls,...m.loops])console.log(h.slot,h.start,h.duration,h.x,h.z,h.outcome,h.lastSearch.join('/'),
    h.kind,h.phases.join(','),h.orders.join(','),'traffic',+h.traffic,'near',h.near);
}
if(comparison.length===8)fs.writeFileSync(root+'comparison.json',JSON.stringify(comparison,null,2));
