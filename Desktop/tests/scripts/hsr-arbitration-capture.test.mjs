import assert from 'node:assert/strict';
import fs from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';
import { createHash, webcrypto } from 'node:crypto';

const fixture=JSON.parse(fs.readFileSync(new URL('../../../contracts/hoyolab-hsr-arbitration-v1.fixture.json',import.meta.url),'utf8'));
const roleId='123456789',server='prod_official_eur',key='__pengoNyxHsrArbitration_fixture';
const roleEndpoint='https://api-account-os.hoyolab.com/binding/api/getUserGameRolesByLtoken';
const config={key,roleId,server,roleEndpoint,gameBiz:'hkrpg_global',maximumResultBytes:3145728,timeoutMilliseconds:45000};
const source=fs.readFileSync(new URL('../../src/Nyx.Desktop.Core/AccountStatus/HoyoLabHsrArbitrationCapture.cs',import.meta.url),'utf8');
const start=source.indexOf('return $$"""')+'return $$"""'.length;
assert.ok(start>12);
const script=source.slice(start,source.indexOf('\n        """;',start))
  .replace('{{configuration}}',JSON.stringify(config))
  .replace('{{HoyoLabHsrRequestScript.Signer}}',fs.readFileSync(
    new URL('../../src/Nyx.Desktop.Core/AccountStatus/HoyoLabHsrRequestScript.cs',import.meta.url),'utf8')
    .split('// HSR_DS_SIGNER_START')[1].split('// HSR_DS_SIGNER_END')[0]);
const clone=value=>JSON.parse(JSON.stringify(value));

function scenario(options={}){
  const context={window:{},AbortController,TextEncoder,TextDecoder,Uint8Array,URL,
    crypto:Object.hasOwn(options,'crypto')?options.crypto:webcrypto};
  const requests=[],timers=[];
  let roleCalls=0;
  context.setTimeout=(callback,delay)=>{
    const timer={callback,delay,cleared:false};timers.push(timer);
    if(delay===250)queueMicrotask(()=>{if(!timer.cleared)callback();});
    return timer;
  };
  context.clearTimeout=timer=>{timer.cleared=true;};
  context.fetch=async(url,init)=>{
    requests.push({url,init});const parsed=new URL(url);let data;
    if(parsed.origin+parsed.pathname===roleEndpoint){
      roleCalls++;
      data={list:[{game_biz:config.gameBiz,region:server,game_uid:options.changeRole&&roleCalls===2?'999999999':roleId}]};
    }else{
      assert.equal(parsed.origin,'https://sg-act-public-api.hoyolab.com');
      assert.equal(parsed.pathname,'/event/game_record/hkrpg/api/challenge_peak');
      assert.equal(parsed.searchParams.get('role_id'),roleId);
      assert.equal(parsed.searchParams.get('server'),server);
      assert.deepEqual([...parsed.searchParams.keys()],['role_id','server','schedule_type']);
      const schedule=Number(parsed.searchParams.get('schedule_type'));
      const row=fixture.source.find(row=>row.schedule===schedule);
      assert.ok(row);data=clone(row.data);options.mutate?.(data,schedule);
      if(options.cancel)context.window[key].abort();
    }
    const bytes=new TextEncoder().encode(JSON.stringify({retcode:options.retcode??0,data}));let offset=0;
    return {status:200,url:options.redirect?url+'&redirect=1':url,redirected:!!options.redirect,
      headers:{get:()=> 'application/json'},body:{getReader:()=>({
        async read(){if(offset>=bytes.length)return {done:true};const value=bytes.slice(offset,offset+(options.chunkBytes??97));offset+=value.length;return {done:false,value};},
        async cancel(){offset=bytes.length;},releaseLock(){},
      })}};
  };
  vm.createContext(context);assert.equal(vm.runInContext(script,context),'started');
  return {requests,timers,state:()=>context.window[key]};
}
async function result(run){
  for(let i=0;i<30000;i++){await Promise.resolve();if(run.state().result)return clone(run.state().result);}
  throw Error('Capture did not settle');
}

test('populated boss records retain the official zero maze sentinel',async()=>{
  const run=scenario({mutate:data=>{for(const row of data.challenge_peak_records)row.boss_record.maze_id=0;}});
  const output=await result(run);
  assert.equal(output.status,'done');
  for(const scope of Object.values(output.arbitration))for(const row of scope.records)assert.equal(row.bossRecord.id,0);
});

test('recent-period best summary may be absent without inventing totals',async()=>{
  const run=scenario({mutate:(data,schedule)=>{if(schedule===3)data.challenge_peak_best_record_brief=null;}});
  const output=await result(run);
  assert.equal(output.status,'done');assert.equal(output.arbitration.recentPeriods.best,null);
  for(const scope of [1,2]){
    const invalid=scenario({mutate:(data,schedule)=>{if(schedule===scope)data.challenge_peak_best_record_brief=null;}});
    assert.equal((await result(invalid)).status,'needs-review');
  }
});

test('three official scopes preserve complete teams, fast clears and independent counters',async()=>{
  const run=scenario(),output=await result(run);
  assert.equal(output.status,'done');assert.equal(output.count,3);assert.deepEqual(output.arbitration,fixture.snapshot);
  assert.equal(run.requests.length,5);
  assert.deepEqual(run.requests.slice(1,4).map(r=>new URL(r.url).searchParams.get('schedule_type')),['1','2','3']);
  assert.ok(run.requests[0].url.startsWith(roleEndpoint));assert.ok(run.requests.at(-1).url.startsWith(roleEndpoint));
  assert.equal(output.arbitration.bossClearances.records[0].group.id,output.arbitration.bossClearances.records[1].group.id);
  assert.notEqual(output.arbitration.bossClearances.records[0].bossRecord.recordKey,output.arbitration.bossClearances.records[1].bossRecord.recordKey);
  assert.equal(output.arbitration.bossClearances.hasMoreBossRecords,true);
  assert.equal(JSON.stringify(output).includes('example.invalid'),false);
  assert.equal(JSON.stringify(output).includes('nickname'),false);
});

