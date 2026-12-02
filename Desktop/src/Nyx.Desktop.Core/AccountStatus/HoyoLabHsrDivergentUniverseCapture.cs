using System.Text;
using System.Text.Json;

namespace Nyx.Desktop.Core.AccountStatus;

public enum HoyoLabHsrDivergentUniverseReadStatus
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

public sealed record HoyoLabHsrDivergentUniverseReadResult(HoyoLabHsrDivergentUniverseReadStatus Status, HoyoLabHsrDivergentUniverseSnapshot? Snapshot = null)
{
    public string? Diagnostic { get; init; }
    public override string ToString() => nameof(HoyoLabHsrDivergentUniverseReadResult);
}

/// <summary>Bounded, read-only capture in the existing selected-role publisher session.</summary>
public static class HoyoLabHsrDivergentUniverseCapture
{
    public const int MaximumResultBytes = 3 * 1024 * 1024;
    public const int TimeoutSeconds = 45;

    public static HoyoLabHsrDivergentUniverseReadResult ParseResult(string json, PublisherRoleBinding expectedRole)
    {
        if (!PublisherAccountCatalog.IsValidRoleBinding("hsr", expectedRole)
            || string.IsNullOrEmpty(json) || json.Length > MaximumResultBytes
            || Encoding.UTF8.GetByteCount(json) > MaximumResultBytes)
            return new(HoyoLabHsrDivergentUniverseReadStatus.NeedsReview);
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(HoyoLabHsrDivergentUniverseReadStatus.NeedsReview);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
                if (!names.Add(property.Name)) return new(HoyoLabHsrDivergentUniverseReadStatus.NeedsReview);
            if (!root.TryGetProperty("status", out var state) || state.ValueKind != JsonValueKind.String)
                return new(HoyoLabHsrDivergentUniverseReadStatus.NeedsReview);
            if (state.GetString() != "done")
                return new(names.SetEquals(["status"]) ? state.GetString() switch
                {
                    "login-required" => HoyoLabHsrDivergentUniverseReadStatus.LoginRequired,
                    "canceled" => HoyoLabHsrDivergentUniverseReadStatus.Canceled,
                    "timed-out" => HoyoLabHsrDivergentUniverseReadStatus.TimedOut,
                    "too-large" => HoyoLabHsrDivergentUniverseReadStatus.TooLarge,
                    _ => HoyoLabHsrDivergentUniverseReadStatus.NeedsReview,
                } : HoyoLabHsrDivergentUniverseReadStatus.NeedsReview);
            if (!names.SetEquals(["status", "roleId", "server", "count", "divergentUniverse"])
                || root.GetProperty("roleId").ValueKind != JsonValueKind.String
                || root.GetProperty("roleId").GetString() != expectedRole.RoleId
                || root.GetProperty("server").ValueKind != JsonValueKind.String
                || root.GetProperty("server").GetString() != expectedRole.Server
                || !root.GetProperty("count").TryGetInt32(out var count))
                return new(HoyoLabHsrDivergentUniverseReadStatus.NeedsReview);
            var snapshot = new HoyoLabHsrDivergentUniverseSnapshot(root.GetProperty("divergentUniverse"));
            return HoyoLabHsrDivergentUniverseRules.IsValid(snapshot)
                && count == snapshot.Data.GetProperty("windows").EnumerateArray().Sum(window => window.GetProperty("records").GetArrayLength())
                ? new(HoyoLabHsrDivergentUniverseReadStatus.Completed, HoyoLabHsrDivergentUniverseRules.Normalize(snapshot))
                : new(HoyoLabHsrDivergentUniverseReadStatus.NeedsReview);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return new(HoyoLabHsrDivergentUniverseReadStatus.NeedsReview);
        }
    }

    public static string CreateScript(string controllerKey, PublisherRoleBinding role)
    {
        if (!PublisherAccountCatalog.IsValidRoleBinding("hsr", role))
            throw new ArgumentException("Invalid Star Rail role.", nameof(role));
        if (controllerKey is null || !controllerKey.StartsWith("__pengoNyxHsrDivergentUniverse_", StringComparison.Ordinal)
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
          const digits = (value, positive = false) => {
            text(value,1,20);
            if(!/^(?:0|[1-9][0-9]*)$/.test(value)||(positive&&value==='0')) failure('needs-review');
            return value;
          };
          const kind = (value, allowed) => allowed.includes(text(value,1,64)) ? value : failure('needs-review');
          const artwork = value => { text(value,0,4096); };
          function unique(value,maximum,project,identity='id') {
            const result=rows(value,maximum).map(project);
            if(new Set(result.map(item=>item[identity])).size!==result.length) failure('needs-review');
            return result;
          }
          function info(raw) {
            exact(raw,['area_id','exist_data','level','id']);
            const value={areaId:digits(raw.area_id),exists:flag(raw.exist_data),level:integer(raw.level),id:integer(raw.id)};
            if(value.exists?(value.areaId==='0'||value.id===0):(value.areaId!=='0'||value.id!==0||value.level!==0)) failure('needs-review');
            return value;
          }
          function brief(raw) {
            exact(raw,['title','icon','common_info','common_info_v2']);
            artwork(raw.icon);
            if(raw.common_info!==null) failure('needs-review');
            return {title:text(raw.title,0,256),info:info(raw.common_info_v2)};
          }
          function season(raw) {
            exact(raw,['season_id','season_level','season_name','icon']);artwork(raw.icon);
            return {id:digits(raw.season_id,true),level:digits(raw.season_level),name:text(raw.season_name,1,256)};
          }
          function summary(raw) {
            exact(raw,['season_level','weekly_score','weekly_score_max','possibility_gallery_progress','skill_tree_activated',
              'season_task_total','season_task_finished','normal_record_brief','weekly_record_brief','finished_weekly',
              'rogue_tourn_exp_is_full','titan_total','titan_current','season_title_list','possibility_gallery_total','possibility_gallery_finished']);
            return {seasonLevel:digits(raw.season_level),weeklyScore:digits(raw.weekly_score),weeklyMaximum:digits(raw.weekly_score_max),
              possibilityProgress:digits(raw.possibility_gallery_progress),skillTreeActivated:digits(raw.skill_tree_activated),
              seasonTasks:digits(raw.season_task_finished),seasonTaskMaximum:digits(raw.season_task_total),
              normalBrief:brief(raw.normal_record_brief),weeklyBrief:brief(raw.weekly_record_brief),finishedWeekly:flag(raw.finished_weekly),
              experienceFull:flag(raw.rogue_tourn_exp_is_full),titanTotal:digits(raw.titan_total),titanCurrent:digits(raw.titan_current),
              seasons:unique(raw.season_title_list,128,season),possibilityTotal:digits(raw.possibility_gallery_total),
              possibilityFinished:digits(raw.possibility_gallery_finished)};
          }
          function sourceTime(raw) {
            exact(raw,['year','month','day','hour','minute','second']);
            for(const name of Object.keys(raw))integer(raw[name]);
            const pad=v=>String(v).padStart(2,'0');
            const value=String(raw.year).padStart(4,'0')+'-'+pad(raw.month)+'-'+pad(raw.day)+' '+pad(raw.hour)+':'+pad(raw.minute)+':'+pad(raw.second);
            if(raw.year<1||raw.year>9999||value.length!==19||!Number.isFinite(Date.parse(value.replace(' ','T')+'Z'))
              ||new Date(value.replace(' ','T')+'Z').toISOString().slice(0,19)!==value.replace(' ','T')) failure('needs-review');
            return value;
          }
          function character(raw) {
            exact(raw,['id','icon','level','rarity','element','rank','is_trial']);artwork(raw.icon);
            const value={id:integer(raw.id,1),level:integer(raw.level,1),rarity:integer(raw.rarity),
              element:kind(raw.element,['physical','fire','ice','lightning','wind','quantum','imaginary']),eidolons:integer(raw.rank),trial:flag(raw.is_trial)};
            if(value.level>100||![4,5].includes(value.rarity)||value.eidolons>6)failure('needs-review');
            return value;
          }
          function path(raw) {
            exact(raw,['id','name','cnt']);return {id:integer(raw.id,1),name:text(raw.name,1,256),count:integer(raw.cnt)};
          }
          function blessing(raw) {
            exact(raw,['id','name','is_evoluted','rank']);
            return {id:integer(raw.id,1),name:text(raw.name,1,256),upgraded:flag(raw.is_evoluted),rank:integer(raw.rank)};
          }
          function blessingGroup(raw) {
            exact(raw,['base_type','items']);const base=path(raw.base_type),items=unique(raw.items,512,blessing);
            if(base.count!==items.length)failure('needs-review');return {path:base,items};
          }
          function curio(raw) {
            exact(raw,['id','name','icon','rank']);artwork(raw.icon);
            return {id:integer(raw.id,1),name:text(raw.name,1,256),rank:integer(raw.rank)};
          }
          function equation(raw) {
            exact(raw,['id','icon','sub_icon','name','formula_category']);artwork(raw.icon);artwork(raw.sub_icon);
            return {id:digits(raw.id,true),name:text(raw.name,1,256),category:digits(raw.formula_category)};
          }
          function mask(raw) {
            if(raw===null)return null;
            exact(raw,['style_id','style_level','title','desc','icon']);artwork(raw.icon);
            return {id:digits(raw.style_id,true),level:integer(raw.style_level),name:text(raw.title,1,256),description:text(raw.desc,0,8192)};
          }
          function waypoint(raw) {
            exact(raw,['unique_id','composition_type','level','type_name','icon_path','attribute_id_list','bg_color']);artwork(raw.icon_path);
            const attributes=rows(raw.attribute_id_list,128).map(v=>digits(v,true));
            if(new Set(attributes).size!==attributes.length)failure('needs-review');
            return {id:digits(raw.unique_id,true),type:digits(raw.composition_type),level:integer(raw.level),name:text(raw.type_name,1,256),
              attributes,background:digits(raw.bg_color)};
          }
          function record(raw) {
            exact(raw,['finish_time','final_lineup','base_type_list','buffs','miracles','hex_miracles','formula_list','common_info',
              'easy_mode','rank_mode','titan_bless_list','common_info_v2','persona_style','room_card_list']);
            // Legacy difficulty/titan variants are not qualified by the current official record.
            if(raw.common_info!==null||rows(raw.titan_bless_list,0).length)failure('needs-review');
            const value={sourceTime:sourceTime(raw.finish_time),characters:unique(raw.final_lineup,8,character),
              paths:unique(raw.base_type_list,32,path),blessings:rows(raw.buffs,32).map(blessingGroup),
              curios:unique(raw.miracles,256,curio),weightedCurios:unique(raw.hex_miracles,256,curio),
              equations:unique(raw.formula_list,128,equation),easyMode:integer(raw.easy_mode),
              mode:kind(raw.rank_mode,['rankModePractise','rankModeRank']),info:info(raw.common_info_v2),
              mask:mask(raw.persona_style),waypoints:unique(raw.room_card_list,128,waypoint)};
            if(!value.characters.length||!value.info.exists||value.paths.length!==value.blessings.length
              ||new Set(value.blessings.map(g=>g.path.id)).size!==value.blessings.length
              ||value.blessings.some(g=>!value.paths.some(p=>p.id===g.path.id&&p.name===g.path.name&&p.count===g.path.count)))failure('needs-review');
            return value;
          }
          function windowRecords(raw,scope) {
            exact(raw,['challenge_id','weekly_name','weekly_buff_desc','weekly_challenge_counts','records']);
            const value={scope,challengeId:digits(raw.challenge_id),name:text(raw.weekly_name,0,256),
              effects:rows(raw.weekly_buff_desc,128).map(v=>text(v,0,8192)),attempts:digits(raw.weekly_challenge_counts),
              records:rows(raw.records,3).map(record)};
            if(scope==='ordinary'?(value.challengeId!=='0'||value.name!==''||value.effects.length!==0):value.challengeId==='0')failure('needs-review');
            return value;
          }
          function project(raw) {
            exact(raw,['basic','normal_detail','cur_week_detail','last_week_detail','role']);
            exact(raw.role,['server','nickname','level']);text(raw.role.nickname,1,256);integer(raw.role.level);
            if(raw.role.server!==config.server)failure('needs-review');
            const value={summary:summary(raw.basic),windows:[windowRecords(raw.normal_detail,'ordinary'),
              windowRecords(raw.cur_week_detail,'current-week'),windowRecords(raw.last_week_detail,'previous-week')]};
            if(!value.windows.some(w=>w.records.length))failure('needs-review');
            return value;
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
            let divergentUniverse = null;
            try {
              await verifyRole();
              const url = new URL(recordBase + 'rogue_tourn');
              url.searchParams.set('role_id',config.roleId);
              url.searchParams.set('server',config.server);
              url.searchParams.set('need_detail','true');
              divergentUniverse = project(await request(url.href));
              await verifyRole();
              current();
              const result = { status: 'done', roleId: config.roleId, server: config.server,
                count: divergentUniverse.windows.reduce((sum,w)=>sum+w.records.length,0), divergentUniverse };
              const encoded = new TextEncoder().encode(JSON.stringify(result));
              try { if (encoded.length > config.maximumResultBytes) failure('too-large'); }
              finally { encoded.fill(0); }
              state.result = result;
            } catch (error) {
              if (!state.failureFrames?.length) rememberFailure(error);
              divergentUniverse = null;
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
