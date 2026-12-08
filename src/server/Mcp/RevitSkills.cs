using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RvtMcp.Plugin;
using RvtMcp.Server.Prompts;

namespace RvtMcp.Server
{
#pragma warning disable MCPEXP005
    internal static class RevitSkills
    {
        internal static McpServerSkillPackage[] CreatePackages(HashSet<string> enabled, RvtMcpConfig config)
        {
            return WorkflowCatalog.All
                .Select(def => McpServerSkillPackage.Create(
                    new[]
                    {
                        McpServerSkillFile.FromText(
                            SkillsProtocol.SkillFileName,
                            WorkflowCatalog.BuildSkillMarkdown(def, enabled, config))
                    },
                    new McpServerSkillPackageCreateOptions
                    {
                        Uri = def.SkillUri
                    }))
                .ToArray();
        }

        internal static IMcpServerBuilder Register(IMcpServerBuilder mcp, HashSet<string> enabled, RvtMcpConfig config,
            McpSessionObserver sessionObserver = null)
        {
            mcp.WithSkillPackages(CreatePackages(enabled, config));
            mcp.WithSkills(options =>
            {
                options.ListSkillsHandler = (request, ct) =>
                {
                    var userSkills = new List<Skill>();
                    foreach (var record in UserSkillStore.ListAll())
                    {
                        try
                        {
                            userSkills.Add(UserSkillStore.BuildPackage(record, enabled, config).Skill.ProtocolSkill);
                        }
                        catch (Exception ex)
                        {
                            DiagnosticLog.Write("Skills", $"user_skill_package_skipped name={record.Name} reason={ex.GetType().Name}");
                        }
                    }
                    return ValueTask.FromResult(new ListSkillsResult { Skills = userSkills });
                };

                options.GetSkillHandler = (request, ct) =>
                {
                    var uri = request.Params?.Uri;
                    if (UserSkillStore.TryFindBySkillUri(uri, out var record))
                    {
                        var pkg = UserSkillStore.BuildPackage(record, enabled, config);
                        return ValueTask.FromResult(new GetSkillResult { Skill = pkg.Skill.ProtocolSkill });
                    }
                    throw new McpProtocolException($"Skill not found: {uri}", McpErrorCode.ResourceNotFound);
                };

                options.ListSkillsFilters.Add(next => async (request, ct) =>
                {
                    sessionObserver?.Observe(request.Server, request.JsonRpcRequest);
                    var count = -1;
                    try
                    {
                        var result = await next(request, ct);
                        if (result?.Skills is { Count: > 1 })
                        {
                            // Keep built-in skills first (led by skill://revit-change/SKILL.md),
                            // followed by live user skills in deterministic order.
                            var builtInOrder = WorkflowCatalog.All
                                .Select((w, i) => (w.SkillUri, Index: i))
                                .ToDictionary(x => x.SkillUri, x => x.Index, StringComparer.OrdinalIgnoreCase);
                            var ordered = result.Skills
                                .OrderBy(s => builtInOrder.TryGetValue(s.Uri, out var idx) ? 0 : 1)
                                .ThenBy(s => builtInOrder.TryGetValue(s.Uri, out var idx) ? idx : int.MaxValue)
                                .ThenBy(s => s.Uri, StringComparer.OrdinalIgnoreCase)
                                .ToList();
                            result.Skills.Clear();
                            foreach (var skill in ordered)
                                result.Skills.Add(skill);
                        }
                        count = result?.Skills?.Count ?? 0;
                        return result;
                    }
                    finally
                    {
                        PromptRequestLogging.LogSkillList(count, request.Server?.SessionId ?? "stdio", request.Server?.ClientInfo?.Name);
                    }
                });
                options.GetSkillFilters.Add(next => async (request, ct) =>
                {
                    sessionObserver?.Observe(request.Server, request.JsonRpcRequest);
                    PromptRequestLogging.LogSkillGet(request.Params?.Uri, request.Server?.SessionId ?? "stdio", request.Server?.ClientInfo?.Name);
                    return await next(request, ct);
                });
            });
            mcp.WithRequestFilters(filters =>
            {
                filters.AddReadResourceFilter(next => async (request, ct) =>
                {
                    sessionObserver?.Observe(request.Server, request.JsonRpcRequest);
                    var uri = request.Params?.Uri;
                    PromptRequestLogging.LogSkillRead(uri, request.Server?.SessionId ?? "stdio", request.Server?.ClientInfo?.Name);
                    if (UserSkillStore.TryFindBySkillUri(uri, out var record))
                    {
                        var markdown = UserSkillStore.BuildServedSkillMarkdown(record, enabled, config);
                        return new ReadResourceResult
                        {
                            Contents = new List<ResourceContents>
                            {
                                new TextResourceContents
                                {
                                    Uri = record.SkillUri,
                                    MimeType = "text/markdown",
                                    Text = markdown
                                }
                            }
                        };
                    }
                    return await next(request, ct);
                });
            });
            return mcp;
        }
    }
#pragma warning restore MCPEXP005
}
