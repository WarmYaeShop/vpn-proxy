using System;
using System.Collections.Generic;
using System.Linq;

namespace EpicUA
{
    // Only a selected VPN route enters the subscription's balancers. Provider-wide
    // DNS, listeners and direct-routing rules do not belong to the application's config.
    sealed class VpnGroup
    {
        const string Node = "group.node.", Pool = "group.pool.", In = "group.in.";
        const string Entry = "group.entry";
        public readonly Dictionary<string, object> Profile;
        readonly string primary;

        VpnGroup(Dictionary<string, object> profile, string primaryTag)
        {
            Profile = profile;
            primary = primaryTag;
        }

        static string Tag(object item) { return Json.Str(item, "tag"); }
        static string[] Strings(object item, string key)
        {
            return (Json.Arr(item, key) ?? new object[0]).OfType<string>().ToArray();
        }
        static Dictionary<string, object> Copy(object item)
        {
            return new Dictionary<string, object>((Dictionary<string, object>)item);
        }
        static bool HasOnly(object item, params string[] keys)
        {
            var d = item as Dictionary<string, object>;
            return d != null && d.Keys.All(k => keys.Contains(k));
        }

        public static VpnGroup Read(object config, List<object> nodes)
        {
            var routing = Json.Get(config, "routing");
            var balancers = Json.Arr(routing, "balancers") ?? new object[0];
            var rules = Json.Arr(routing, "rules") ?? new object[0];
            var primary = rules.LastOrDefault(r => HasOnly(r, "type", "network", "balancerTag") &&
                new HashSet<string>(Json.Str(r, "network").Split(',').Select(n => n.Trim())).SetEquals(new[] {"tcp", "udp"}));
            if (primary == null || balancers.Length == 0) return null;
            var loops = Json.Arr(config, "outbounds").Where(o => Json.Str(o, "protocol") == "loopback").ToArray();
            var members = nodes.Concat(loops).ToArray();
            var tags = new HashSet<string>(members.Select(Tag), StringComparer.Ordinal);
            var pools = new HashSet<string>(balancers.Select(Tag), StringComparer.Ordinal);
            if (tags.Count != members.Length || tags.Contains("") || pools.Count != balancers.Length ||
                pools.Contains("") || !pools.Contains(Json.Str(primary, "balancerTag"))) return null;
            foreach (var node in nodes)
            {
                string address; int port;
                if (!Subscription.Endpoint(node, out address, out port) || address == "0.0.0.0" || port > 65535 ||
                    Json.Get(node,"proxySettings") != null ||
                    Json.Str(Json.Get(Json.Get(node,"streamSettings"),"sockopt"),"dialerProxy").Length != 0) return null;
            }
            var loopTargets = new Dictionary<string, string>(StringComparer.Ordinal);
            var loopRules = new List<object>();
            foreach (var loop in loops)
            {
                string input = Json.Str(Json.Get(loop, "settings"), "inboundTag");
                var matches = rules.Where(r => HasOnly(r, "type", "inboundTag", "balancerTag") &&
                    Strings(r, "inboundTag").Contains(input)).ToArray();
                if (input.Length == 0 || matches.Length != 1 || !pools.Contains(Json.Str(matches[0],"balancerTag"))) return null;
                loopTargets.Add(Tag(loop), Json.Str(matches[0],"balancerTag"));
                if (!loopRules.Contains(matches[0])) loopRules.Add(matches[0]);
            }
            var fallbacks = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var pool in balancers)
            {
                var selectors = Strings(pool, "selector");
                if (selectors.Length == 0 || selectors.Any(s => s.Length == 0 ||
                    !nodes.Any(n => Tag(n).StartsWith(s, StringComparison.Ordinal)) ||
                    loops.Any(l => Tag(l).StartsWith(s, StringComparison.Ordinal)))) return null;
                var fallback = Json.Str(pool, "fallbackTag");
                if (fallback.Length > 0 && !tags.Contains(fallback)) return null;
                string target;
                if (loopTargets.TryGetValue(fallback, out target)) fallbacks.Add(Tag(pool), target);
            }
            foreach (var pool in pools)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal);
                string next = pool;
                while (fallbacks.TryGetValue(next, out next)) if (!visited.Add(next)) return null;
            }
            loopRules.Add(primary);
            var profile = Json.Obj("outbounds", members, "routing", Json.Obj("rules",loopRules.ToArray(),"balancers",balancers));
            foreach (string key in new[] {"observatory","burstObservatory"})
                if (Json.Get(config,key) is Dictionary<string,object>) profile[key] = Json.Get(config,key);
            return new VpnGroup(profile, Json.Str(primary, "balancerTag"));
        }

        public static Dictionary<string, object> Entrance(string tag)
        {
            return Json.Obj("protocol","loopback","tag",tag,"settings",Json.Obj("inboundTag",Entry));
        }

        public void Attach(Dictionary<string, object> config)
        {
            var outbounds = Json.Arr(config, "outbounds").ToList();
            foreach (var member in Json.Arr(Profile, "outbounds"))
            {
                string tag = Node + Tag(member);
                if (Json.Str(member, "protocol") == "loopback")
                    outbounds.Add(Json.Obj("protocol","loopback","tag",tag,"settings",
                        Json.Obj("inboundTag",In + Json.Str(Json.Get(member,"settings"),"inboundTag"))));
                else outbounds.Add(Core.TransportOutbound((Dictionary<string,object>)member, tag));
            }
            config["outbounds"] = outbounds.ToArray();
            var source = Json.Get(Profile,"routing");
            var routing = (Dictionary<string,object>)config["routing"];
            routing["balancers"] = Json.Arr(source,"balancers").Select(p => {
                var pool = Copy(p);
                pool["tag"] = Pool + Tag(p);
                pool["selector"] = Strings(p,"selector").Select(s => Node+s).ToArray();
                if (Json.Str(p,"fallbackTag").Length > 0) pool["fallbackTag"] = Node + Json.Str(p,"fallbackTag");
                return pool;
            }).ToArray();
            var scoped = new List<object> { Json.Obj("type","field","inboundTag",new[] {Entry},"balancerTag",Pool+primary) };
            foreach (var rule in Json.Arr(source,"rules").Where(r => Json.Arr(r,"inboundTag") != null))
                scoped.Add(Json.Obj("type","field","inboundTag",Strings(rule,"inboundTag").Select(s => In+s).ToArray(),
                    "balancerTag",Pool+Json.Str(rule,"balancerTag")));
            routing["rules"] = scoped.Concat(Json.Arr(routing,"rules")).ToArray();
            foreach (string key in new[] {"observatory","burstObservatory"})
            {
                object value;
                if (!Profile.TryGetValue(key,out value)) continue;
                var observer = Copy(value);
                var watched = Strings(value,"subjectSelector");
                var pools = Json.Arr(source,"balancers");
                var ping = Json.Get(value,"pingConfig") as Dictionary<string,object>;
                // The single-primary subscription template schedules two samples over six minutes.
                // Keep its two-sample decision and reserve, but shorten the wait after a live node stalls.
                if (key == "burstObservatory" && Json.Str(ping,"interval") == "3m" && Json.Str(ping,"sampling") == "2" &&
                    pools.Length == 1 && watched.Length == 1 && Strings(pools[0],"selector").SequenceEqual(watched) &&
                    Json.Str(pools[0],"fallbackTag").Length > 0 &&
                    !Json.Str(pools[0],"fallbackTag").StartsWith(watched[0], StringComparison.Ordinal) &&
                    Json.Arr(Profile,"outbounds").Count(o => Tag(o).StartsWith(watched[0], StringComparison.Ordinal)) == 1)
                {
                    var faster = Copy(ping);
                    faster["interval"] = "10s";
                    observer["pingConfig"] = faster;
                }
                observer["subjectSelector"] = watched.Select(s => Node+s).ToArray();
                config[key] = observer;
            }
        }
    }
}
