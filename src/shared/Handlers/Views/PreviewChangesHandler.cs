using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Failures;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>
    /// Shows what a list of commands would do without keeping it: runs them, exports the view, rolls everything back,
    /// exports the view again in the same frame and compares the two images. After approval the agent sends the same
    /// list to batch_execute.
    /// </summary>
    public class PreviewChangesHandler : IRevitCommand
    {
        private readonly CommandDispatcher _dispatcher;

        public PreviewChangesHandler(CommandDispatcher dispatcher)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        public string Name => "preview_changes";
        public string Description => "Run commands, export before/after/diff images of a view and roll the commands back. Supports move_elements.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""commands"":{""type"":""array"",""items"":{""type"":""object""}},""view_id"":{""type"":""integer""},""pixel_size"":{""type"":""integer"",""default"":1024},""frame"":{""type"":""string"",""enum"":[""changes"",""view""],""default"":""changes""}},""required"":[""commands""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var uidoc = app.ActiveUIDocument;
            var doc = uidoc?.Document;
            if (doc == null) return CommandResult.Fail("No document is open.");
            if (doc.IsReadOnly || doc.IsModifiable) return CommandResult.Fail("The document cannot be edited now; nothing was changed.");

            PreviewRequest request;
            try { request = PreviewRequest.Parse(paramsJson); }
            catch (ArgumentException ex) { return CommandResult.Fail(ex.Message); }

            var view = request.ViewId.HasValue ? doc.GetElement(RevitCompat.ToElementId(request.ViewId.Value)) as View : uidoc.ActiveView;
            if (view == null) return CommandResult.Fail("Could not resolve view.");

            var ownership = new PreviewOwnership(doc, request.ElementIds, view.Id);
            var camera = new PreviewCamera(doc, view, request.PixelSize, request.FrameChanges, canEditView: ownership.Owns(view.Id));
            var unowned = ownership.NotOwned(request.ElementIds);
            if (unowned.Count > 0)
                return new CommandResult { Success = false, Error = PreviewRules.OwnershipError(unowned), Data = new { not_owned = unowned } };
            var viewError = camera.ViewError();
            return viewError != null ? CommandResult.Fail(viewError) : Preview(app, doc, view, request, ownership, camera);
        }

        private CommandResult Preview(UIApplication app, Document doc, View view, PreviewRequest request,
            PreviewOwnership ownership, PreviewCamera camera)
        {
            BatchExecutor.Outcome outcome = null;
            try
            {
                string beforePath = null, afterPath = null;
                using (ownership.TrackDocumentChanges(app.Application))
                using (FailureControl.BeginPreview(doc))
                {
                    // The frame must hold the old and the new place, so the changed state is exported first.
                    camera.Include(request.ElementIds);
                    RunAndRollBack(doc, "MCP: Preview changes", () =>
                    {
                        outcome = RunCommands(app, request.Commands, o => outcome = o);
                        camera.Include(request.ElementIds);
                        afterPath = camera.Export();
                    });
                    RunAndRollBack(doc, "MCP: Preview current state", () => beforePath = camera.Export());
                }
                var ownershipReport = ownership.Evaluate();
                return CommandResult.Ok(new
                {
                    view_id = RevitCompat.GetId(view.Id),
                    frame = camera.FramesChanges ? "changes" : "view",
                    images = PreviewImages.Compare(beforePath, afterPath, out var changedPixels),
                    changed_pixels = changedPixels,
                    note = PreviewRules.Note(changedPixels),
                    // Each result holds the placement before and after the command.
                    results = outcome.Results,
                    group_rolled_back = true,
                    borrowed_element_ids = ownershipReport?.ConfirmedBorrowed,
                    confirmed_borrowed_ids = ownershipReport?.ConfirmedBorrowed,
                    indirect_owned_touched_ids = ownershipReport?.IndirectOwnedTouched
                });
            }
            catch (PartialRollbackException ex)
            {
                var ownershipReport = TryEvaluateOwnership(ownership);
                return new CommandResult
                {
                    Success = false,
                    Error = BatchExecutor.NotRolledBackMessage(ex.StillDeleted, ex.CheckedOut),
                    Data = new
                    {
                        results = outcome?.Results,
                        group_rolled_back = false,
                        still_deleted_count = ex.StillDeleted.Count,
                        still_deleted_ids = ex.StillDeleted.Take(200).ToList(),
                        checked_out_count = ex.CheckedOut.Count,
                        checked_out_worksets = ex.CheckedOut.Take(200).ToList(),
                        borrowed_element_ids = ownershipReport?.ConfirmedBorrowed,
                        confirmed_borrowed_ids = ownershipReport?.ConfirmedBorrowed,
                        indirect_owned_touched_ids = ownershipReport?.IndirectOwnedTouched
                    }
                };
            }
            catch (RollbackNotConfirmedException)
            {
                return new CommandResult
                {
                    Success = false,
                    Error = "Revit did not confirm that the preview was rolled back; the change may still be in the model. Check it and use Undo.",
                    Data = new { group_rolled_back = false }
                };
            }
            catch (Exception ex)
            {
                var ownershipReport = TryEvaluateOwnership(ownership);
                return new CommandResult
                {
                    Success = false,
                    Error = "Preview failed and the model was rolled back: " + ex.Message,
                    Data = new
                    {
                        group_rolled_back = true,
                        borrowed_element_ids = ownershipReport?.ConfirmedBorrowed,
                        confirmed_borrowed_ids = ownershipReport?.ConfirmedBorrowed,
                        indirect_owned_touched_ids = ownershipReport?.IndirectOwnedTouched
                    }
                };
            }
        }

        private static PreviewOwnershipReport TryEvaluateOwnership(PreviewOwnership ownership)
        {
            try { return ownership?.Evaluate(); }
            catch { return null; }
        }

        private BatchExecutor.Outcome RunCommands(UIApplication app, JArray commands, Action<BatchExecutor.Outcome> onOutcome = null)
        {
            var document = DocumentTargetGuard.Capture(app).Value<string>("document_id");
            var outcome = BatchExecuteHandler.RunCommands(app, _dispatcher, commands, false, document, RvtMcpConfig.LoadReadOnly());
            onOutcome?.Invoke(outcome);
            FailureControl.ThrowIfStopped();
            if (outcome.AnyFailed)
                throw new InvalidOperationException("a command failed. " + JArray.FromObject(outcome.Results).Last.Value<string>("error"));
            return outcome;
        }

        private static void RunAndRollBack(Document doc, string name, Action action)
        {
            using (var group = new TransactionGroup(doc, name))
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit did not start the transaction group.");
                try { action(); }
                finally
                {
                    // A model left changed matters more than the error that led here, so this replaces it.
                    if (!TryRollBack(group))
                    {
                        FailureControl.NotifyBatchRollbackUnconfirmed();
                        throw new RollbackNotConfirmedException();
                    }
                    try
                    {
                        FailureControl.NotifyBatchRolledBack();
                        var stillDeleted = FailureControl.DeletedDespiteRollback;
                        var checkedOut = FailureControl.CheckedOutDespiteRollback;
                        if (stillDeleted.Count > 0 || checkedOut.Count > 0)
                            throw new PartialRollbackException(stillDeleted, checkedOut);
                    }
                    catch (PartialRollbackException)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        FailureControl.NotifyBatchRollbackUnconfirmed();
                        throw new RollbackNotConfirmedException();
                    }
                }
            }
        }

        private static bool TryRollBack(TransactionGroup group)
        {
            try { return group.RollBack() == TransactionStatus.RolledBack; }
            catch (Exception) { return false; }
        }

        private sealed class RollbackNotConfirmedException : Exception { }

        private sealed class PartialRollbackException : Exception
        {
            internal IReadOnlyList<long> StillDeleted { get; }
            internal IReadOnlyList<string> CheckedOut { get; }

            internal PartialRollbackException(IReadOnlyList<long> stillDeleted, IReadOnlyList<string> checkedOut)
            {
                StillDeleted = stillDeleted == null ? new List<long>() : new List<long>(stillDeleted);
                CheckedOut = checkedOut == null ? new List<string>() : new List<string>(checkedOut);
            }
        }
    }
}
