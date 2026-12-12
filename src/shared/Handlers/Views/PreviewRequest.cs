using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>The checked input of preview_changes, with its defaults applied.</summary>
    internal sealed class PreviewRequest
    {
        private PreviewRequest() { }

        internal JArray Commands { get; private set; }
        internal List<long> ElementIds { get; private set; }
        internal long? ViewId { get; private set; }
        internal int PixelSize { get; private set; }
        internal bool FrameChanges { get; private set; }

        /// <summary>Throws ArgumentException with the reason when the input cannot be previewed.</summary>
        internal static PreviewRequest Parse(string paramsJson)
        {
            var json = JObject.Parse(paramsJson);
            var commands = json["commands"] as JArray;
            var commandError = PreviewRules.CommandError(commands);
            if (commandError != null) throw new ArgumentException(commandError);

            var pixelSize = json.Value<int?>("pixel_size") ?? 1024;
            if (pixelSize < 256 || pixelSize > 4096) throw new ArgumentException("pixel_size must be between 256 and 4096.");

            return new PreviewRequest
            {
                Commands = commands,
                ElementIds = PreviewRules.ElementIds(commands),
                ViewId = json.Value<long?>("view_id"),
                PixelSize = pixelSize,
                FrameChanges = (json.Value<string>("frame") ?? "changes") == "changes"
            };
        }
    }
}
