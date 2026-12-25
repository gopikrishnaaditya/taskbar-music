using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace NowPlayingWidget
{
    // Small helpers for reading the built-in player's JSON messages.
    static class Json
    {
        static readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };
        public static string Write(object o) { return serializer.Serialize(o); }
        public static Dictionary<string, object> Read(string s) { return serializer.DeserializeObject(s) as Dictionary<string, object>; }
        static object Get(Dictionary<string, object> d, string key) { object v; return d != null && d.TryGetValue(key, out v) ? v : null; }
        public static string Text(Dictionary<string, object> d, string key) { return Get(d, key) as string ?? ""; }
        public static bool Flag(Dictionary<string, object> d, string key) { return Get(d, key) as bool? ?? false; }
        public static double Number(Dictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            return v is int || v is long || v is decimal || v is double ? Convert.ToDouble(v) : 0;
        }
        public static Dictionary<string, object> Object(Dictionary<string, object> d, string key) { return Get(d, key) as Dictionary<string, object>; }
        public static IEnumerable<Dictionary<string, object>> List(Dictionary<string, object> d, string key)
        {
            var all = Get(d, key) as object[];
            if (all == null) yield break;
            foreach (var o in all)
            {
                var item = o as Dictionary<string, object>;
                if (item != null) yield return item;
            }
        }
    }
}