test('requests use the accepted signer and only bounded read-only endpoints',async()=>{
  const run=scenario();assert.equal((await result(run)).status,'done');
  for(const {url,init} of run.requests){
    assert.equal(init.method,'GET');assert.equal(init.body,undefined);assert.equal(init.credentials,'include');assert.equal(init.redirect,'error');
    assert.equal(init.headers['x-rpc-language'],'en-us');
    if(url.startsWith(roleEndpoint)){assert.deepEqual(Object.keys(init.headers),['x-rpc-language']);continue;}
    assert.equal(init.headers['x-rpc-client_type'],'5');assert.equal(init.headers['x-rpc-app_version'],'1.5.0');
    const [timestamp,random,digest]=init.headers.DS.split(',');
    assert.match(random,/^[a-z]{6}$/);
    assert.equal(digest,createHash('md5').update('salt=6s25p5ox5y14umn1p61aqyyvbvvl3lrt&t='+timestamp+'&r='+random).digest('hex'));
  }
});

for(const [name,mutate] of [
  ['wrong response role',d=>{d.role.role_id='999999999';}],
  ['wrong response server',d=>{d.role.server='prod_official_usa';}],
  ['unknown continuation',d=>{d.next_cursor='synthetic';}],
  ['missing scope records',d=>{delete d.challenge_peak_records;}],
  ['unqualified empty scope',d=>{d.challenge_peak_records=[];}],
  ['duplicate period',(d,s)=>{if(s===3)d.challenge_peak_records[1].group.group_id=d.challenge_peak_records[0].group.group_id;}],
  ['duplicate clearance',(d,s)=>{if(s===2)d.challenge_peak_records[1].boss_record.record_unique_key=d.challenge_peak_records[0].boss_record.record_unique_key;}],
  ['missing full clearance identity',(d,s)=>{if(s===2)d.challenge_peak_records[0].boss_record.record_unique_key='';}],
  ['overlong clearance window',(d,s)=>{if(s===2)d.challenge_peak_records=Array.from({length:6},(_,i)=>({...clone(d.challenge_peak_records[0]),boss_record:{...clone(d.challenge_peak_records[0].boss_record),record_unique_key:'synthetic-'+i}}));}],
  ['overlong recent period window',(d,s)=>{if(s===3)d.challenge_peak_records.push(clone(d.challenge_peak_records[0]));}],
  ['duplicate team member',d=>{d.challenge_peak_records[0].boss_record.avatars[1]=clone(d.challenge_peak_records[0].boss_record.avatars[0]);}],
  ['invalid calendar',d=>{d.challenge_peak_records[0].boss_record.challenge_time.month=2;d.challenge_peak_records[0].boss_record.challenge_time.day=30;}],
  ['missing normal clearance time',d=>{d.challenge_peak_records[0].boss_record.challenge_time=null;}],
  ['missing ordinary knight team',(d,s)=>{if(s===3)d.challenge_peak_records[0].mob_records[0].avatars=[];}],
  ['mismatched boss identity',d=>{d.challenge_peak_records[0].boss_record.maze_id++;}],
  ['unknown knight identity',(d,s)=>{if(s===3)d.challenge_peak_records[0].mob_records[0].maze_id=9999;}],
  ['unexpected private field',d=>{d.challenge_peak_records[0].boss_record.avatars[0].account_id='synthetic';}],
  ['unqualified unplayed record',d=>{d.challenge_peak_records[0].has_challenge_record=false;}],
  ['wrong medal flag type',d=>{d.challenge_peak_records[0].boss_record.finish_color_medal=1;}],
])test(name+' publishes no partial copy',async()=>{
  assert.deepEqual(await result(scenario({mutate})),{status:'needs-review'});
});

test('changed role, authentication, redirects, cancellation and timeout retain no partial result',async()=>{
  assert.deepEqual(await result(scenario({changeRole:true})),{status:'needs-review'});
  assert.deepEqual(await result(scenario({retcode:-100})),{status:'login-required'});
  assert.deepEqual(await result(scenario({redirect:true})),{status:'needs-review'});
  assert.deepEqual(await result(scenario({cancel:true})),{status:'canceled'});
  const timed=scenario();timed.timers.find(timer=>timer.delay===45000).callback();
  assert.deepEqual(await result(timed),{status:'timed-out'});
});

test('missing signing randomness fails before any records request',async()=>{
  const run=scenario({crypto:null});assert.deepEqual(await result(run),{status:'needs-review'});
  assert.equal(run.requests.length,1);
});

test('transport byte bounds fail before publishing',async()=>{
  assert.deepEqual(await result(scenario({chunkBytes:65536,mutate(d){d.padding='x'.repeat(8388608);}})),{status:'too-large'});
});

test('failure diagnostics contain only bounded source line numbers',async()=>{
  const run=scenario({mutate(d){delete d.challenge_peak_records;}});
  assert.deepEqual(await result(run),{status:'needs-review'});
  assert.ok(run.state().failureFrames.length>0&&run.state().failureFrames.length<=3);
  assert.ok(run.state().failureFrames.every(line=>Number.isInteger(line)&&line>0&&line<=4096));
});
