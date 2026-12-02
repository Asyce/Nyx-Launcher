import assert from 'node:assert/strict';
import fs from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';
import { createHash, webcrypto } from 'node:crypto';

const fixture=JSON.parse(fs.readFileSync(new URL('../../../contracts/hoyolab-hsr-currency-wars-v1.fixture.json',import.meta.url),'utf8'));
const roleId='123456789',server='prod_official_eur',key='__pengoNyxHsrCurrencyWars_fixture';
const roleEndpoint='https://api-account-os.hoyolab.com/binding/api/getUserGameRolesByLtoken';
const config={key,roleId,server,roleEndpoint,gameBiz:'hkrpg_global',maximumResultBytes:3145728,timeoutMilliseconds:45000};
const source=fs.readFileSync(new URL('../../src/Nyx.Desktop.Core/AccountStatus/HoyoLabHsrCurrencyWarsCapture.cs',import.meta.url),'utf8');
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
      assert.equal(parsed.pathname,'/event/game_record/hkrpg/api/grid_fight');
      assert.equal(parsed.searchParams.get('role_id'),roleId);assert.equal(parsed.searchParams.get('server'),server);
      assert.deepEqual([...parsed.searchParams.keys()],['role_id','server']);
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

test('complete recent window preserves exact decimals, NPCs, repeated equipment and unmatched spotlights',async()=>{
  const run=scenario(),output=await result(run);
  assert.equal(output.status,'done');assert.equal(output.count,2);assert.deepEqual(output.currencyWars,fixture.snapshot);
  assert.equal(output.currencyWars.records[0].lineup.damage[0].amount,'9007199254740993.12345678901');
  assert.equal(output.currencyWars.records[0].lineup.front[0].equipment.length,4);
  assert.equal(output.currencyWars.records[0].lineup.back[0].avatarId,'0');
  assert.equal(output.currencyWars.records[0].lineup.spotlights[0].rosterId,'999001');
  assert.equal(run.requests.length,3);assert.ok(run.requests[0].url.startsWith(roleEndpoint));assert.ok(run.requests[2].url.startsWith(roleEndpoint));
  assert.equal(JSON.stringify(output).includes('example.invalid'),false);assert.equal(JSON.stringify(output).includes('wiki_url'),false);
});

test('one signed read-only detail request is bound between account ownership checks',async()=>{
  const run=scenario();assert.equal((await result(run)).status,'done');
  for(const {url,init} of run.requests){
    assert.equal(init.method,'GET');assert.equal(init.body,undefined);assert.equal(init.credentials,'include');assert.equal(init.redirect,'error');
    assert.equal(init.headers['x-rpc-language'],'en-us');
    if(url.startsWith(roleEndpoint)){assert.deepEqual(Object.keys(init.headers),['x-rpc-language']);continue;}
    const [timestamp,random,digest]=init.headers.DS.split(',');assert.match(random,/^[a-z]{6}$/);
    assert.equal(digest,createHash('md5').update('salt=6s25p5ox5y14umn1p61aqyyvbvvl3lrt&t='+timestamp+'&r='+random).digest('hex'));
  }
});

const first=d=>d.grid_fight_archive_list[0];
for(const [name,mutate] of [
  ['unknown continuation',d=>{d.next_cursor='synthetic';}],
  ['missing complete records',d=>{delete d.grid_fight_archive_list;}],
  ['unqualified empty result',d=>{d.grid_fight_archive_list=[];}],
  ['unplayed summary',d=>{d.grid_fight_brief.has_played=false;}],
  ['overlong recent window',d=>{d.grid_fight_archive_list=Array.from({length:11},()=>clone(first(d)));}],
  ['unexpected private field',d=>{first(d).lineup.front_roles[0].account_id='synthetic';}],
  ['duplicate roster identity',d=>{first(d).lineup.back_roles[0].role_id=first(d).lineup.front_roles[0].role_id;}],
  ['duplicate position',d=>{first(d).lineup.back_roles[0].pos=first(d).lineup.front_roles[0].pos;}],
  ['duplicate bond identity',d=>{first(d).lineup.trait_list.push(clone(first(d).lineup.trait_list[0]));}],
  ['normal character zero avatar',d=>{first(d).lineup.front_roles[0].avatar_id='0';}],
  ['missing front lineup',d=>{first(d).lineup.front_roles=[];}],
  ['unknown archive kind',d=>{first(d).archive_type='ArchiveTypeUnknown';}],
  ['unknown roster kind',d=>{first(d).lineup.back_roles[0].role_type='ArchiveRoleTypeUnknown';}],
  ['invalid calendar',d=>{first(d).brief.archive_time='2026-02-30 01:00:00';}],
  ['timestamp out of range',d=>{first(d).brief.archive_time_ts='253402300800';}],
  ['zero timestamp',d=>{first(d).brief.archive_time_ts='0';}],
  ['fractional numeric identifier',d=>{first(d).lineup.front_roles[0].role_id='10.1';}],
  ['unknown damage kind',d=>{first(d).lineup.damage_list[0].damage_type='DamageTypeUnknown';}],
  ['unresolved damage identity',d=>{first(d).lineup.damage_list[0].id='999';}],
  ['duplicate damage identity',d=>{first(d).lineup.damage_list.push(clone(first(d).lineup.damage_list[0]));}],
  ['floating point damage',d=>{first(d).lineup.damage_list[0].damage=12.3;}],
  ['exponent damage',d=>{first(d).lineup.damage_list[0].damage='1e12';}],
  ['negative damage',d=>{first(d).lineup.damage_list[0].damage='-1';}],
  ['leading zero damage',d=>{first(d).lineup.damage_list[0].damage='01.0';}],
  ['too many fractional digits',d=>{first(d).lineup.damage_list[0].damage='1.'+'1'.repeat(33);}],
  ['malformed boolean',d=>{first(d).lineup.front_roles[0].is_projection=1;}],
  ['excess equipment',d=>{first(d).lineup.front_roles[0].equip_list=Array.from({length:33},()=>clone(first(d).lineup.front_roles[0].equip_list[0]));}],
])test(name+' produces no partial copy',async()=>assert.deepEqual(await result(scenario({mutate})),{status:'needs-review'}));

test('changed role, authentication, redirect, cancellation and timeout publish no data',async()=>{
  assert.deepEqual(await result(scenario({changeRole:true})),{status:'needs-review'});
  assert.deepEqual(await result(scenario({retcode:-100})),{status:'login-required'});
  assert.deepEqual(await result(scenario({redirect:true})),{status:'needs-review'});
  assert.deepEqual(await result(scenario({cancel:true})),{status:'canceled'});
  const timed=scenario();timed.timers.find(timer=>timer.delay===45000).callback();assert.deepEqual(await result(timed),{status:'timed-out'});
});

test('missing signing randomness fails before any records request',async()=>{
  const run=scenario({crypto:null});assert.deepEqual(await result(run),{status:'needs-review'});assert.equal(run.requests.length,1);
});

test('transport bytes are bounded without a truncated success',async()=>{
  assert.deepEqual(await result(scenario({chunkBytes:65536,mutate(d){d.padding='x'.repeat(8388608);}})),{status:'too-large'});
});

test('failure diagnostics contain only bounded source line numbers',async()=>{
  const run=scenario({mutate(d){delete d.grid_fight_archive_list;}});assert.deepEqual(await result(run),{status:'needs-review'});
  assert.ok(run.state().failureFrames.length>0&&run.state().failureFrames.length<=3);
  assert.ok(run.state().failureFrames.every(line=>Number.isInteger(line)&&line>0&&line<=4096));
});
