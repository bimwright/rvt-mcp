using System.Linq;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>Recognizes a dry run in a command's parameters, for the gateway and the add-in.</summary>
    public static class DryRunRequest
    {
        /// <summary>True when dryRun or dry_run is sent with anything but false. A default is not looked up.</summary>
        public static bool IsRequested(JToken parameters)
            => parameters is JObject json && (IsOn(json["dryRun"]) || IsOn(json["dry_run"]));

        /// <summary>True for the data of a command that ran as a dry run, or of a batch in which every command did.</summary>
        public static bool IsResult(JToken data)
        {
            if (!(data is JObject json)) return false;
            if (json["results"] is JArray results && json["rolledBack"] != null)
                return results.Count > 0 && results.All(step => IsResult((step as JObject)?["data"]));
            return IsTrue(json["dry_run"]) || IsTrue(json["dryRun"]);
        }

        private static bool IsTrue(JToken flag) => flag?.Type == JTokenType.Boolean && (bool)flag;

        private static bool IsOn(JToken flag)
            => flag != null && flag.Type != JTokenType.Null && !(flag.Type == JTokenType.Boolean && !(bool)flag);
    }
}
