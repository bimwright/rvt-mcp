using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin
{
    public static class McpResponsePrivacy
    {
        public static object RedactDataForResponse(string toolName, object data)
        {
            if (!string.Equals(toolName, "send_code_to_revit", System.StringComparison.OrdinalIgnoreCase) || data == null)
                return data;

            try
            {
                var json = JsonConvert.SerializeObject(data, Formatting.None);
                var redacted = BakeRedactor.RedactForBake(json, redactResultFields: true);
                return JToken.Parse(redacted);
            }
            catch
            {
                return new JObject
                {
                    ["result"] = BakeRedactor.RedactForBake(data.ToString(), redactResultFields: true)
                };
            }
        }

        public static string RedactErrorForResponse(string error)
        {
            if (string.IsNullOrEmpty(error))
                return error;

            // Run BakeRedactor first so full paths (including spaced folder names and filenames with spaces
            // before the extension) collapse directly to <project_file>/<family_file>/<local_path>, then
            // let ErrorSanitizer catch any remaining Unix paths (BW-REDACT-001 FC-RED-01/02).
            return ErrorSanitizer.Sanitize(BakeRedactor.RedactForBake(error));
        }
    }
}
