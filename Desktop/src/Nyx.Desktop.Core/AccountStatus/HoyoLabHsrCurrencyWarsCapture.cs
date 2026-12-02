using System.Text;
using System.Text.Json;

namespace Nyx.Desktop.Core.AccountStatus;

public enum HoyoLabHsrCurrencyWarsReadStatus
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

public sealed record HoyoLabHsrCurrencyWarsReadResult(HoyoLabHsrCurrencyWarsReadStatus Status, HoyoLabHsrCurrencyWarsSnapshot? Snapshot = null)
{
    public string? Diagnostic { get; init; }
    public override string ToString() => nameof(HoyoLabHsrCurrencyWarsReadResult);
}

/// <summary>Bounded, read-only capture in the existing selected-role publisher session.</summary>
public static class HoyoLabHsrCurrencyWarsCapture
{
    public const int MaximumResultBytes = 3 * 1024 * 1024;
    public const int TimeoutSeconds = 45;

    public static HoyoLabHsrCurrencyWarsReadResult ParseResult(string json, PublisherRoleBinding expectedRole)
    {
        if (!PublisherAccountCatalog.IsValidRoleBinding("hsr", expectedRole)
            || string.IsNullOrEmpty(json) || json.Length > MaximumResultBytes
            || Encoding.UTF8.GetByteCount(json) > MaximumResultBytes)
            return new(HoyoLabHsrCurrencyWarsReadStatus.NeedsReview);
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(HoyoLabHsrCurrencyWarsReadStatus.NeedsReview);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
                if (!names.Add(property.Name)) return new(HoyoLabHsrCurrencyWarsReadStatus.NeedsReview);
            if (!root.TryGetProperty("status", out var state) || state.ValueKind != JsonValueKind.String)
                return new(HoyoLabHsrCurrencyWarsReadStatus.NeedsReview);
            if (state.GetString() != "done")
                return new(names.SetEquals(["status"]) ? state.GetString() switch
                {
                    "login-required" => HoyoLabHsrCurrencyWarsReadStatus.LoginRequired,
                    "canceled" => HoyoLabHsrCurrencyWarsReadStatus.Canceled,
                    "timed-out" => HoyoLabHsrCurrencyWarsReadStatus.TimedOut,
                    "too-large" => HoyoLabHsrCurrencyWarsReadStatus.TooLarge,
                    _ => HoyoLabHsrCurrencyWarsReadStatus.NeedsReview,
                } : HoyoLabHsrCurrencyWarsReadStatus.NeedsReview);
            if (!names.SetEquals(["status", "roleId", "server", "count", "currencyWars"])
                || root.GetProperty("roleId").ValueKind != JsonValueKind.String
                || root.GetProperty("roleId").GetString() != expectedRole.RoleId
                || root.GetProperty("server").ValueKind != JsonValueKind.String
                || root.GetProperty("server").GetString() != expectedRole.Server
                || !root.GetProperty("count").TryGetInt32(out var count))
                return new(HoyoLabHsrCurrencyWarsReadStatus.NeedsReview);
            var snapshot = new HoyoLabHsrCurrencyWarsSnapshot(root.GetProperty("currencyWars"));
            return HoyoLabHsrCurrencyWarsRules.IsValid(snapshot)
                && count == snapshot.Data.GetProperty("records").GetArrayLength()
                ? new(HoyoLabHsrCurrencyWarsReadStatus.Completed, HoyoLabHsrCurrencyWarsRules.Normalize(snapshot))
                : new(HoyoLabHsrCurrencyWarsReadStatus.NeedsReview);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return new(HoyoLabHsrCurrencyWarsReadStatus.NeedsReview);
        }
    }

    public static string CreateScript(string controllerKey, PublisherRoleBinding role)
    {
        if (!PublisherAccountCatalog.IsValidRoleBinding("hsr", role))
            throw new ArgumentException("Invalid Star Rail role.", nameof(role));
        if (controllerKey is null || !controllerKey.StartsWith("__pengoNyxHsrCurrencyWars_", StringComparison.Ordinal)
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
          const amount = value => {
            text(value,1,64);
            if(!/^(?:0|[1-9][0-9]*)(?:\.[0-9]{1,32})?$/.test(value)) failure('needs-review');
            return value;
          };
          const kind = (value, allowed) => allowed.includes(text(value,1,64)) ? value : failure('needs-review');
          const artwork = value => { text(value,0,4096); };
          function unique(value,maximum,project,identity='id') {
            const result=rows(value,maximum).map(project);
            if(new Set(result.map(item=>item[identity])).size!==result.length) failure('needs-review');
            return result;
          }
          function division(raw) {
            exact(raw,['icon','level','name_with_num','name','is_promotion','icon_with_bg']);
            artwork(raw.icon);artwork(raw.icon_with_bg);
            return {level:digits(raw.level),name:text(raw.name,0,256),nameWithNumber:text(raw.name_with_num,0,256),promotion:flag(raw.is_promotion)};
          }
          function season(raw) {
            exact(raw,['season_id','season_level','division_level','division_name','icon','icon_with_bg']);
            artwork(raw.icon);artwork(raw.icon_with_bg);
            return {id:digits(raw.season_id,true),level:digits(raw.season_level),divisionLevel:digits(raw.division_level),divisionName:text(raw.division_name,0,256)};
          }
          function summary(raw) {
            exact(raw,['division','season_level','weekly_score_cur','weekly_score_max','unlocked','has_played',
              'handbook_progress','trait_progress','quest_cur','quest_max','history_season_list']);
            const result={division:division(raw.division),seasonLevel:digits(raw.season_level),weeklyScore:digits(raw.weekly_score_cur),
              weeklyMaximum:digits(raw.weekly_score_max),unlocked:flag(raw.unlocked),hasPlayed:flag(raw.has_played),
              handbookProgress:digits(raw.handbook_progress),traitProgress:digits(raw.trait_progress),quests:digits(raw.quest_cur),
              questMaximum:digits(raw.quest_max),pastSeasons:unique(raw.history_season_list,128,season)};
            if(!result.unlocked||!result.hasPlayed) failure('needs-review');
            return result;
          }
          function brief(raw) {
            exact(raw,['archive_time','archive_time_ts','archive_rank','remain_hp','total_coin','lineup_coin','division']);
            const sourceTime=text(raw.archive_time,19,19),unixSeconds=digits(raw.archive_time_ts,true);
            if(!/^[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}$/.test(sourceTime)
              ||sourceTime.startsWith('0000-')||!Number.isFinite(Date.parse(sourceTime.replace(' ','T')+'Z'))
              ||new Date(sourceTime.replace(' ','T')+'Z').toISOString().slice(0,19)!==sourceTime.replace(' ','T')
              ||BigInt(unixSeconds)>253402300799n) failure('needs-review');
            return {sourceTime,unixSeconds,rank:text(raw.archive_rank,1,64),remainingHp:digits(raw.remain_hp),
              totalCurrency:digits(raw.total_coin),lineupValue:digits(raw.lineup_coin),division:division(raw.division)};
          }
          function equipment(raw) {
            exact(raw,['equip_id','icon','category','name','wiki_url']);artwork(raw.icon);artwork(raw.wiki_url);
            return {id:digits(raw.equip_id,true),category:text(raw.category,0,64),name:text(raw.name,0,256)};
          }
          function roster(raw) {
            exact(raw,['role_id','avatar_id','icon','star','rarity','is_trial','is_upgrade','equip_list','pos','role_type','name','is_projection','wiki_url']);
            artwork(raw.icon);artwork(raw.wiki_url);
            const result={id:digits(raw.role_id,true),avatarId:digits(raw.avatar_id),stars:digits(raw.star),rarity:digits(raw.rarity),
              trial:flag(raw.is_trial),upgraded:flag(raw.is_upgrade),equipment:rows(raw.equip_list,32).map(equipment),position:digits(raw.pos),
              type:kind(raw.role_type,['ArchiveRoleTypeNormal','ArchiveRoleTypeNpc']),name:text(raw.name,1,256),projection:flag(raw.is_projection)};
            if(result.type==='ArchiveRoleTypeNormal'&&result.avatarId==='0') failure('needs-review');
            return result;
          }
          function portal(raw) {
            exact(raw,['portal_id','icon','name','wiki_url']);artwork(raw.icon);artwork(raw.wiki_url);
            return {id:digits(raw.portal_id,true),name:text(raw.name,1,256)};
          }
          function augment(raw) {
            exact(raw,['augment_id','icon','name','quality','wiki_url']);artwork(raw.icon);artwork(raw.wiki_url);
            return {id:digits(raw.augment_id,true),name:text(raw.name,1,256),quality:digits(raw.quality)};
          }
          function trait(raw) {
            exact(raw,['trait_id','icon','trait_count','trait_name','quality','trait_type','wiki_url']);artwork(raw.icon);artwork(raw.wiki_url);
            return {id:digits(raw.trait_id,true),name:text(raw.trait_name,1,256),count:digits(raw.trait_count),quality:digits(raw.quality),type:digits(raw.trait_type)};
          }
          function damage(raw) {
            exact(raw,['damage_type','id','damage']);
            return {type:kind(raw.damage_type,['DamageTypeRole','DamageTypeTrait']),id:digits(raw.id,true),amount:amount(raw.damage)};
          }
          function spotlight(raw) {
            exact(raw,['spot_light_id','role_id','icon','name','desc','role_icon']);artwork(raw.icon);artwork(raw.role_icon);
            return {id:digits(raw.spot_light_id,true),rosterId:digits(raw.role_id,true),name:text(raw.name,1,256),description:text(raw.desc,0,8192)};
          }
          function lineup(raw) {
            exact(raw,['front_roles','back_roles','portal_list','augment_list','trait_list','damage_list','spot_light_list']);
            const result={front:rows(raw.front_roles,32).map(roster),back:rows(raw.back_roles,32).map(roster),
              portals:unique(raw.portal_list,32,portal),augments:unique(raw.augment_list,32,augment),traits:unique(raw.trait_list,128,trait),
              damage:rows(raw.damage_list,256).map(damage),spotlights:rows(raw.spot_light_list,32).map(spotlight)};
            const roles=[...result.front,...result.back],ids=new Set(roles.map(row=>row.id)),positions=new Set(roles.map(row=>row.position));
            if(!result.front.length||ids.size!==roles.length||positions.size!==roles.length
              ||new Set(result.damage.map(row=>row.type+':'+row.id)).size!==result.damage.length
              ||result.damage.some(row=>row.type==='DamageTypeRole'?!ids.has(row.id):!result.traits.some(trait=>trait.id===row.id))) failure('needs-review');
            return result;
          }
          function record(raw) {
            exact(raw,['archive_type','brief','lineup']);
            return {type:kind(raw.archive_type,['ArchiveTypeNormal','ArchiveTypeHard']),brief:brief(raw.brief),lineup:lineup(raw.lineup)};
          }
          function project(raw) {
            exact(raw,['grid_fight_brief','grid_fight_archive_list']);
            const result={summary:summary(raw.grid_fight_brief),records:rows(raw.grid_fight_archive_list,10).map(record)};
            if(!result.records.length) failure('needs-review');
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
            let currencyWars = null;
            try {
              await verifyRole();
              const url = new URL(recordBase + 'grid_fight');
              url.searchParams.set('role_id',config.roleId);
              url.searchParams.set('server',config.server);
              currencyWars = project(await request(url.href));
              await verifyRole();
              current();
              const result = { status: 'done', roleId: config.roleId, server: config.server,
                count: currencyWars.records.length, currencyWars };
              const encoded = new TextEncoder().encode(JSON.stringify(result));
              try { if (encoded.length > config.maximumResultBytes) failure('too-large'); }
              finally { encoded.fill(0); }
              state.result = result;
            } catch (error) {
              if (!state.failureFrames?.length) rememberFailure(error);
              currencyWars = null;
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
