using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using RvtMcp.Server.Prompts;

namespace RvtMcp.Server
{
    [McpServerToolType, Toolset("meta")]
    public class WorkflowGuideTools
    {
        [McpServerTool(Name = "revit_get_workflow", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
         Description(
             "Read a bundled or user-saved Revit workflow guide (or list all available guides when name is omitted): " +
             "change (disciplined survey-first edit guide), getting_started, model_audit, pre_issue_check, drawing_layout, stairs, rebind_shared_report, plus any custom skills saved with revit_save_skill. " +
             "Honors --read-only and active toolsets. Read-only fallback for clients without MCP Skills. " +
             "Example: {name: \"change\"} to read a guide, or {} to list all workflows.")]
        public static string GetWorkflow(
            [Description("Workflow or user skill name (e.g. change, getting_started, company-bep, or skill://<name>/SKILL.md), or omit to list all.")]
            string name = null)
        {
            var config = ServerState.Config;
            var enabled = ToolsetFilter.Resolve(config);
            var sessionId = PromptRequestLogging.CurrentSessionId ?? "stdio";
            var callCtx = TargetCallContext.Current;
            var clientName = callCtx?.ClientNameResolved == true ? callCtx.ClientName : ToolGateway.ClientName;

            if (string.IsNullOrWhiteSpace(name))
            {
                PromptRequestLogging.LogWorkflowTool(name, null, sessionId, clientName);
                var items = new List<object>();
                foreach (var w in WorkflowCatalog.All)
                {
                    items.Add(new
                    {
                        name = w.Id,
                        source = "built-in",
                        prompt = w.PromptName,
                        skill = w.SkillUri,
                        description = w.Description,
                        available = WorkflowCatalog.IsAvailable(w, enabled, config, out _)
                    });
                }
                foreach (var u in UserSkillStore.ListAll())
                {
                    items.Add(new
                    {
                        name = u.Name,
                        source = "user",
                        prompt = (string)null,
                        skill = u.SkillUri,
                        description = u.Description,
                        available = UserSkillStore.IsAvailable(u, enabled, config, out _),
                        updated_utc = u.UpdatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                    });
                }

                return JsonConvert.SerializeObject(new
                {
                    workflows = items,
                    skills_dir = UserSkillStore.SkillsDirectory,
                    hint = "Call revit_get_workflow(name=\"change\") (or any listed workflow/user skill name) to load its full procedure."
                }, Formatting.Indented);
            }

            if (WorkflowCatalog.TryFind(name, out var def))
            {
                PromptRequestLogging.LogWorkflowTool(name, def, sessionId, clientName);
                return WorkflowCatalog.RenderBody(def, enabled, config);
            }

            if (UserSkillStore.TryFind(name, out var userSkill))
            {
                PromptRequestLogging.LogWorkflowTool(name, null, sessionId, clientName, matchedUserSkill: true);
                return UserSkillStore.RenderBody(userSkill, enabled, config);
            }

            PromptRequestLogging.LogWorkflowTool(name, null, sessionId, clientName);
            var availableNames = WorkflowCatalog.All.Select(w => w.Id)
                .Concat(UserSkillStore.ListAll().Select(u => u.Name))
                .ToArray();
            return JsonConvert.SerializeObject(new
            {
                ok = false,
                error = "INVALID_ARGUMENT: unknown workflow name. Call revit_get_workflow() with no arguments to list available workflows.",
                available_workflows = availableNames
            }, Formatting.Indented);
        }

        [McpServerTool(Name = "revit_save_skill", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
         Description(
             "Save a user-defined Markdown workflow skill to local MCP storage (%LOCALAPPDATA%\\Bimwright\\rvt-mcp\\skills\\<name>\\SKILL.md) without Revit. " +
             "Served immediately via MCP Skills and revit_get_workflow. Built-in skills cannot be overwritten. " +
             "Set overwrite=true to replace an existing user skill. Changes local storage; Revit Undo cannot restore it. " +
             "Example: {\"name\":\"company-bep\",\"description\":\"Company BIM naming and QA checklist.\",\"content\":\"# Company BEP\\n1. Check view naming.\"}.")]
        public static string SaveSkill(
            [Description("Lowercase kebab-case skill name (1-64 chars, e.g. company-bep). Cannot match a built-in skill.")]
            string name,
            [Description("Short single-line description (<=500 chars) shown in skills/list and revit_get_workflow.")]
            string description,
            [Description("Markdown procedure body (<=96 KiB UTF-8). Declarative guidance only; server safety gates still apply.")]
            string content,
            [Description("Optional comma-separated required toolsets (e.g. 'sheets,annotation'). Omit if no extra toolsets are required.")]
            string required_toolsets = null,
            [Description("Set true to update an existing user skill; default false refuses overwriting an existing skill.")]
            bool overwrite = false)
        {
            var sessionId = PromptRequestLogging.CurrentSessionId ?? "stdio";
            var callCtx = TargetCallContext.Current;
            var clientName = callCtx?.ClientNameResolved == true ? callCtx.ClientName : ToolGateway.ClientName;

            if (ServerState.Config?.IsConfigCorrupt == true)
            {
                PromptRequestLogging.LogSkillMutation("save", ok: false, sessionId, clientName);
                return JsonConvert.SerializeObject(new
                {
                    ok = false,
                    error = "CONFIG_CORRUPT: rvtmcp.config.json is unreadable or invalid JSON. Writes, send_code, ToolBaker, and skill edits are disabled until the configuration file is repaired or removed."
                }, Formatting.Indented);
            }

            if (ServerState.Config?.ReadOnlyOrDefault == true)
            {
                PromptRequestLogging.LogSkillMutation("save", ok: false, sessionId, clientName);
                return JsonConvert.SerializeObject(new
                {
                    ok = false,
                    error = "READ_ONLY: revit_save_skill is disabled when the server runs with --read-only."
                }, Formatting.Indented);
            }

            var result = UserSkillStore.Save(name, description, content, required_toolsets, overwrite);
            PromptRequestLogging.LogSkillMutation("save", result.Ok, sessionId, clientName);
            if (!result.Ok)
            {
                return JsonConvert.SerializeObject(new
                {
                    ok = false,
                    error = result.Error
                }, Formatting.Indented);
            }

            var saved = result.Skill;
            return JsonConvert.SerializeObject(new
            {
                ok = true,
                action = result.Action,
                name = saved.Name,
                skill = saved.SkillUri,
                description = saved.Description,
                required_toolsets = saved.RequiredToolsets,
                path = saved.FilePath,
                bytes = saved.SizeBytes,
                sha256 = saved.Sha256,
                updated_utc = saved.UpdatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            }, Formatting.Indented);
        }

        [McpServerTool(Name = "revit_delete_skill", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
         Description(
             "Delete a user-defined workflow skill from local MCP storage (%LOCALAPPDATA%\\Bimwright\\rvt-mcp\\skills\\<name>) without Revit. " +
             "Built-in skills cannot be deleted. Immediately removes the skill from MCP Skills and revit_get_workflow. " +
             "Changes local storage; Revit Undo cannot restore it. Example: {\"name\":\"company-bep\"}.")]
        public static string DeleteSkill(
            [Description("User skill name (e.g. company-bep) or skill URI (skill://company-bep/SKILL.md).")]
            string name)
        {
            var sessionId = PromptRequestLogging.CurrentSessionId ?? "stdio";
            var callCtx = TargetCallContext.Current;
            var clientName = callCtx?.ClientNameResolved == true ? callCtx.ClientName : ToolGateway.ClientName;

            if (ServerState.Config?.IsConfigCorrupt == true)
            {
                PromptRequestLogging.LogSkillMutation("delete", ok: false, sessionId, clientName);
                return JsonConvert.SerializeObject(new
                {
                    ok = false,
                    error = "CONFIG_CORRUPT: rvtmcp.config.json is unreadable or invalid JSON. Writes, send_code, ToolBaker, and skill edits are disabled until the configuration file is repaired or removed."
                }, Formatting.Indented);
            }

            if (ServerState.Config?.ReadOnlyOrDefault == true)
            {
                PromptRequestLogging.LogSkillMutation("delete", ok: false, sessionId, clientName);
                return JsonConvert.SerializeObject(new
                {
                    ok = false,
                    error = "READ_ONLY: revit_delete_skill is disabled when the server runs with --read-only."
                }, Formatting.Indented);
            }

            var result = UserSkillStore.Delete(name);
            PromptRequestLogging.LogSkillMutation("delete", result.Ok, sessionId, clientName);
            if (!result.Ok)
            {
                return JsonConvert.SerializeObject(new
                {
                    ok = false,
                    error = result.Error
                }, Formatting.Indented);
            }

            return JsonConvert.SerializeObject(new
            {
                ok = true,
                deleted = true,
                name = result.Skill.Name,
                skill = result.Skill.SkillUri
            }, Formatting.Indented);
        }
    }
}
