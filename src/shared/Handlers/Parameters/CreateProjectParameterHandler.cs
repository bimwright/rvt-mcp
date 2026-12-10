using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtMcp.Plugin.Handlers
{
    public class CreateProjectParameterHandler : IRevitCommand
    {
        public string Name => "create_project_parameter";
        public string Description => "Create a pure project parameter and bind it to categories.";

        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""required"": [""name"", ""dataTypeId"", ""categories""],
  ""properties"": {
    ""name"": { ""type"": ""string"" },
    ""dataTypeId"": { ""type"": ""string"" },
    ""categories"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
    ""bindingKind"": {
      ""type"": ""string"",
      ""enum"": [""instance"", ""type""],
      ""default"": ""instance""
    },
    ""parameterGroupId"": {
      ""type"": ""string""
    },
    ""allowIfApiUnsupported"": {
      ""type"": ""boolean"",
      ""default"": false,
      ""description"": ""Must remain false unless the implementation verifies a pure project parameter API path.""
    }
  }
}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            // Explicitly fail under the unverified Revit public API constraints
            return CommandResult.Fail("create_project_parameter is not supported: the Revit 2022-2027 API cannot create a non-shared project parameter. Use create_shared_parameter, then bind_shared_parameter.");
        }
    }
}
