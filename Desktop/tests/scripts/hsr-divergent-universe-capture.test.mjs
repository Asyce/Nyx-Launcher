import assert from 'node:assert/strict';
import fs from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';
import { createHash, webcrypto } from 'node:crypto';

const fixture=JSON.parse(fs.readFileSync(new URL('../../../contracts/hoyolab-hsr-divergent-universe-v1.fixture.json',import.meta.url),'utf8'));
const roleId='123456789',server='prod_official_eur',key='__pengoNyxHsrDivergentUniverse_fixture';
const roleEndpoint='https://api-account-os.hoyolab.com/binding/api/getUserGameRolesByLtoken';
const config={key,roleId,server,roleEndpoint,gameBiz:'hkrpg_global',maximumResultBytes:3145728,timeoutMilliseconds:45000};
const source=fs.readFileSync(new URL('../../src/Nyx.Desktop.Core/AccountStatus/HoyoLabHsrDivergentUniverseCapture.cs',import.meta.url),'utf8');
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
  const requests=[],timers=[];let roleCalls=0;
  context.setTimeout=(callback,delay)=>{
    const timer={callback,delay,cleared:false};timers.push(timer);
    if(delay===250)queueMicrotask(()=>{if(!timer.cleared)callback();});return timer;
  };
  context.clearTimeout=timer=>{timer.cleared=true;};
  context.fetch=async(url,init)=>{
    requests.push({url,init});const parsed=new URL(url);let data;
    if(parsed.origin+parsed.pathname===roleEndpoint){
      roleCalls++;
      data={list:[{game_biz:config.gameBiz,region:server,game_uid:options.changeRole&&roleCalls===2?'999999999':roleId}]};
    }else{
      assert.equal(parsed.origin,'https://sg-act-public-api.hoyolab.com');
      assert.equal(parsed.pathname,'/event/game_record/hkrpg/api/rogue_tourn');
      assert.equal(parsed.searchParams.get('role_id'),roleId);assert.equal(parsed.searchParams.get('server'),server);
      assert.deepEqual([...parsed.searchParams.keys()],['role_id','server','need_detail']);assert.equal(parsed.searchParams.get('need_detail'),'true');
      data=clone(fixture.source);options.mutate?.(data);if(options.cancel)context.window[key].abort();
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


test('three complete windows retain all detail and distinguish an empty previous week',async()=>{
  const run=scenario(),output=await result(run);
  assert.equal(output.status,'done');assert.equal(output.count,2);assert.deepEqual(output.divergentUniverse,fixture.snapshot);
  assert.equal(output.divergentUniverse.windows[0].attempts,'0');
  assert.equal(output.divergentUniverse.windows[0].records.length,1);
  assert.equal(output.divergentUniverse.windows[2].records.length,0);
  assert.equal(output.divergentUniverse.windows[1].records[0].mask,null);
  assert.equal(JSON.stringify(output).includes('example.invalid'),false);
  assert.equal(JSON.stringify(output).includes('nickname'),false);
});

test('one signed full-detail read is between exact selected-role ownership checks',async()=>{
  const run=scenario();assert.equal((await result(run)).status,'done');assert.equal(run.requests.length,3);
  assert.ok(run.requests[0].url.startsWith(roleEndpoint));assert.ok(run.requests[2].url.startsWith(roleEndpoint));
  for(const {url,init} of run.requests){
    assert.equal(init.method,'GET');assert.equal(init.body,undefined);assert.equal(init.credentials,'include');assert.equal(init.redirect,'error');
    assert.equal(init.headers['x-rpc-language'],'en-us');
    if(url.startsWith(roleEndpoint))continue;
    const [timestamp,random,digest]=init.headers.DS.split(',');assert.match(random,/^[a-z]{6}$/);
    assert.equal(digest,createHash('md5').update('salt=6s25p5ox5y14umn1p61aqyyvbvvl3lrt&t='+timestamp+'&r='+random).digest('hex'));
  }
});

const first=d=>d.normal_detail.records[0];
for(const [name,mutate] of [
  ['unknown continuation',d=>{d.next_cursor='synthetic';}],
  ['missing weekly detail',d=>{delete d.last_week_detail;}],
  ['wrong response region',d=>{d.role.server='prod_official_usa';}],
  ['unqualified all-empty template',d=>{d.normal_detail.records=[];d.cur_week_detail.records=[];}],
  ['overlong ordinary window',d=>{d.normal_detail.records=Array.from({length:4},()=>clone(first(d)));}],
  ['overlong weekly window',d=>{d.last_week_detail.records=Array.from({length:4},()=>clone(first(d)));}],
  ['missing record detail',d=>{delete first(d).room_card_list;}],
  ['legacy difficulty not qualified',d=>{first(d).common_info={};}],
  ['legacy titan detail not qualified',d=>{first(d).titan_bless_list=[{id:1,rarity:1}];}],
  ['unknown private field',d=>{first(d).account_id='synthetic';}],
  ['duplicate character',d=>{first(d).final_lineup.push(clone(first(d).final_lineup[0]));}],
  ['missing lineup',d=>{first(d).final_lineup=[];}],
  ['invalid calendar',d=>{first(d).finish_time.month=2;first(d).finish_time.day=30;}],
  ['invalid year zero',d=>{first(d).finish_time.year=0;}],
  ['invalid character rarity',d=>{first(d).final_lineup[0].rarity=0;}],
  ['unknown mode',d=>{first(d).rank_mode='futureMode';}],
  ['missing difficulty',d=>{first(d).common_info_v2=null;}],
  ['absent record marked existent',d=>{first(d).common_info_v2.exist_data=false;}],
  ['duplicate blessing path',d=>{first(d).buffs.push(clone(first(d).buffs[0]));}],
  ['missing blessing group',d=>{first(d).buffs=[];}],
  ['blessing group count mismatch',d=>{first(d).buffs[0].base_type.cnt=2;}],
  ['summary blessing path mismatch',d=>{first(d).base_type_list[0].name='Different';}],
  ['duplicate curio',d=>{first(d).miracles.push(clone(first(d).miracles[0]));}],
  ['duplicate equation',d=>{first(d).formula_list.push(clone(first(d).formula_list[0]));}],
  ['duplicate waypoint',d=>{first(d).room_card_list.push(clone(first(d).room_card_list[0]));}],
  ['duplicate waypoint modifier',d=>{first(d).room_card_list[0].attribute_id_list=['103','103'];}],
  ['counter leading zero',d=>{d.basic.season_level='068';}],
  ['counter floating point',d=>{d.basic.weekly_score=1.5;}],
  ['missing weekly period',d=>{d.cur_week_detail.challenge_id='0';}],
  ['ordinary period mixed with weekly',d=>{d.normal_detail.challenge_id='117';}],
  ['control text',d=>{first(d).miracles[0].name='bad\u202Etext';}],
  ['oversized blessing group',d=>{first(d).buffs[0].items=Array.from({length:513},(_,i)=>({...clone(first(d).buffs[0].items[0]),id:i+1}));}],
])test(name+' produces no partial copy',async()=>assert.deepEqual(await result(scenario({mutate})),{status:'needs-review'}));

test('account change, authentication, redirect, cancellation and timeout publish no data',async()=>{
  assert.deepEqual(await result(scenario({changeRole:true})),{status:'needs-review'});
  assert.deepEqual(await result(scenario({retcode:-100})),{status:'login-required'});
  assert.deepEqual(await result(scenario({redirect:true})),{status:'needs-review'});
  assert.deepEqual(await result(scenario({cancel:true})),{status:'canceled'});
  const timed=scenario();timed.timers.find(timer=>timer.delay===45000).callback();assert.deepEqual(await result(timed),{status:'timed-out'});
});
test('missing signing randomness fails before any records request',async()=>{
  const run=scenario({crypto:null});assert.deepEqual(await result(run),{status:'needs-review'});assert.equal(run.requests.length,1);
});
test('transport bytes are bounded without truncation',async()=>{
  assert.deepEqual(await result(scenario({chunkBytes:65536,mutate(d){d.padding='x'.repeat(8388608);}})),{status:'too-large'});
});
