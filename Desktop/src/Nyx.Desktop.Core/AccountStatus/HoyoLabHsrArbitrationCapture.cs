using System.Text;
using System.Text.Json;

namespace Nyx.Desktop.Core.AccountStatus;

public enum HoyoLabHsrArbitrationReadStatus
{
    Completed,
    NotEnabled,
    LocalStorageUnavailable,
    NeedsReview,
    LoginRequired,
    Canceled,
    TimedOut,
    TooLarge,
}

public sealed record HoyoLabHsrArbitrationReadResult(HoyoLabHsrArbitrationReadStatus Status, HoyoLabHsrArbitrationSnapshot? Snapshot = null)
{
    public string? Diagnostic { get; init; }
    public override string ToString() => nameof(HoyoLabHsrArbitrationReadResult);
}

/// <summary>Bounded, read-only capture in the existing selected-role publisher session.</summary>
public static class HoyoLabHsrArbitrationCapture
{
    public const int MaximumResultBytes = 3 * 1024 * 1024;
    public const int TimeoutSeconds = 45;

    public static HoyoLabHsrArbitrationReadResult ParseResult(string json, PublisherRoleBinding expectedRole)
    {
        if (!PublisherAccountCatalog.IsValidRoleBinding("hsr", expectedRole)
            || string.IsNullOrEmpty(json) || json.Length > MaximumResultBytes
            || Encoding.UTF8.GetByteCount(json) > MaximumResultBytes)
            return new(HoyoLabHsrArbitrationReadStatus.NeedsReview);
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(HoyoLabHsrArbitrationReadStatus.NeedsReview);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
                if (!names.Add(property.Name)) return new(HoyoLabHsrArbitrationReadStatus.NeedsReview);
            if (!root.TryGetProperty("status", out var state) || state.ValueKind != JsonValueKind.String)
                return new(HoyoLabHsrArbitrationReadStatus.NeedsReview);
            if (state.GetString() != "done")
                return new(names.SetEquals(["status"]) ? state.GetString() switch
                {
                    "login-required" => HoyoLabHsrArbitrationReadStatus.LoginRequired,
                    "canceled" => HoyoLabHsrArbitrationReadStatus.Canceled,
                    "timed-out" => HoyoLabHsrArbitrationReadStatus.TimedOut,
                    "too-large" => HoyoLabHsrArbitrationReadStatus.TooLarge,
                    _ => HoyoLabHsrArbitrationReadStatus.NeedsReview,
                } : HoyoLabHsrArbitrationReadStatus.NeedsReview);
            if (!names.SetEquals(["status", "roleId", "server", "count", "arbitration"])
                || root.GetProperty("roleId").ValueKind != JsonValueKind.String
                || root.GetProperty("roleId").GetString() != expectedRole.RoleId
                || root.GetProperty("server").ValueKind != JsonValueKind.String
                || root.GetProperty("server").GetString() != expectedRole.Server
                || !root.GetProperty("count").TryGetInt32(out var count))
                return new(HoyoLabHsrArbitrationReadStatus.NeedsReview);
            var snapshot = new HoyoLabHsrArbitrationSnapshot(root.GetProperty("arbitration"));
            return HoyoLabHsrArbitrationRules.IsValid(snapshot)
                && count == 3
                ? new(HoyoLabHsrArbitrationReadStatus.Completed, HoyoLabHsrArbitrationRules.Normalize(snapshot))
                : new(HoyoLabHsrArbitrationReadStatus.NeedsReview);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return new(HoyoLabHsrArbitrationReadStatus.NeedsReview);
        }
    }

    public static string CreateScript(string controllerKey, PublisherRoleBinding role)
    {
        if (!PublisherAccountCatalog.IsValidRoleBinding("hsr", role))
            throw new ArgumentException("Invalid Star Rail role.", nameof(role));
        if (controllerKey is null || !controllerKey.StartsWith("__pengoNyxHsrArbitration_", StringComparison.Ordinal)
            || controllerKey.Length > 80 || controllerKey.Any(static value => value != '_' && !char.IsAsciiLetterOrDigit(value)))
            throw new ArgumentException("Invalid capture key.", nameof(controllerKey));
        var contract = PublisherAccountCatalog.GetResourceFetchContract("hsr");
        var configuration = JsonSerializer.Serialize(new
        {
            key = controllerKey,
            roleId = role.RoleId,
            server = role.Server,
            roleEndpoint = contract.RoleDiscoveryEndpoint.AbsoluteUri,
            gameBiz = contract.GameBusiness,
            maximumResultBytes = MaximumResultBytes,
            timeoutMilliseconds = TimeoutSeconds * 1000,
        });
        return $$"""
        (() => {
          const config = {{configuration}};
          {{HoyoLabHsrRequestScript.Signer}}
          if (Object.hasOwn(window, config.key)) return 'busy';
          const controller = new AbortController();
          const state = { result: null, abort: () => controller.abort() };
          Object.defineProperty(window, config.key, { configurable: true, value: state });
          const rememberFailure = error => {
            state.failureFrames = String(error?.stack || '').split('\n').slice(2, 5)
              .map(line => Number(line.match(/:(\d+):\d+\)?$/)?.[1] || 0))
              .filter(line => Number.isInteger(line) && line > 0 && line <= 4096);
          };
          const failure = code => { rememberFailure(new Error()); throw code; };
          const plain = value => value !== null && typeof value === 'object' && !Array.isArray(value)
            && (Object.getPrototypeOf(value) === Object.prototype || Object.getPrototypeOf(value) === null);
          const integer = (value, minimum = 0) => Number.isInteger(value) && value >= minimum && value <= 2147483647
            ? value : failure('needs-review');
          const flag = value => typeof value === 'boolean' ? value : failure('needs-review');
          const rows = (value, maximum) => Array.isArray(value) && value.length <= maximum ? value : failure('needs-review');
          const text = (value, minimum = 0, maximum = 64) => typeof value === 'string'
            && value.length >= minimum && value.length <= maximum && value === value.trim()
            && !/[\p{Cc}\p{Cf}\p{Cs}\p{Zl}\p{Zp}]/u.test(value) ? value : failure('needs-review');
          const recordBase = 'https://sg-act-public-api.hoyolab.com/event/game_record/hkrpg/api/';
          let totalBytes = 0;
          let timedOut = false;
          const timeout = setTimeout(() => { timedOut = true; controller.abort(); }, config.timeoutMilliseconds);
          function current() {
            if (controller.signal.aborted || window[config.key] !== state)
              failure(timedOut ? 'timed-out' : 'canceled');
          }
          async function request(url) {
            current();
            await new Promise(resolve => setTimeout(resolve, 250));
            current();
            const requestController = new AbortController();
            const abort = () => requestController.abort();
            controller.signal.addEventListener('abort', abort, { once: true });
            let requestTimedOut = false;
            const requestTimeout = setTimeout(() => { requestTimedOut = true; abort(); }, 8000);
            let reader = null;
            let body = '';
            try {
              const response = await fetch(url, { method: 'GET', credentials: 'include', redirect: 'error',
                cache: 'no-store', referrerPolicy: 'no-referrer',
                headers: url.startsWith(recordBase) ? hsrNoteHeaders() : { 'x-rpc-language': 'en-us' },
                signal: requestController.signal });
              current();
              if (response.status === 401) failure('login-required');
              if (response.status !== 200 || response.url !== url || response.redirected
                || response.headers.get('content-type')?.split(';')[0].trim().toLowerCase() !== 'application/json'
                || !response.body) failure('needs-review');
              reader = response.body.getReader();
              const decoder = new TextDecoder('utf-8', { fatal: true });
              let bytes = 0;
              while (true) {
                const part = await reader.read();
                try {
                  current();
                  if (part.done) break;
                  if (!(part.value instanceof Uint8Array)) failure('needs-review');
                  bytes += part.value.byteLength;
                  totalBytes += part.value.byteLength;
                  if (bytes > 8388608 || totalBytes > 25165824) failure('too-large');
                  body += decoder.decode(part.value, { stream: true });
                } finally { if (part.value instanceof Uint8Array) part.value.fill(0); }
              }
              body += decoder.decode();
              const result = JSON.parse(body);
              if (!plain(result) || !Number.isInteger(result.retcode)) failure('needs-review');
              if (result.retcode === -100 || result.retcode === 10001) failure('login-required');
              if (result.retcode !== 0 || !plain(result.data)) failure('needs-review');
              return result.data;
            } catch (error) {
              if (requestTimedOut) failure('timed-out');
              throw error;
            } finally {
              body = '';
              if (reader) { try { await reader.cancel(); } catch {} reader.releaseLock(); }
              clearTimeout(requestTimeout);
              controller.signal.removeEventListener('abort', abort);
            }
          }
          const exact = (value, names) => {
            if (!plain(value) || Object.keys(value).length !== names.length || !names.every(name => Object.hasOwn(value, name)))
              failure('needs-review');
            return value;
          };
          const bounded = (value, minimum, maximum) => {
            integer(value, minimum);
            return value <= maximum ? value : failure('needs-review');
          };
          function unique(value, maximum, project, identity) {
            const result = rows(value, maximum).map(project);
            if (new Set(result.map(item => item[identity])).size !== result.length) failure('needs-review');
            return result;
          }
          function calendarTime(value, nullable = false) {
            if (nullable && value === null) return null;
            exact(value, ['year','month','day','hour','minute']);
            const year=bounded(value.year,1,9999),month=bounded(value.month,1,12);
            const leap=year%4===0&&(year%100!==0||year%400===0);
            return {year,month,day:bounded(value.day,1,[31,leap?29:28,31,30,31,30,31,31,30,31,30,31][month-1]),
              hour:bounded(value.hour,0,23),minute:bounded(value.minute,0,59)};
          }
          function artwork(value) { text(value,0,4096); }
          function avatar(raw) {
            exact(raw,['id','level','icon','rarity','element','rank','is_return_assist']);
            artwork(raw.icon);
            return {id:integer(raw.id,1),level:bounded(raw.level,1,100),rarity:bounded(raw.rarity,1,5),
              rank:bounded(raw.rank,0,6),element:text(raw.element,1,64),returnAssist:flag(raw.is_return_assist)};
          }
          function buff(raw) {
            exact(raw,['id','name_mi18n','desc_mi18n','icon']);
            artwork(raw.icon);
            return {id:integer(raw.id,1),name:text(raw.name_mi18n,1,256),description:text(raw.desc_mi18n,0,8192)};
          }
          function group(raw) {
            exact(raw,['group_id','begin_time','end_time','status','name_mi18n','game_version','theme_pic_path']);
            artwork(raw.theme_pic_path);
            return {id:integer(raw.group_id,1),start:calendarTime(raw.begin_time),end:calendarTime(raw.end_time),
              status:text(raw.status,1,64),name:text(raw.name_mi18n,0,256),gameVersion:text(raw.game_version,1,64)};
          }
          function boss(raw) {
            exact(raw,['maze_id','name_mi18n','hard_mode_name_mi18n','icon']);
            artwork(raw.icon);
            return {id:integer(raw.maze_id,1),name:text(raw.name_mi18n,1,256),hardModeName:text(raw.hard_mode_name_mi18n,0,256)};
          }
          function knight(raw) {
            exact(raw,['maze_id','name','monster_name','monster_icon']);
            artwork(raw.monster_icon);
            return {id:integer(raw.maze_id,1),name:text(raw.name,1,256),monsterName:text(raw.monster_name,1,256)};
          }
          function bossRecord(raw,bossOnly) {
            exact(raw,['maze_id','has_challenge_record','challenge_time','avatars','buff','hard_mode','round_num','star_num',
              'finish_color_medal','challenge_peak_rank_icon_type','challenge_peak_rank_icon','record_unique_key']);
            artwork(raw.challenge_peak_rank_icon);
            // HoYoLAB supplies maze_id=0 in populated boss clearances; preserve that sentinel.
            const result={id:integer(raw.maze_id),hasRecord:flag(raw.has_challenge_record),time:calendarTime(raw.challenge_time),
              avatars:unique(raw.avatars,4,avatar,'id'),buff:buff(raw.buff),hardMode:flag(raw.hard_mode),rounds:integer(raw.round_num),
              stars:integer(raw.star_num),colorMedal:flag(raw.finish_color_medal),medalType:text(raw.challenge_peak_rank_icon_type,0,64),
              recordKey:text(raw.record_unique_key,bossOnly?1:0,256)};
            if(!result.hasRecord||!result.avatars.length) failure('needs-review');
            return result;
          }
          function knightRecord(raw) {
            exact(raw,['maze_id','has_challenge_record','challenge_time','avatars','round_num','star_num','is_fast']);
            const fast=flag(raw.is_fast);
            const result={id:integer(raw.maze_id,1),hasRecord:flag(raw.has_challenge_record),time:calendarTime(raw.challenge_time,fast),
              avatars:unique(raw.avatars,4,avatar,'id'),rounds:integer(raw.round_num),stars:integer(raw.star_num),fast};
            if(!result.hasRecord||(!fast&&!result.avatars.length)) failure('needs-review');
            return result;
          }
          function record(raw,bossOnly) {
            exact(raw,['group','boss_info','mob_infos','has_challenge_record','battle_num','boss_record','mob_records','boss_stars','mob_stars']);
            const result={group:group(raw.group),boss:boss(raw.boss_info),knights:unique(raw.mob_infos,3,knight,'id'),
              hasRecord:flag(raw.has_challenge_record),battles:integer(raw.battle_num),bossRecord:bossRecord(raw.boss_record,bossOnly),
              knightRecords:unique(raw.mob_records,3,knightRecord,'id'),bossStars:integer(raw.boss_stars),knightStars:integer(raw.mob_stars)};
            if(!result.hasRecord||(result.bossRecord.id!==0&&result.boss.id!==result.bossRecord.id)
              ||(bossOnly&&(result.knights.length||result.knightRecords.length))
              ||result.knightRecords.some(row=>!result.knights.some(info=>info.id===row.id))) failure('needs-review');
            return result;
          }
          function best(raw) {
            exact(raw,['total_battle_num','mob_stars','boss_stars','challenge_peak_rank_icon_type','challenge_peak_rank_icon']);
            artwork(raw.challenge_peak_rank_icon);
            return {battles:integer(raw.total_battle_num),knightStars:integer(raw.mob_stars),bossStars:integer(raw.boss_stars),
              medalType:text(raw.challenge_peak_rank_icon_type,0,64)};
          }
          function project(raw,maximum,bossOnly,nullableBest) {
            exact(raw,['challenge_peak_records','has_more_boss_record','challenge_peak_best_record_brief','role']);
            exact(raw.role,['server','nickname','level','role_id']);
            if(raw.role.server!==config.server||raw.role.role_id!==config.roleId) failure('needs-review');
            text(raw.role.nickname,0,256);bounded(raw.role.level,1,100);
            const result={records:rows(raw.challenge_peak_records,maximum).map(row=>record(row,bossOnly)),
              hasMoreBossRecords:flag(raw.has_more_boss_record),
              best:nullableBest&&raw.challenge_peak_best_record_brief===null?null:best(raw.challenge_peak_best_record_brief)};
            const identities=result.records.map(row=>bossOnly?row.bossRecord.recordKey:row.group.id);
            if(!result.records.length||new Set(identities).size!==identities.length) failure('needs-review');
            return result;
          }
          async function verifyRole() {
            const url = new URL(config.roleEndpoint);
            url.searchParams.set('game_biz', config.gameBiz);
            url.searchParams.set('region', config.server);
            const bindings = new Set();
            for (const role of rows((await request(url.href)).list, 8)) {
              if (!plain(role) || role.game_biz !== config.gameBiz || role.region !== config.server
                || typeof role.game_uid !== 'string' || !/^[1-9][0-9]{0,19}$/.test(role.game_uid)
                || bindings.has(role.game_uid)) failure('needs-review');
              bindings.add(role.game_uid);
            }
            if (!bindings.has(config.roleId)) failure('needs-review');
          }
          void (async () => {
            let arbitration = null;
            try {
              await verifyRole();
              arbitration = {};
              for (const [scope,schedule,maximum,bossOnly] of [['overview',1,1,false],['bossClearances',2,5,true],['recentPeriods',3,3,false]]) {
                const url = new URL(recordBase + 'challenge_peak');
                url.searchParams.set('role_id',config.roleId);
                url.searchParams.set('server',config.server);
                url.searchParams.set('schedule_type',String(schedule));
                arbitration[scope]=project(await request(url.href),maximum,bossOnly,scope==='recentPeriods');
              }
              await verifyRole();
              current();
              const result = { status: 'done', roleId: config.roleId, server: config.server,
                count: 3, arbitration };
              const encoded = new TextEncoder().encode(JSON.stringify(result));
              try { if (encoded.length > config.maximumResultBytes) failure('too-large'); }
              finally { encoded.fill(0); }
              state.result = result;
            } catch (error) {
              if (!state.failureFrames?.length) rememberFailure(error);
              arbitration = null;
              if (window[config.key] === state) state.result = { status: timedOut ? 'timed-out'
                : controller.signal.aborted ? 'canceled'
                : ['login-required', 'too-large', 'timed-out', 'needs-review'].includes(error) ? error : 'needs-review' };
            } finally { clearTimeout(timeout); controller.abort(); }
          })();
          return 'started';
        })()
        """;
    }
}
