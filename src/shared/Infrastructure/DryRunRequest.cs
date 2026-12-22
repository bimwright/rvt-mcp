using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    /// <summary>Recognizes a dry run in a command's parameters, for the gateway and the add-in.</summary>
    public static class DryRunRequest
    {
        /// <summary>True when dryRun or dry_run is sent with anything but false. A default is not looked up.</summary>
        public static bool IsRequested(JToken parameters)
            => parameters is JObject json && (IsOn(json["dryRun"]) || IsOn(json["dry_run"]));

        private static bool IsOn(JToken flag)
            => flag != null && flag.Type != JTokenType.Null && !(flag.Type == JTokenType.Boolean && !(bool)flag);
    }
}
