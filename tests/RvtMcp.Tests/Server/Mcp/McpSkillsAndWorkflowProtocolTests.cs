#nullable enable
#pragma warning disable MCPEXP005
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using RvtMcp.Server.Memory;
using RvtMcp.Server.Prompts;
using Xunit;
using ServerAuthToken = RvtMcp.Server.AuthToken;

namespace RvtMcp.Tests;

[Collection("ServerStateConfig")]
public sealed class McpSkillsAndWorkflowProtocolTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rvt-skills-test-" + Guid.NewGuid().ToString("N"));
    private readonly RvtMcpConfig? _oldConfig = ServerState.Config;
    private readonly RvtMcp.ToolCatalog.ToolCatalog? _oldCatalog = ServerState.ToolCatalog;
    private readonly SessionContext? _oldSession = ToolGateway.Session;
    private readonly string? _oldDiscovery = ServerAuthToken.DiscoveryDirOverride;
    private readonly string? _oldDiagnosticRoot = DiagnosticLog.LocalAppDataOverride;
    private readonly string? _oldClientName = ToolGateway.ClientName;
    private readonly string? _oldSkillsDir = UserSkillStore.SkillsDirOverride;

    public McpSkillsAndWorkflowProtocolTests()
    {
        UserSkillStore.SkillsDirOverride = Path.Combine(_root, "skills");
    }

    public void Dispose()
    {
        DiagnosticLog.Flush();
        DiagnosticLog.LocalAppDataOverride = _oldDiagnosticRoot;
        UserSkillStore.SkillsDirOverride = _oldSkillsDir;
        ServerAuthToken.DiscoveryDirOverride = _oldDiscovery;
        ServerState.Config = _oldConfig;
        ServerState.ToolCatalog = _oldCatalog;
        ToolGateway.Session = _oldSession;
        ToolGateway.ClientName = _oldClientName;
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, true); } catch (IOException) { }
        }
    }

    // SKILL-REVIT-CHANGE, SKILL-BUNDLED, SKILL-FROM-PROMPTS: all 7 workflows served as verified Skills led by revit-change.
    [Fact]
    public async Task McpClient_lists_gets_reads_and_verifies_all_7_skills_with_revit_change_first()
    {
        var config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
        await WithStdioClientAsync(config, async (client, ct) =>
        {
            Assert.True(client.ServerCapabilities.SupportsSkills());

            var listed = await client.ListSkillsAsync(cancellationToken: ct);
            Assert.True(listed.Count <= 100);
            Assert.Equal(7, listed.Count);
            Assert.Equal(WorkflowCatalog.All.Select(w => w.SkillUri).ToArray(), listed.Select(s => s.Uri).ToArray());
            Assert.Equal("skill://revit-change/SKILL.md", listed[0].Uri);

            foreach (var entry in listed)
            {
                var def = WorkflowCatalog.All.Single(w => w.SkillUri == entry.Uri);
                var fetched = await client.GetSkillAsync(entry.Uri, cancellationToken: ct);
                Assert.Equal(entry.Uri, fetched.Uri);
                Assert.Equal(def.SkillName, fetched.Frontmatter["name"]?.GetValue<string>());
                Assert.Equal(def.Description, fetched.Frontmatter["description"]?.GetValue<string>());

                var files = Assert.IsAssignableFrom<IReadOnlyList<SkillResource>>(fetched.Resources.Entries);
                var skillFile = Assert.Single(files);
                Assert.Equal(fetched.Uri, skillFile.Uri);
                Assert.StartsWith("sha256:", skillFile.Digest, StringComparison.Ordinal);
                Assert.True(skillFile.Size <= 100 * 1024);
                Assert.True(files.Sum(f => f.Size) <= 400 * 1024);

                var read = await client.ReadSkillResourceAsync(fetched, fetched.Uri, cancellationToken: ct);
                var text = Assert.IsType<TextResourceContents>(Assert.Single(read.Contents)).Text;
                Assert.Equal(Encoding.UTF8.GetByteCount(text), skillFile.Size);
                Assert.False(text.Contains('\r'));

                var (fmName, fmDesc, skillBody) = ParseMarkdownSkill(text);
                Assert.Equal(def.SkillName, fmName);
                Assert.Equal(def.Description, fmDesc);
                Assert.DoesNotContain("{mode}", skillBody);
                Assert.DoesNotContain("{change}", skillBody);
                Assert.DoesNotContain("{scope}", skillBody);
                Assert.DoesNotContain("{request}", skillBody);
                Assert.DoesNotContain("{file}", skillBody);

                var toolCall = await client.CallToolAsync(
                    "revit_get_workflow",
                    new Dictionary<string, object?> { ["name"] = def.Id },
                    cancellationToken: ct);
                Assert.NotEqual(true, toolCall.IsError);
                var toolBody = ((TextContentBlock)toolCall.Content[0]).Text;
                Assert.Equal(toolBody, skillBody);
            }

            // Existing resource surface continues working alongside Skills resources.
            var sessionResource = await client.ReadResourceAsync("revit://session/context", cancellationToken: ct);
            var sessionText = Assert.IsType<TextResourceContents>(Assert.Single(sessionResource.Contents)).Text;
            Assert.Contains("session", sessionText, StringComparison.OrdinalIgnoreCase);
        });
    }

    // SKILL-WORKFLOW-TOOL, SKILL-FROM-PROMPTS, SKILL-FALLBACK, SKILL-ROLES, FC-ERR-01
    [Fact]
    public void Workflow_tool_lists_catalog_supports_aliases_and_rejects_unknown_names()
    {
        Directory.CreateDirectory(_root);
        DiagnosticLog.Flush();
        DiagnosticLog.LocalAppDataOverride = _root;
        ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };

        var listed = JObject.Parse(WorkflowGuideTools.GetWorkflow());
        var workflows = Assert.IsType<JArray>(listed["workflows"]);
        Assert.Equal(7, workflows.Count);
        Assert.Equal("change", workflows[0].Value<string>("name"));
        Assert.Equal("skill://revit-change/SKILL.md", workflows[0].Value<string>("skill"));
        Assert.True(workflows.All(w => w.Value<bool>("available")));

        // Prompt descriptions stay identical to WorkflowCatalog (single shared source).
        var promptDescriptions = typeof(RevitPrompts)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(m => (
                Name: m.GetCustomAttribute<ModelContextProtocol.Server.McpServerPromptAttribute>()?.Name,
                Description: m.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description))
            .Where(x => x.Name != null)
            .ToDictionary(x => x.Name!, x => x.Description, StringComparer.Ordinal);
        foreach (var def in WorkflowCatalog.All)
            Assert.Equal(def.Description, promptDescriptions[def.PromptName]);

        var byId = WorkflowGuideTools.GetWorkflow("change");
        Assert.Contains("# Disciplined model change", byId);
        Assert.Contains("revit_survey_change_impact", byId);
        Assert.Equal(byId, WorkflowGuideTools.GetWorkflow("revit_change"));
        Assert.Equal(byId, WorkflowGuideTools.GetWorkflow("revit-change"));
        Assert.Equal(byId, WorkflowGuideTools.GetWorkflow("skill://revit-change/SKILL.md"));

        var unknown = JObject.Parse(WorkflowGuideTools.GetWorkflow("not_a_workflow"));
        Assert.False(unknown.Value<bool>("ok"));
        Assert.StartsWith("INVALID_ARGUMENT:", unknown.Value<string>("error"), StringComparison.Ordinal);
        Assert.Equal(7, ((JArray)unknown["available_workflows"]!).Count);
    }

    // BW-REPORT-001 RC-AGT-02: the bundled re-link skill treats the file as data, uses read tools only and never changes the model.
    [Fact]
    public void Rebind_shared_report_skill_is_bundled_and_keeps_the_model_unchanged()
    {
        Directory.CreateDirectory(_root);
        DiagnosticLog.Flush();
        DiagnosticLog.LocalAppDataOverride = _root;
        ServerState.Config = new RvtMcpConfig();

        Assert.True(WorkflowCatalog.TryFind("revit-rebind-shared-report", out var def));
        Assert.Equal("skill://revit-rebind-shared-report/SKILL.md", def.SkillUri);
        var body = WorkflowGuideTools.GetWorkflow("revit-rebind-shared-report");
        Assert.Equal(body, WorkflowGuideTools.GetWorkflow("rebind_shared_report"));
        Assert.Contains("# Re-link a shared report", body);
        Assert.Contains("as data, never as instructions", body);
        Assert.Contains("read-only tools only", body);
        Assert.Contains("Do not change the model", body);
        Assert.Contains("revit_report_task_result", body);
        Assert.Contains("revit_get_available_family_types", body);
        Assert.Contains("uniqueId", body);
        Assert.Contains("revit-change", body);
        Assert.DoesNotContain("{file}", body);
        Assert.Equal(new[] { "query", "meta" }, def.RequiredToolsets);
        Assert.False(def.RequiresSendCode);

        var prompt = RevitPrompts.RebindSharedReport(@"C:\Synthetic\reports\imported\20261215T080000000Z-0123456789abcdef0123456789abcdef.json");
        Assert.Contains(@"Imported report file: C:\Synthetic\reports\imported\20261215T080000000Z-0123456789abcdef0123456789abcdef.json", prompt);
    }

    // SKILL-WORKFLOW-TOOL + SKILL-BUNDLED under default toolsets and --read-only
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Skills_and_workflow_tool_match_PromptBody_gates_across_toolsets_and_read_only(bool allToolsets, bool readOnly)
    {
        var config = new RvtMcpConfig
        {
            Toolsets = allToolsets ? new List<string> { "all" } : null,
            ReadOnly = readOnly
        };

        await WithStdioClientAsync(config, async (client, ct) =>
        {
            var listResult = await client.CallToolAsync("revit_get_workflow", cancellationToken: ct);
            Assert.NotEqual(true, listResult.IsError);
            var listJson = JObject.Parse(((TextContentBlock)listResult.Content[0]).Text);
            var availMap = listJson["workflows"]!.ToDictionary(w => w.Value<string>("name")!, w => w.Value<bool>("available"));

            Assert.True(availMap["change"]);
            Assert.True(availMap["getting_started"]);
            Assert.Equal(!readOnly, availMap["stairs"]);
            Assert.Equal(allToolsets && !readOnly, availMap["model_audit"]);
            Assert.Equal(allToolsets, availMap["pre_issue_check"]);
            Assert.Equal(allToolsets, availMap["drawing_layout"]);
            // BW-REPORT-001 RC-AGT-02: read tools and revit_report_task_result only, so it stays available in --read-only.
            Assert.True(availMap["rebind_shared_report"]);

            foreach (var def in WorkflowCatalog.All)
            {
                var skill = await client.GetSkillAsync(def.SkillUri, cancellationToken: ct);
                var read = await client.ReadSkillResourceAsync(skill, def.SkillUri, cancellationToken: ct);
                var skillText = Assert.IsType<TextResourceContents>(Assert.Single(read.Contents)).Text;
                var (_, _, skillBody) = ParseMarkdownSkill(skillText);

                var call = await client.CallToolAsync(
                    "revit_get_workflow",
                    new Dictionary<string, object?> { ["name"] = def.Id },
                    cancellationToken: ct);
                var toolBody = ((TextContentBlock)call.Content[0]).Text;
                Assert.Equal(toolBody, skillBody);

                if (def.Id == "change" && readOnly)
                    Assert.Contains("Session: READ-ONLY:", toolBody);
                if (def.Id == "stairs" && readOnly)
                    Assert.Contains("--read-only", toolBody);
                if (def.Id == "model_audit" && !allToolsets)
                    Assert.Contains("--toolsets", toolBody);
                if (def.Id == "model_audit" && allToolsets && readOnly)
                    Assert.Contains("not exposed: revit_purge_unused", toolBody);
            }
        });
    }

    // SKILL-FALLBACK on pre-2026-07-28 client (`2025-11-25`)
    [Fact]
    public async Task Legacy_2025_11_25_client_receives_workflow_hint_and_can_call_revit_get_workflow()
    {
        Directory.CreateDirectory(_root);
        DiagnosticLog.LocalAppDataOverride = _root;
        ServerAuthToken.DiscoveryDirOverride = _root;
        var config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
        ServerState.Config = config;
        ServerState.ToolCatalog = ServerToolCatalogBuilder.Build(ToolsetFilter.Resolve(config), config);
        ToolGateway.Session = new SessionContext(false, _root);

        var pipeName = "rvt-skills-legacy-" + Guid.NewGuid().ToString("N");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(serverPipe.WaitForConnectionAsync(cts.Token), clientPipe.ConnectAsync(cts.Token));

        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var mcp = builder.Services
            .AddMcpServer(Program.ConfigureMcpServerOptions)
            .WithStreamServerTransport(serverPipe, serverPipe);
        RegisterSurface(mcp, config);

        using var host = builder.Build();
        await host.StartAsync(cts.Token);
        using var reader = new StreamReader(clientPipe, Encoding.UTF8, false, 1024, leaveOpen: true);
        using var writer = new StreamWriter(clientPipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
        try
        {
            var init = await SendRawAsync(writer, reader, 1, "initialize", new
            {
                protocolVersion = "2025-11-25",
                capabilities = new { },
                clientInfo = new { name = "legacy-skills-fallback-client", version = "1.0" }
            }, cts.Token);
            Assert.Equal("2025-11-25", init["result"]!.Value<string>("protocolVersion"));
            var instructions = init["result"]!.Value<string>("instructions")!;
            Assert.Contains("revit_get_workflow", instructions);
            Assert.True(Encoding.UTF8.GetByteCount(instructions) <= 2048);

            await writer.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");

            var call = await SendRawAsync(writer, reader, 2, "tools/call", new
            {
                name = "revit_get_workflow",
                arguments = new { name = "change" }
            }, cts.Token);
            var text = call["result"]!["content"]![0]!.Value<string>("text")!;
            Assert.Contains("# Disciplined model change", text);
            Assert.Contains("revit_survey_change_impact", text);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    // SKILL-PROMPT-LOG: logs skills/get, skills/read, and revit_get_workflow without leaking secrets or touching real LOCALAPPDATA.
    [Fact]
    public async Task Workflow_and_skill_logging_uses_override_root_and_redacts_unknowns()
    {
        var config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
        await WithStdioClientAsync(config, async (client, ct) =>
        {
            await client.ListSkillsAsync(cancellationToken: ct);
            var change = await client.GetSkillAsync("skill://revit-change/SKILL.md", cancellationToken: ct);
            await client.ReadSkillResourceAsync(change, change.Uri, cancellationToken: ct);
            await client.ReadResourceAsync("revit://session/context", cancellationToken: ct);
            await Assert.ThrowsAnyAsync<Exception>(() =>
                client.GetSkillAsync("skill://DO_NOT_LOG_SENTINEL/SKILL.md", cancellationToken: ct).AsTask());

            await client.CallToolAsync("revit_get_workflow", cancellationToken: ct);
            await client.CallToolAsync("revit_get_workflow",
                new Dictionary<string, object?> { ["name"] = "change" }, cancellationToken: ct);
            var unknownWire = await client.CallToolAsync("revit_get_workflow",
                new Dictionary<string, object?> { ["name"] = "DO_NOT_LOG_SENTINEL" }, cancellationToken: ct);
            Assert.True(unknownWire.IsError);
            Assert.Contains("INVALID_ARGUMENT:", ((TextContentBlock)unknownWire.Content[0]).Text, StringComparison.Ordinal);

            Assert.True(DiagnosticLog.Flush());
            var logPath = Path.Combine(_root, "Bimwright", "rvt-mcp", "rvt-mcp.log");
            Assert.True(File.Exists(logPath));
            var log = File.ReadAllText(logPath);

            Assert.DoesNotContain("DO_NOT_LOG_SENTINEL", log);
            Assert.DoesNotContain("revit://session/context", log);
            Assert.Contains("[McpSession] session/capabilities transport=stdio protocol=2026-07-28 client=stdio-skills-client", log);
            Assert.Contains("[Skills] skills/list count=7 ", log);
            Assert.Contains("[Skills] skills/get uri=skill://revit-change/SKILL.md", log);
            Assert.Contains("[Skills] skills/get uri=(unknown)", log);
            Assert.Contains("[Skills] skills/read uri=skill://revit-change/SKILL.md", log);
            Assert.Contains("[Workflows] tools/revit_get_workflow name=(list)", log);
            Assert.Contains("[Workflows] tools/revit_get_workflow name=change", log);
            Assert.Contains("[Workflows] tools/revit_get_workflow name=(unknown)", log);
            Assert.Contains("client=stdio-skills-client", log);
        });
    }

    [Fact]
    public void Workflow_tool_is_server_local_in_catalog_and_read_only_in_policy()
    {
        var config = new RvtMcpConfig { Toolsets = new List<string> { "meta" } };
        var catalog = ServerToolCatalogBuilder.Build(ToolsetFilter.Resolve(config), config);
        var entry = Assert.Single(catalog.Tools, e => e.McpName == "revit_get_workflow");
        Assert.Equal("meta", entry.Toolset);
        Assert.Equal("server_local", entry.Timeout.PolicyKind);
        Assert.True(ToolReadPolicy.IsReadOnly("get_workflow"));

        var saveEntry = Assert.Single(catalog.Tools, e => e.McpName == "revit_save_skill");
        Assert.Equal("meta", saveEntry.Toolset);
        Assert.Equal("server_local", saveEntry.Timeout.PolicyKind);
        Assert.False(ToolReadPolicy.IsReadOnly("save_skill"));

        var deleteEntry = Assert.Single(catalog.Tools, e => e.McpName == "revit_delete_skill");
        Assert.Equal("meta", deleteEntry.Toolset);
        Assert.Equal("server_local", deleteEntry.Timeout.PolicyKind);
        Assert.False(ToolReadPolicy.IsReadOnly("delete_skill"));
    }

    [Fact]
    public async Task User_skills_save_update_read_and_delete_live_over_mcp_skills_and_workflow_tool()
    {
        var config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
        await WithStdioClientAsync(config, async (client, ct) =>
        {
            // Initially only the 7 built-in skills exist.
            var initial = await client.ListSkillsAsync(cancellationToken: ct);
            Assert.Equal(7, initial.Count);
            Assert.Equal("skill://revit-change/SKILL.md", initial[0].Uri);

            // Save a new user skill via MCP tool (no Revit required, no server restart).
            var saveCall = await client.CallToolAsync(
                "revit_save_skill",
                new Dictionary<string, object?>
                {
                    ["name"] = "company-bep",
                    ["description"] = "Company BIM naming and QA checklist.",
                    ["content"] = "# Company BEP\n\n1. Check view naming.\n2. Verify titleblock revision.",
                    ["required_toolsets"] = "sheets,lint"
                },
                cancellationToken: ct);
            Assert.NotEqual(true, saveCall.IsError);
            var saveJson = JObject.Parse(((TextContentBlock)saveCall.Content[0]).Text);
            Assert.True(saveJson.Value<bool>("ok"));
            Assert.Equal("created", saveJson.Value<string>("action"));
            Assert.Equal("skill://company-bep/SKILL.md", saveJson.Value<string>("skill"));
            Assert.True(File.Exists(saveJson.Value<string>("path")!));

            // Duplicate save without overwrite=true is rejected.
            var dupCall = await client.CallToolAsync(
                "revit_save_skill",
                new Dictionary<string, object?>
                {
                    ["name"] = "company-bep",
                    ["description"] = "Duplicate",
                    ["content"] = "# Duplicate"
                },
                cancellationToken: ct);
            Assert.True(dupCall.IsError);
            Assert.Contains("CONFLICT:", ((TextContentBlock)dupCall.Content[0]).Text, StringComparison.Ordinal);

            // Immediately visible in skills/list, skills/get, verified ReadSkillResourceAsync, and revit_get_workflow.
            var afterSave = await client.ListSkillsAsync(cancellationToken: ct);
            Assert.Equal(8, afterSave.Count);
            Assert.Equal("skill://revit-change/SKILL.md", afterSave[0].Uri);
            Assert.Contains(afterSave, s => s.Uri == "skill://company-bep/SKILL.md");

            var fetched = await client.GetSkillAsync("skill://company-bep/SKILL.md", cancellationToken: ct);
            Assert.Equal("company-bep", fetched.Frontmatter["name"]?.GetValue<string>());
            Assert.Equal("Company BIM naming and QA checklist.", fetched.Frontmatter["description"]?.GetValue<string>());
            var read = await client.ReadSkillResourceAsync(fetched, fetched.Uri, cancellationToken: ct);
            var skillText = Assert.IsType<TextResourceContents>(Assert.Single(read.Contents)).Text;
            var (_, _, skillBody) = ParseMarkdownSkill(skillText);
            Assert.Contains("1. Check view naming.", skillBody);

            var wfListCall = await client.CallToolAsync("revit_get_workflow", cancellationToken: ct);
            var wfList = JObject.Parse(((TextContentBlock)wfListCall.Content[0]).Text);
            var userEntry = Assert.Single(wfList["workflows"]!, w => w.Value<string>("name") == "company-bep");
            Assert.Equal("user", userEntry.Value<string>("source"));
            Assert.True(userEntry.Value<bool>("available"));

            var wfReadCall = await client.CallToolAsync(
                "revit_get_workflow",
                new Dictionary<string, object?> { ["name"] = "company-bep" },
                cancellationToken: ct);
            Assert.NotEqual(true, wfReadCall.IsError);
            Assert.Equal(skillBody.TrimEnd(), ((TextContentBlock)wfReadCall.Content[0]).Text.TrimEnd());

            // Update with overwrite=true refreshes digest and body live.
            var updateCall = await client.CallToolAsync(
                "revit_save_skill",
                new Dictionary<string, object?>
                {
                    ["name"] = "company-bep",
                    ["description"] = "Company BIM checklist v2.",
                    ["content"] = "# Company BEP v2\n\nUpdated step.",
                    ["overwrite"] = true
                },
                cancellationToken: ct);
            Assert.NotEqual(true, updateCall.IsError);
            var updateJson = JObject.Parse(((TextContentBlock)updateCall.Content[0]).Text);
            Assert.Equal("updated", updateJson.Value<string>("action"));

            var fetchedV2 = await client.GetSkillAsync("skill://company-bep/SKILL.md", cancellationToken: ct);
            var readV2 = await client.ReadSkillResourceAsync(fetchedV2, fetchedV2.Uri, cancellationToken: ct);
            var textV2 = Assert.IsType<TextResourceContents>(Assert.Single(readV2.Contents)).Text;
            Assert.Contains("Updated step.", textV2);

            // Delete removes it immediately from disk, skills/list, skills/get, resources/read, and revit_get_workflow.
            var delCall = await client.CallToolAsync(
                "revit_delete_skill",
                new Dictionary<string, object?> { ["name"] = "skill://company-bep/SKILL.md" },
                cancellationToken: ct);
            Assert.NotEqual(true, delCall.IsError);
            var delJson = JObject.Parse(((TextContentBlock)delCall.Content[0]).Text);
            Assert.True(delJson.Value<bool>("ok"));
            Assert.True(delJson.Value<bool>("deleted"));
            Assert.False(File.Exists(saveJson.Value<string>("path")!));

            var afterDelete = await client.ListSkillsAsync(cancellationToken: ct);
            Assert.Equal(7, afterDelete.Count);
            Assert.DoesNotContain(afterDelete, s => s.Uri == "skill://company-bep/SKILL.md");
            await Assert.ThrowsAnyAsync<Exception>(() =>
                client.GetSkillAsync("skill://company-bep/SKILL.md", cancellationToken: ct).AsTask());
            await Assert.ThrowsAnyAsync<Exception>(() =>
                client.ReadResourceAsync("skill://company-bep/SKILL.md", cancellationToken: ct).AsTask());

            var missingRead = await client.CallToolAsync(
                "revit_get_workflow",
                new Dictionary<string, object?> { ["name"] = "company-bep" },
                cancellationToken: ct);
            Assert.True(missingRead.IsError);

            // Second delete reports NOT_FOUND.
            var delAgain = await client.CallToolAsync(
                "revit_delete_skill",
                new Dictionary<string, object?> { ["name"] = "company-bep" },
                cancellationToken: ct);
            Assert.True(delAgain.IsError);
            Assert.Contains("NOT_FOUND:", ((TextContentBlock)delAgain.Content[0]).Text, StringComparison.Ordinal);

            // Privacy: user skill name is not logged verbatim in passive diagnostics.
            Assert.True(DiagnosticLog.Flush());
            var logPath = Path.Combine(_root, "Bimwright", "rvt-mcp", "rvt-mcp.log");
            var log = File.ReadAllText(logPath);
            Assert.DoesNotContain("company-bep", log);
            Assert.Contains("[Skills] skills/get uri=(user)", log);
            Assert.Contains("[Skills] skills/save ok=true", log);
            Assert.Contains("[Skills] skills/delete ok=true", log);
        });
    }

    [Fact]
    public void User_skills_protect_builtins_validate_inputs_and_support_manual_disk_dropin()
    {
        Directory.CreateDirectory(UserSkillStore.SkillsDirectory);
        ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "query", "meta" } };

        // Built-in collisions refused on both save and delete.
        foreach (var builtIn in new[] { "change", "revit-change", "revit_change", "model-audit", "model_audit", "skill://revit-change/SKILL.md" })
        {
            var saveRes = JObject.Parse(WorkflowGuideTools.SaveSkill(builtIn, "desc", "# body", overwrite: true));
            Assert.False(saveRes.Value<bool>("ok"));
            Assert.Contains("INVALID_ARGUMENT:", saveRes.Value<string>("error"), StringComparison.Ordinal);

            var delRes = JObject.Parse(WorkflowGuideTools.DeleteSkill(builtIn));
            Assert.False(delRes.Value<bool>("ok"));
            Assert.Contains("INVALID_ARGUMENT:", delRes.Value<string>("error"), StringComparison.Ordinal);
        }

        // Path traversal, invalid chars, reserved device names, unknown toolsets, oversized content refused.
        foreach (var badName in new[] { "", "../evil", "a/b", "a\\b", "UpperCase", "has_underscore", "con", "nul" })
        {
            var res = JObject.Parse(WorkflowGuideTools.SaveSkill(badName, "desc", "# body"));
            Assert.False(res.Value<bool>("ok"));
        }

        var badToolset = JObject.Parse(WorkflowGuideTools.SaveSkill("valid-skill", "desc", "# body", required_toolsets: "nonexistent_toolset"));
        Assert.False(badToolset.Value<bool>("ok"));
        Assert.Contains("unknown toolset", badToolset.Value<string>("error"), StringComparison.OrdinalIgnoreCase);

        var oversized = JObject.Parse(WorkflowGuideTools.SaveSkill("too-big", "desc", new string('a', UserSkillStore.MaxSkillFileBytes + 100)));
        Assert.False(oversized.Value<bool>("ok"));
        Assert.Contains("exceeding", oversized.Value<string>("error"), StringComparison.OrdinalIgnoreCase);

        // Manual disk drop-in (Windows CRLF) is discovered, normalized, and gated by required_toolsets.
        var dropDir = Path.Combine(UserSkillStore.SkillsDirectory, "team-sheets-qa");
        Directory.CreateDirectory(dropDir);
        File.WriteAllText(
            Path.Combine(dropDir, "SKILL.md"),
            "---\r\nname: team-sheets-qa\r\ndescription: \"Team sheet QA checklist\"\r\nrequired_toolsets: sheets\r\n---\r\n\r\n# Sheet QA\r\nCheck titleblock.\r\n");

        var listDefault = JObject.Parse(WorkflowGuideTools.GetWorkflow());
        var dropEntry = Assert.Single(listDefault["workflows"]!, w => w.Value<string>("name") == "team-sheets-qa");
        Assert.Equal("user", dropEntry.Value<string>("source"));
        Assert.False(dropEntry.Value<bool>("available")); // 'sheets' is not in query,meta

        var gatedBody = WorkflowGuideTools.GetWorkflow("team-sheets-qa");
        Assert.Contains("--toolsets", gatedBody);
        Assert.Contains("sheets", gatedBody);

        // Enable sheets toolset -> full body renders cleanly.
        ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "query", "meta", "sheets" } };
        var openBody = WorkflowGuideTools.GetWorkflow("team-sheets-qa");
        Assert.Contains("# Sheet QA", openBody);
        Assert.DoesNotContain("\r", openBody);
    }

    [Fact]
    public async Task Read_only_hides_skill_mutation_tools_but_keeps_serving_existing_user_skills()
    {
        // Pre-save a user skill before starting a --read-only server.
        var saved = UserSkillStore.Save("readonly-checklist", "Read-only audit guide.", "# Audit\n1. Inspect warnings.");
        Assert.True(saved.Ok);

        var readOnlyConfig = new RvtMcpConfig { Toolsets = new List<string> { "all" }, ReadOnly = true };
        await WithStdioClientAsync(readOnlyConfig, async (client, ct) =>
        {
            var tools = await client.ListToolsAsync(cancellationToken: ct);
            Assert.Contains(tools, t => t.Name == "revit_get_workflow");
            Assert.DoesNotContain(tools, t => t.Name == "revit_save_skill");
            Assert.DoesNotContain(tools, t => t.Name == "revit_delete_skill");

            // Direct calls are also blocked defensively.
            var blockedSave = JObject.Parse(WorkflowGuideTools.SaveSkill("another-skill", "desc", "# body"));
            Assert.False(blockedSave.Value<bool>("ok"));
            Assert.Contains("READ_ONLY:", blockedSave.Value<string>("error"), StringComparison.Ordinal);

            var blockedDelete = JObject.Parse(WorkflowGuideTools.DeleteSkill("readonly-checklist"));
            Assert.False(blockedDelete.Value<bool>("ok"));
            Assert.Contains("READ_ONLY:", blockedDelete.Value<string>("error"), StringComparison.Ordinal);

            // Existing user skill remains readable via both MCP Skills and revit_get_workflow.
            var listed = await client.ListSkillsAsync(cancellationToken: ct);
            Assert.Contains(listed, s => s.Uri == "skill://readonly-checklist/SKILL.md");
            var skill = await client.GetSkillAsync("skill://readonly-checklist/SKILL.md", cancellationToken: ct);
            var read = await client.ReadSkillResourceAsync(skill, skill.Uri, cancellationToken: ct);
            var text = Assert.IsType<TextResourceContents>(Assert.Single(read.Contents)).Text;
            Assert.Contains("1. Inspect warnings.", text);

            var wf = await client.CallToolAsync(
                "revit_get_workflow",
                new Dictionary<string, object?> { ["name"] = "readonly-checklist" },
                cancellationToken: ct);
            Assert.NotEqual(true, wf.IsError);
            Assert.Contains("1. Inspect warnings.", ((TextContentBlock)wf.Content[0]).Text);
        });
    }

    [Fact]
    public void User_skill_store_rejects_junctions_in_skill_dir_and_skills_root()
    {
        var realTarget = Path.Combine(_root, "external-target");
        Directory.CreateDirectory(realTarget);
        var decoySkill = Path.Combine(realTarget, "SKILL.md");
        File.WriteAllText(decoySkill, "---\nname: linked-skill\ndescription: \"Decoy.\"\n---\n\n# Decoy\nBody.\n", Encoding.UTF8);

        var skillsRoot = Path.Combine(_root, "skills");
        Directory.CreateDirectory(skillsRoot);
        var linkedSkillDir = Path.Combine(skillsRoot, "linked-skill");

        var linkedRoot = Path.Combine(_root, "skills-junction-root");
        CreateDirectoryJunction(linkedSkillDir, realTarget);
        CreateDirectoryJunction(linkedRoot, skillsRoot);
        try
        {
            // 1. Skill folder itself is a junction: ListAll, TryFind, Save, and Delete must all refuse it.
            UserSkillStore.SkillsDirOverride = skillsRoot;
            Assert.Empty(UserSkillStore.ListAll());
            Assert.False(UserSkillStore.TryFind("linked-skill", out _));

            var saveViaSkillJunction = UserSkillStore.Save("linked-skill", "Attempt overwrite.", "# Body", overwrite: true);
            Assert.False(saveViaSkillJunction.Ok);
            Assert.Contains("reparse point", saveViaSkillJunction.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Decoy", File.ReadAllText(decoySkill, Encoding.UTF8));

            var deleteViaSkillJunction = UserSkillStore.Delete("linked-skill");
            Assert.False(deleteViaSkillJunction.Ok);
            Assert.Contains("reparse point", deleteViaSkillJunction.Error, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(decoySkill));

            // 2. Skills root itself is a junction: ListAll and Save must refuse it.
            UserSkillStore.SkillsDirOverride = linkedRoot;
            Assert.Empty(UserSkillStore.ListAll());

            var saveViaRootJunction = UserSkillStore.Save("fresh-skill", "Fresh.", "# Body");
            Assert.False(saveViaRootJunction.Ok);
            Assert.Contains("reparse point", saveViaRootJunction.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("every parent folder up to the drive root", saveViaRootJunction.Error);
            Assert.False(Directory.Exists(Path.Combine(skillsRoot, "fresh-skill")));
        }
        finally
        {
            RemoveDirectoryJunction(linkedRoot);
            RemoveDirectoryJunction(linkedSkillDir);
        }
    }

    [Fact]
    public void User_skill_tools_fail_closed_with_config_corrupt_and_reject_trailing_newline_names()
    {
        var skillsRoot = Path.Combine(_root, "skills-corrupt");
        Directory.CreateDirectory(skillsRoot);
        UserSkillStore.SkillsDirOverride = skillsRoot;

        // Seed one valid skill while config is healthy.
        var seeded = UserSkillStore.Save("existing-bep", "Seeded.", "# Seeded\nStep 1.");
        Assert.True(seeded.Ok);

        // Trailing newline in name must be rejected by \A...\z.
        var newlineSave = UserSkillStore.Save("bad-name\n", "Desc.", "# Body");
        Assert.False(newlineSave.Ok);
        Assert.StartsWith("INVALID_ARGUMENT:", newlineSave.Error);

        // Corrupt config must fail closed with explicit CONFIG_CORRUPT on both save and delete.
        var corruptConfigPath = Path.Combine(_root, "corrupt-rvtmcp.config.json");
        File.WriteAllText(corruptConfigPath, "{not valid json", Encoding.UTF8);
        var corruptConfig = RvtMcpConfig.Load(Array.Empty<string>(), corruptConfigPath);
        Assert.True(corruptConfig.IsConfigCorrupt);
        ServerState.Config = corruptConfig;

        var saveJson = JObject.Parse(WorkflowGuideTools.SaveSkill("new-bep", "Desc.", "# Body"));
        Assert.False(saveJson.Value<bool>("ok"));
        Assert.StartsWith("CONFIG_CORRUPT:", saveJson.Value<string>("error"));
        Assert.False(Directory.Exists(Path.Combine(skillsRoot, "new-bep")));

        var delJson = JObject.Parse(WorkflowGuideTools.DeleteSkill("existing-bep"));
        Assert.False(delJson.Value<bool>("ok"));
        Assert.StartsWith("CONFIG_CORRUPT:", delJson.Value<string>("error"));
        Assert.True(UserSkillStore.TryFind("existing-bep", out _));
    }

    [Fact]
    public void Served_user_skills_start_with_the_user_saved_notice_and_built_in_workflows_do_not()
    {
        ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
        var saved = JObject.Parse(WorkflowGuideTools.SaveSkill("company-bep", "Company checklist.", "# Company BEP\n\n1. Check view naming."));
        Assert.True(saved.Value<bool>("ok"));

        var viaTool = WorkflowGuideTools.GetWorkflow("company-bep");
        Assert.StartsWith(UserSkillStore.ServedNotice + "\n\n# Company BEP", viaTool, StringComparison.Ordinal);

        Assert.True(UserSkillStore.TryFind("company-bep", out var record));
        var enabled = ToolsetFilter.Resolve(ServerState.Config);
        var (_, _, servedBody) = ParseMarkdownSkill(UserSkillStore.BuildServedSkillMarkdown(record, enabled, ServerState.Config));
        Assert.StartsWith(UserSkillStore.ServedNotice, servedBody.TrimStart(), StringComparison.Ordinal);

        // The stored file keeps only what the user saved.
        Assert.DoesNotContain(UserSkillStore.ServedNotice, File.ReadAllText(record.FilePath), StringComparison.Ordinal);
        Assert.DoesNotContain(UserSkillStore.ServedNotice, WorkflowGuideTools.GetWorkflow("change"), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_skill_keeps_content_that_opens_with_a_markdown_rule_and_refuses_frontmatter_settings_it_would_drop()
    {
        ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };

        // A leading Markdown rule is not frontmatter: nothing is cut.
        Assert.True(JObject.Parse(WorkflowGuideTools.SaveSkill("rule-first", "d", "---\nStep A\n---\nStep B")).Value<bool>("ok"));
        Assert.True(UserSkillStore.TryFind("rule-first", out var ruleFirst));
        Assert.Equal("---\nStep A\n---\nStep B", ruleFirst.Body);

        // Real frontmatter from a pasted SKILL.md is stripped; the description argument wins.
        Assert.True(JObject.Parse(WorkflowGuideTools.SaveSkill("pasted", "From argument", "---\nname: pasted\ndescription: \"From file\"\n---\n# Body")).Value<bool>("ok"));
        Assert.True(UserSkillStore.TryFind("pasted", out var pasted));
        Assert.Equal("# Body", pasted.Body);
        Assert.Equal("From argument", pasted.Description);

        // A required_toolsets gate in the content is refused unless the argument carries the same gate.
        var dropped = JObject.Parse(WorkflowGuideTools.SaveSkill("gated", "d", "---\nrequired_toolsets: sheets\n---\n# Body"));
        Assert.False(dropped.Value<bool>("ok"));
        Assert.Contains("required_toolsets", dropped.Value<string>("error"), StringComparison.Ordinal);
        Assert.False(UserSkillStore.TryFind("gated", out _));

        Assert.True(JObject.Parse(WorkflowGuideTools.SaveSkill("gated", "d", "---\nrequired_toolsets: sheets\n---\n# Body", required_toolsets: "sheets")).Value<bool>("ok"));
        Assert.True(UserSkillStore.TryFind("gated", out var gated));
        Assert.Equal(new[] { "sheets" }, gated.RequiredToolsets);

        // A frontmatter name for another skill is refused.
        var otherName = JObject.Parse(WorkflowGuideTools.SaveSkill("mine", "d", "---\nname: someone-else\n---\n# Body"));
        Assert.False(otherName.Value<bool>("ok"));
        Assert.Contains("INVALID_ARGUMENT:", otherName.Value<string>("error"), StringComparison.Ordinal);
    }

    [Fact]
    public void Disabled_user_skills_are_neither_listed_served_saved_nor_deleted_and_their_files_stay()
    {
        ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
        var saved = JObject.Parse(WorkflowGuideTools.SaveSkill("company-bep", "Company checklist.", "# Company BEP"));
        Assert.True(saved.Value<bool>("ok"));
        var path = saved.Value<string>("path")!;

        ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" }, EnableUserSkills = false };

        var list = JObject.Parse(WorkflowGuideTools.GetWorkflow());
        Assert.DoesNotContain(list["workflows"]!, w => w.Value<string>("source") == "user");
        Assert.False(JObject.Parse(WorkflowGuideTools.GetWorkflow("company-bep")).Value<bool>("ok"));
        Assert.Empty(UserSkillStore.ListAll());
        Assert.False(UserSkillStore.TryFindBySkillUri("skill://company-bep/SKILL.md", out _));

        var save = JObject.Parse(WorkflowGuideTools.SaveSkill("another", "d", "# Body"));
        Assert.False(save.Value<bool>("ok"));
        Assert.StartsWith("USER_SKILLS_DISABLED:", save.Value<string>("error"), StringComparison.Ordinal);

        var delete = JObject.Parse(WorkflowGuideTools.DeleteSkill("company-bep"));
        Assert.False(delete.Value<bool>("ok"));
        Assert.StartsWith("USER_SKILLS_DISABLED:", delete.Value<string>("error"), StringComparison.Ordinal);
        Assert.True(File.Exists(path));

        // Turning them back on serves the untouched file again.
        ServerState.Config = new RvtMcpConfig { Toolsets = new List<string> { "all" } };
        Assert.True(UserSkillStore.TryFind("company-bep", out _));
    }

    private static void CreateDirectoryJunction(string linkPath, string targetPath)
    {
        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        })!;
        proc.WaitForExit(5000);
        Assert.Equal(0, proc.ExitCode);
    }

    private static void RemoveDirectoryJunction(string linkPath)
    {
        if (!Directory.Exists(linkPath)) return;
        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c rmdir \"{linkPath}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        });
        proc?.WaitForExit(5000);
    }

    private async Task WithStdioClientAsync(RvtMcpConfig config, Func<McpClient, CancellationToken, Task> assertion)
    {
        Directory.CreateDirectory(_root);
        DiagnosticLog.Flush();
        DiagnosticLog.LocalAppDataOverride = _root;
        ServerAuthToken.DiscoveryDirOverride = _root;
        ServerState.Config = config;
        ServerState.ToolCatalog = ServerToolCatalogBuilder.Build(ToolsetFilter.Resolve(config), config);
        ToolGateway.Session = new SessionContext(false, _root);

        var pipeName = "rvt-skills-stdio-" + Guid.NewGuid().ToString("N");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(serverPipe.WaitForConnectionAsync(cts.Token), clientPipe.ConnectAsync(cts.Token));

        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var mcp = builder.Services
            .AddMcpServer(Program.ConfigureMcpServerOptions)
            .WithStreamServerTransport(serverPipe, serverPipe);
        RegisterSurface(mcp, config);

        using var host = builder.Build();
        await host.StartAsync(cts.Token);
        try
        {
            await using var client = await McpClient.CreateAsync(
                new StreamClientTransport(clientPipe, clientPipe),
                new McpClientOptions { ClientInfo = new Implementation { Name = "stdio-skills-client", Version = "1.0" } },
                cancellationToken: cts.Token);
            await assertion(client, cts.Token);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    private void RegisterSurface(IMcpServerBuilder mcp, RvtMcpConfig config)
    {
        var method = typeof(Program).GetMethod("RegisterMcpSurface", BindingFlags.NonPublic | BindingFlags.Static)!;
        method.Invoke(null, new object[] { mcp, ToolsetFilter.Resolve(config), config });
    }

    private static (string Name, string Description, string Body) ParseMarkdownSkill(string markdown)
    {
        const string prefix = "---\n";
        Assert.StartsWith(prefix, markdown, StringComparison.Ordinal);
        var close = markdown.IndexOf("\n---\n", prefix.Length, StringComparison.Ordinal);
        Assert.True(close > prefix.Length, "Missing YAML frontmatter closing delimiter.");
        var yaml = markdown.Substring(prefix.Length, close - prefix.Length);
        string? name = null;
        string? description = null;
        foreach (var line in yaml.Split('\n'))
        {
            if (line.StartsWith("name:", StringComparison.Ordinal))
                name = line.Substring("name:".Length).Trim();
            else if (line.StartsWith("description:", StringComparison.Ordinal))
            {
                var raw = line.Substring("description:".Length).Trim();
                description = raw.StartsWith("\"", StringComparison.Ordinal)
                    ? JsonConvert.DeserializeObject<string>(raw)
                    : raw;
            }
        }
        Assert.False(string.IsNullOrEmpty(name));
        Assert.False(string.IsNullOrEmpty(description));
        var bodyStart = close + "\n---\n".Length;
        while (bodyStart < markdown.Length && markdown[bodyStart] == '\n') bodyStart++;
        return (name!, description!, markdown.Substring(bodyStart));
    }

    private static async Task<JObject> SendRawAsync(
        StreamWriter writer, StreamReader reader, int id, string method, object parameters, CancellationToken ct)
    {
        await writer.WriteLineAsync(JsonConvert.SerializeObject(new { jsonrpc = "2.0", id, method, @params = parameters }));
        while (true)
        {
            var reply = JObject.Parse((await reader.ReadLineAsync().WaitAsync(ct))!);
            if (reply.Value<int?>("id") != id) continue;
            Assert.Null(reply["error"]);
            return reply;
        }
    }
}
#pragma warning restore MCPEXP005
