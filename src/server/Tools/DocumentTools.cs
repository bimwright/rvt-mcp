using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Server
{
    [McpServerToolType, Toolset("documents")]
    public class DocumentTools
    {
        [McpServerTool(Name = "revit_save_sync", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description(
            "Save the confirmed active project or family, save it to a new file, or synchronize a workshared local copy with its central model. Follow the revit_get_document_state policy. " +
            "action=save (default) overwrites the working file and Revit keeps a backup; on a workshared local copy it saves only the local file. Older formats require explicit user approval and allow_format_upgrade=true. " +
            "action=save_as writes a new local file the user named (.rvt project, .rfa family), never overwrites one, and the document continues as the new file. " +
            "action=sync saves the local copy, sends its changes to central for the whole team and relinquishes ownership; it cannot be undone, so ask the user first. The user must also allow each sync once — " +
            "directly in the MCP client when it supports elicitation, or in Revit (History > Issues): " +
            "if no client prompt is available or it is dismissed, the call returns REVIT_OPERATION_REQUIRES_USER; within 5 minutes after the user allows it in Revit, repeat exactly the same call. If someone else synchronized in between, it must be allowed again. " +
            "A central model opened directly is always refused. A timeout may leave the operation running; inspect its status before retrying. " +
            "Examples: revit_save_sync(); revit_save_sync(action=\"save_as\", save_as_path=\"C:\\Projects\\Office-optionB.rvt\"); revit_save_sync(action=\"sync\", comment=\"Level 2 doors\").")]
        public static async Task<string> SaveSync(
            [Description("save (default), save_as, or sync.")] string action = "save",
            [Description("action=save_as only: absolute path of a new local file the user gave, .rvt for a project or .rfa for a family.")] string save_as_path = null,
            [Description("action=sync only: note shown in the central model's history, up to 1000 characters (default \"sync with agents\").")] string comment = null,
            [Description("action=sync only: also relinquish the user-created worksets this user owns (default false keeps them).")] bool relinquish_user_worksets = false,
            [Description("action=save only: allow saving in the host's newer Revit format, after explicit user approval (default false).")] bool allow_format_upgrade = false,
            [Description("Seconds to wait, 1-900 (default 600); inspect operation status after a timeout before retrying.")] int timeout_seconds = 600)
        {
            var blocked = ServerState.BlockIfReadOnly("save_sync");
            if (blocked != null) return blocked;
            var timeoutError = ToolGateway.ValidateTimeoutSeconds(timeout_seconds);
            if (timeoutError != null) return timeoutError;

            var payload = new { action, save_as_path, comment, relinquish_user_worksets, allow_format_upgrade };
            var targetCtx = TargetCallContext.Current;
            var callParams = targetCtx?.CallToolParams;
            var mcpServer = targetCtx?.McpServer;
            var sessionId = mcpServer?.SessionId ?? "stdio";

            // MRTR retry turn: client is returning the user's elicitation choice alongside the opaque requestState key.
            if (!string.IsNullOrEmpty(callParams?.RequestState))
            {
                if (!SyncApprovalSession.Shared.TryConsume(callParams.RequestState, sessionId, out var pending))
                    return SyncApprovalSession.ApprovalStaleResponse("This sync approval request has expired or was already used. Call revit_save_sync(action=\"sync\") again to ask again.");

                if (!SyncApprovalSession.ArgumentsMatch(pending, action, save_as_path, comment, relinquish_user_worksets, allow_format_upgrade))
                    return SyncApprovalSession.ApprovalStaleResponse("The sync arguments changed after the approval prompt was shown. Call revit_save_sync(action=\"sync\") again to ask again.");

                var outcome = SyncApprovalSession.ClassifyResponse(callParams);
                if (outcome == SyncApprovalSession.ElicitationOutcomeKind.FallbackToIssues)
                    return pending.OriginalErrorResponse;

                var supportsNative = ToolGateway.CurrentTargetSupportsNativeApproval(out var currentTargetId);
                if (outcome == SyncApprovalSession.ElicitationOutcomeKind.AllowOnce)
                {
                    if (!supportsNative || !string.Equals(currentTargetId, pending.TargetId, StringComparison.Ordinal))
                        return SyncApprovalSession.ApprovalStaleResponse("The pinned Revit target changed while waiting for sync approval. Call revit_save_sync(action=\"sync\") again to ask again.");
                }
                else if (!supportsNative)
                {
                    return pending.OriginalErrorResponse;
                }

                var decision = outcome == SyncApprovalSession.ElicitationOutcomeKind.AllowOnce ? "native_grant" : "abandon";
                targetCtx.NativeApproval = new JObject
                {
                    ["incident_id"] = pending.IncidentId,
                    ["decision"] = decision,
                    ["client"] = targetCtx.ClientName
                };
                try
                {
                    return await ToolGateway.CallAsync("save_sync", payload, timeout_seconds);
                }
                finally
                {
                    targetCtx.NativeApproval = null;
                }
            }

            // First turn: run the normal add-in call; on a blocked synchronize attempt with MRTR + Form elicitation
            // + add-in native_approval_v1, suspend via InputRequiredException outside ToolGateway.CallAsync.
            var firstResponse = await ToolGateway.CallAsync("save_sync", payload, timeout_seconds);
            if (!string.Equals(action, "sync", StringComparison.OrdinalIgnoreCase))
                return firstResponse;

            var addInSupports = ToolGateway.CurrentTargetSupportsNativeApproval(out var boundTargetId);
            if (!SyncApprovalSession.CanElicit(mcpServer, addInSupports))
                return firstResponse;

            if (!SyncApprovalSession.TryExtractBlockedSync(firstResponse, out var prompt))
                return firstResponse;

            var stateToken = SyncApprovalSession.Shared.Store(new SyncApprovalSession.PendingSyncApproval
            {
                SessionId = sessionId,
                TargetId = boundTargetId,
                IncidentId = prompt.IncidentId,
                ModelScopeKey = prompt.ModelScopeKey,
                Action = action,
                SaveAsPath = save_as_path,
                Comment = comment,
                RelinquishUserWorksets = relinquish_user_worksets,
                AllowFormatUpgrade = allow_format_upgrade,
                OriginalErrorResponse = firstResponse
            });

            var message = SyncApprovalSession.BuildPromptMessage(prompt.ModelTitle, prompt.CentralFileName, comment, relinquish_user_worksets);
            var elicitParams = SyncApprovalSession.BuildElicitRequest(message);
            targetCtx.PendingInputRequired = new InputRequiredException(
                new Dictionary<string, InputRequest>(StringComparer.Ordinal)
                {
                    [SyncApprovalSession.InputKey] = InputRequest.ForElicitation(elicitParams)
                },
                stateToken);
            return firstResponse;
        }

        [McpServerTool(Name = "revit_save_checkpoint", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description(
            "Create a checkpoint of a local model or family before risky work or at handover; this may first save and overwrite the working file, and Revit keeps a backup. Use only with user approval, following revit_get_document_state policy. A timeout may leave the operation running; inspect its status before retrying. Example: revit_save_checkpoint(label=\"Before renumbering sheets\", reason=\"User approved the sheet plan\", milestone=true).")]
        public static async Task<string> SaveCheckpoint(
            [Description("Checkpoint label, 1-80 characters.")] string label,
            [Description("Optional reason, up to 500 characters.")] string reason = null,
            [Description("Keep this checkpoint during pruning without counting it toward keep_last (default false).")] bool milestone = false,
            [Description("Allow saving in the host's newer Revit format only after explicit user approval (default false).")] bool allow_format_upgrade = false,
            [Description("Seconds to wait, 1-900 (default 600); inspect operation status after a timeout before retrying.")] int timeout_seconds = 600)
        {
            var blocked = ServerState.BlockIfReadOnly("save_checkpoint");
            if (blocked != null) return blocked;
            var timeoutError = ToolGateway.ValidateTimeoutSeconds(timeout_seconds);
            if (timeoutError != null) return timeoutError;
            return await ToolGateway.CallAsync("save_checkpoint", new { label, reason, milestone, allow_format_upgrade }, timeout_seconds);
        }

        [McpServerTool(Name = "revit_manage_checkpoints", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description(
            "List checkpoints to inspect them, prune to free space, or restore to inspect an earlier state of the confirmed active local model or family. Prune cannot be undone: show a dry-run plan and apply its plan_hash only after user approval. Restore creates a new file; the working model is not overwritten. A timeout may leave a restore copying; inspect its status before retrying. Example: revit_manage_checkpoints(action=\"prune\", keep_last=5, dry_run=true).")]
        public static async Task<string> ManageCheckpoints(
            [Description("list, prune, or restore.")] string action,
            [Description("Non-milestone snapshots to retain when pruning, 1-100.")] int keep_last = 5,
            [Description("For prune, preview without deleting (default true).")] bool dry_run = true,
            [Description("Hash of the user-approved prune plan, required when applying.")] string plan_hash = null,
            [Description("Indexed checkpoint to restore.")] string checkpoint_id = null,
            [Description("Seconds to wait, 1-900 (default 600); inspect operation status after a timeout before retrying.")] int timeout_seconds = 600)
        {
            var blocked = ServerState.BlockIfReadOnly("manage_checkpoints");
            if (blocked != null) return blocked;
            var timeoutError = ToolGateway.ValidateTimeoutSeconds(timeout_seconds);
            if (timeoutError != null) return timeoutError;
            return await ToolGateway.CallAsync("manage_checkpoints", new { action, keep_last, dry_run, plan_hash, checkpoint_id }, timeout_seconds);
        }
    }
}
